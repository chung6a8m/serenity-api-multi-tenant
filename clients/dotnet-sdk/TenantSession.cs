using System.Net;

namespace SerenityApi.Sdk;

/// <summary>A verified token family. Dispose this session before authorizing a different tenant.</summary>
public sealed class TenantSession : IDisposable
{
    private readonly RefreshSession session;
    private readonly ApiTransport transport;
    private readonly RoleReferenceCache roles;
    private readonly Lock gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private int disposed;

    private TenantSession(ClientProfile profile, Tenant.TenantMeResponse identity, TokenSet initial,
        Func<string, Task<TokenSet>> rotate, Func<HttpClient> createClient, Action<string>? saveRefresh)
    {
        Identity = identity;
        Partition = profile.SessionPartition(identity.Subject);
        var cancellation = lifetime.Token;
        session = new(initial, async previous =>
        {
            try
            {
                var replacement = await rotate(previous).ConfigureAwait(false);
                if (replacement.RefreshToken == previous || string.IsNullOrWhiteSpace(replacement.RefreshToken) ||
                    replacement.Lifetime <= TimeSpan.Zero)
                    throw new ReauthenticationRequiredException();
                await VerifyAsync(profile, replacement.AccessToken, createClient, identity.Subject, identity.OrganizationId,
                    cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                lock (gate)
                {
                    if (disposed != 0)
                        throw new ReauthenticationRequiredException();
                    saveRefresh?.Invoke(replacement.RefreshToken);
                }
                return replacement;
            }
            catch
            {
                roles!.SetClient(null);
                throw;
            }
        });
        transport = new(createClient(), session.GetAccessTokenAsync, status =>
        {
            if (status == HttpStatusCode.Unauthorized)
                Clear();
        }, cancellation);
        Api = new(transport);
        roles = RoleReferenceCache.Create(async (request, token) =>
        {
            var knownRevision = request.KnownRevision;
            var response = (await Api.GetTenantRoleReferenceAsync(knownRevision.IsSet ? knownRevision.Value : null, token)
                .ConfigureAwait(false)).Data;
            if (!response.Revision.StartsWith(identity.TenantId.ToString("N") + ":", StringComparison.Ordinal))
                throw new ApiProtocolError("Role reference belongs to a different tenant");
            return new()
            {
                Revision = response.Revision, Unchanged = response.Unchanged,
                Entities = response.Entities.Select(row => new AdminRoleLookupItem { RoleId = row.RoleId, RoleName = row.RoleName }).ToArray()
            };
        });
    }

    public Tenant.TenantMeResponse Identity { get; }
    public string Partition { get; }
    public Tenant.ApiClient Api { get; }
    public Task<IReadOnlyList<AdminRoleLookupItem>> GetRoleReferenceAsync() => roles.GetAsync(allowFreshSnapshot: false);
    public void InvalidateRoleReference() => roles.Invalidate();
    public ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        session.GetAccessTokenAsync(cancellationToken);
    public ValueTask<string> RefreshAccessTokenAsync(CancellationToken cancellationToken = default) =>
        session.RefreshAccessTokenAsync(cancellationToken);

    public async Task SignOutAsync(bool allTenantSessions = false, CancellationToken cancellationToken = default)
    {
        try
        {
            if (allTenantSessions)
                await Api.RevokeAllSessionsAsync(new(), cancellationToken).ConfigureAwait(false);
            else
            {
                var sessions = await Api.ListSessionsAsync(cancellationToken).ConfigureAwait(false);
                var current = sessions.Entities.Single(item => item.IsCurrent);
                await Api.RevokeSessionAsync(new() { SessionId = current.SessionId }, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            Dispose();
        }
    }

    public static Task<TenantSession> OpenAsync(ClientProfile profile, TokenSet initial, Func<string, Task<TokenSet>> rotate,
        string? expectedSubject = null, Action<string>? saveRefresh = null, CancellationToken cancellationToken = default) =>
        OpenAsync(profile, initial, rotate, () => ApiTransport.CreateClient(profile.Authority, TimeSpan.FromSeconds(10)),
            expectedSubject, saveRefresh, cancellationToken);

    internal static async Task<TenantSession> OpenAsync(ClientProfile profile, TokenSet initial, Func<string, Task<TokenSet>> rotate,
        Func<HttpClient> createClient, string? expectedSubject = null, Action<string>? saveRefresh = null,
        CancellationToken cancellationToken = default)
    {
        if (profile.TenantId is null)
            throw new ArgumentException("The profile must select a tenant.", nameof(profile));
        var identity = await VerifyAsync(profile, initial.AccessToken, createClient, expectedSubject, null, cancellationToken)
            .ConfigureAwait(false);
        return new(profile, identity, initial, rotate, createClient, saveRefresh);
    }

    private static async Task<Tenant.TenantMeResponse> VerifyAsync(ClientProfile profile, string accessToken,
        Func<HttpClient> createClient, string? expectedSubject, Guid? expectedOrganization, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            throw new ReauthenticationRequiredException();
        using var transport = new ApiTransport(createClient(), _ => ValueTask.FromResult(accessToken));
        var identity = await new Tenant.ApiClient(transport).GetMeAsync(cancellationToken).ConfigureAwait(false);
        if (identity.TenantId != profile.TenantId || identity.ClientId != profile.ClientId || identity.OrganizationId == Guid.Empty ||
            expectedOrganization is { } organization && identity.OrganizationId != organization ||
            string.IsNullOrWhiteSpace(identity.Subject) || expectedSubject is not null && identity.Subject != expectedSubject)
            throw new ReauthenticationRequiredException();
        return identity;
    }

    public void Dispose()
    {
        Clear();
        transport.Dispose();
    }

    private void Clear()
    {
        lock (gate)
        {
            if (disposed != 0)
                return;
            disposed = 1;
        }
        session.Clear();
        roles.SetClient(null);
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
