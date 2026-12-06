using Microsoft.Data.SqlClient;
using Serenity.Data;

namespace SerenityApi.IntegrationTests;

internal sealed class TenantTestDatabases(string controlConnection) : IAsyncDisposable
{
    private readonly List<string> created = [];
    private string Master => new SqlConnectionStringBuilder(controlConnection) { InitialCatalog = "master", Pooling = false }.ConnectionString;

    internal TenantTestDatabase[] Tenants { get; } = [
        new(Guid.NewGuid(), Guid.NewGuid(), "tenant-a", $"SapiTenantA_{Guid.NewGuid():N}", 1),
        new(Guid.NewGuid(), Guid.NewGuid(), "tenant-b", $"SapiTenantB_{Guid.NewGuid():N}", 2)
    ];

    internal async Task InitializeAsync(bool createProbes = true, string state = "ACTIVE", bool createCatalogs = true)
    {
        await using var admin = new SqlConnection(Master);
        await admin.OpenAsync();
        await using var control = new SqlConnection(controlConnection);
        await control.OpenAsync();
        foreach (var tenant in Tenants)
        {
            created.Add(tenant.Catalog);
            if (createCatalogs)
                SqlMapper.Execute(admin, $"CREATE DATABASE [{tenant.Catalog}]");
            if (createProbes)
                SqlMapper.Execute(admin, $"""
                    CREATE TABLE [{tenant.Catalog}].dbo.IsolationProbe (Id int PRIMARY KEY, Marker int NOT NULL);
                    INSERT [{tenant.Catalog}].dbo.IsolationProbe VALUES (1, @Marker);
                    """, new { tenant.Marker });
            SqlMapper.Execute(control, """
                INSERT platform.Organizations (OrganizationId, Code, DisplayName)
                VALUES (@OrganizationId, @ConnectionKey, @ConnectionKey);
                INSERT platform.Tenants (TenantId, OrganizationId, Code, DisplayName, State, ConnectionKey)
                VALUES (@TenantId, @OrganizationId, 'store', @ConnectionKey, @state,
                    CASE WHEN @state = 'PENDING' THEN NULL ELSE @ConnectionKey END);
                """, new { tenant.TenantId, tenant.OrganizationId, tenant.ConnectionKey, state });
        }
    }

    internal string For(TenantTestDatabase tenant) =>
        new SqlConnectionStringBuilder(controlConnection) { InitialCatalog = tenant.Catalog }.ConnectionString;

    internal async Task<int[]> ReadMarkersAsync()
    {
        var markers = new List<int>();
        foreach (var tenant in Tenants)
        {
            await using var connection = new SqlConnection(For(tenant));
            await connection.OpenAsync();
            markers.Add(SqlMapper.Query<int>(connection, "SELECT Marker FROM dbo.IsolationProbe WHERE Id = 1").Single());
        }
        return markers.ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        await using var admin = new SqlConnection(Master);
        await admin.OpenAsync();
        foreach (var catalog in created)
            SqlMapper.Execute(admin, $"""
                IF DB_ID(@catalog) IS NOT NULL
                BEGIN
                    ALTER DATABASE [{catalog}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                    DROP DATABASE [{catalog}];
                END
                """, new { catalog });
    }
}

internal sealed record TenantTestDatabase(Guid TenantId, Guid OrganizationId, string ConnectionKey, string Catalog, int Marker);
