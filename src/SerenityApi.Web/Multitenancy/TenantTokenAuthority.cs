using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using SerenityApi.Authentication;
using System.Security.Claims;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace SerenityApi.Multitenancy;

internal sealed record TenantMode(bool Enabled);

internal sealed record TenantTokenBinding(TenantContext Context, long ClientRevision)
{
    internal const string ClaimType = "sapi_tenant_binding";

    internal string Value => FormattableString.Invariant(
        $"{Context.TenantId:D}:{Context.TenantRevision}:{Context.OrganizationRevision}:{Context.MembershipRevision}:{ClientRevision}");

    internal void Attach(ClaimsIdentity identity)
    {
        identity.SetClaim(ClaimType, Value);
        identity.FindFirst(ClaimType)!.SetDestinations(Destinations.AccessToken);
    }

    internal static Guid? TenantIdOf(string? binding) =>
        binding is { Length: > 37 } && binding[36] == ':' &&
        Guid.TryParseExact(binding.AsSpan(0, 36), "D", out var id) && id != Guid.Empty ? id : null;
}

internal sealed class TenantTokenAuthority(AuthDbContext database, TenantMode mode)
{
    internal const string TenantParameter = "tenant";
    internal bool Enabled => mode.Enabled;

    internal async Task<TenantTokenBinding?> SelectAsync(ClaimsPrincipal account, Guid tenantId, string? clientId,
        CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty || account.Identity?.IsAuthenticated != true ||
            !AccountRevision.TryReadSubject(account.GetClaim(Claims.Subject), out var userId) ||
            !AccountRevision.TryRead(account, out var revision) || clientId is not { Length: > 0 and <= 100 })
            return null;

        // When called during token issuance, these reads participate in the issuance transaction.
        const string sql = TenantIdentity.Projection + """
            , CONVERT(bigint, c.Version) AS ClientRevision
            """ + "\n" + TenantIdentity.MembershipJoins + """

            INNER JOIN platform.TenantClients AS c WITH (HOLDLOCK) ON c.TenantId = t.TenantId
            """ + "\n" + TenantIdentity.ActiveMembership + """

                AND c.ClientId = @clientId AND c.IsActive = 1
            """;
        var row = await SecurityAuthorityUnavailableException.ReadAsync(() =>
            database.Database.SqlQueryRaw<ClientMembership>(sql, new SqlParameter("@tenantId", tenantId),
                new SqlParameter("@userId", userId), new SqlParameter("@accountRevision", revision),
                new SqlParameter("@clientId", System.Data.SqlDbType.NVarChar, 100) { Value = clientId })
            .SingleOrDefaultAsync(cancellationToken));
        return row is null ? null : new(row.ToContext(userId), row.ClientRevision);
    }

    internal async Task<TenantTokenBinding?> ValidateAsync(ClaimsPrincipal principal, string? client, CancellationToken cancellationToken)
    {
        var claim = principal.GetClaim(TenantTokenBinding.ClaimType);
        if (TenantTokenBinding.TenantIdOf(claim) is not { } id)
            return null;
        var binding = await SelectAsync(principal, id, client, cancellationToken);
        return string.Equals(binding?.Value, claim, StringComparison.Ordinal) ? binding : null;
    }

    private sealed class ClientMembership : TenantIdentity.Membership
    {
        public long ClientRevision { get; set; }
    }
}
