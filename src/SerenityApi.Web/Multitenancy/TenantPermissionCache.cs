using Microsoft.Extensions.Caching.Memory;

namespace SerenityApi.Multitenancy;

internal sealed class TenantPermissionCache : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 2048 });

    internal async Task<string[]> ReadAsync(TenantContext tenant, long epoch, Func<Task<string[]>> load)
    {
        var key = (tenant.TenantId, tenant.UserId, tenant.TenantRevision, tenant.OrganizationRevision,
            tenant.MembershipRevision, epoch);
        if (cache.TryGetValue<string[]>(key, out var snapshot))
            return snapshot!;

        snapshot = await load();
        cache.Set(key, snapshot, new MemoryCacheEntryOptions
        {
            Size = 1,
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2)
        });
        return snapshot;
    }

    public void Dispose() => cache.Dispose();
}
