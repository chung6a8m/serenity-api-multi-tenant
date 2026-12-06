using SerenityApi.Administration;
using SerenityApi.Authentication;
using System.Security.Claims;

namespace SerenityApi.Multitenancy;

internal sealed record TenantContext(Guid TenantId, Guid OrganizationId, int UserId, string ConnectionKey,
    long TenantRevision, long OrganizationRevision, long MembershipRevision);

internal sealed class TenantIdentity(ISqlConnections connections)
{
    internal const string Projection = """
        SELECT t.TenantId, t.OrganizationId, t.ConnectionKey,
               CONVERT(bigint, t.Version) AS TenantRevision,
               CONVERT(bigint, o.Version) AS OrganizationRevision,
               CONVERT(bigint, m.Version) AS MembershipRevision
        """;
    internal const string MembershipJoins = """
        FROM dbo.Users AS u WITH (HOLDLOCK)
        INNER JOIN platform.TenantMemberships AS m WITH (HOLDLOCK) ON m.UserId = u.UserId
        INNER JOIN platform.Tenants AS t WITH (HOLDLOCK) ON t.TenantId = m.TenantId
        INNER JOIN platform.Organizations AS o WITH (HOLDLOCK) ON o.OrganizationId = t.OrganizationId
        """;
    internal const string ActiveMembership = """
        WHERE m.TenantId = @tenantId AND m.UserId = @userId AND m.IsActive = 1
            AND t.State = 'ACTIVE' AND t.ConnectionKey IS NOT NULL AND o.State = 'ACTIVE'
            AND u.IsActive = 1 AND u.SecurityRevision = @accountRevision
        """;

    internal async Task<TenantContext?> SelectAsync(ClaimsPrincipal verifiedAccount, Guid tenantId,
        CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty || verifiedAccount.Identity?.IsAuthenticated != true ||
            !AccountRevision.TryReadSubject(verifiedAccount.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ||
            !AccountRevision.TryRead(verifiedAccount, out var accountRevision))
            return null;

        using var connection = connections.NewFor<UserRow>();
        var row = (await SqlMapper.QueryAsync<Membership>(connection,
            Projection + "\n" + MembershipJoins + "\n" + ActiveMembership,
            new { tenantId, userId, accountRevision }, cancellationToken: cancellationToken)).SingleOrDefault();

        return row?.ToContext(userId);
    }

    internal class Membership
    {
        public Guid TenantId { get; set; }
        public Guid OrganizationId { get; set; }
        public string ConnectionKey { get; set; } = null!;
        public long TenantRevision { get; set; }
        public long OrganizationRevision { get; set; }
        public long MembershipRevision { get; set; }

        internal TenantContext ToContext(int userId) => new(TenantId, OrganizationId, userId, ConnectionKey,
            TenantRevision, OrganizationRevision, MembershipRevision);
    }
}
