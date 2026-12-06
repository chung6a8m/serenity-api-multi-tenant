using SerenityApi.Administration;
using SerenityApi.Authentication;
using System.Security.Claims;

namespace SerenityApi.Multitenancy;

internal sealed record TenantContext(Guid TenantId, Guid OrganizationId, int UserId, string ConnectionKey,
    long TenantRevision, long OrganizationRevision, long MembershipRevision);

internal sealed class TenantIdentity(ISqlConnections connections)
{
    internal async Task<TenantContext?> SelectAsync(ClaimsPrincipal verifiedAccount, Guid tenantId,
        CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty || verifiedAccount.Identity?.IsAuthenticated != true ||
            !AccountRevision.TryReadSubject(verifiedAccount.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ||
            !AccountRevision.TryRead(verifiedAccount, out var accountRevision))
            return null;

        using var connection = connections.NewFor<UserRow>();
        var row = (await SqlMapper.QueryAsync<Membership>(connection, """
            SELECT t.TenantId, t.OrganizationId, t.ConnectionKey,
                   CONVERT(bigint, t.Version) AS TenantRevision,
                   CONVERT(bigint, o.Version) AS OrganizationRevision,
                   CONVERT(bigint, m.Version) AS MembershipRevision
            FROM platform.TenantMemberships AS m
            INNER JOIN platform.Tenants AS t ON t.TenantId = m.TenantId
            INNER JOIN platform.Organizations AS o ON o.OrganizationId = t.OrganizationId
            INNER JOIN dbo.Users AS u ON u.UserId = m.UserId
            WHERE m.TenantId = @tenantId AND m.UserId = @userId AND m.IsActive = 1
                AND t.State = 'ACTIVE' AND t.ConnectionKey IS NOT NULL AND o.State = 'ACTIVE'
                AND u.IsActive = 1 AND u.SecurityRevision = @accountRevision
            """, new { tenantId, userId, accountRevision }, cancellationToken: cancellationToken)).SingleOrDefault();

        return row is null ? null : new(row.TenantId, row.OrganizationId, userId, row.ConnectionKey,
            row.TenantRevision, row.OrganizationRevision, row.MembershipRevision);
    }

    private sealed class Membership
    {
        public Guid TenantId { get; set; }
        public Guid OrganizationId { get; set; }
        public string ConnectionKey { get; set; } = null!;
        public long TenantRevision { get; set; }
        public long OrganizationRevision { get; set; }
        public long MembershipRevision { get; set; }
    }
}
