using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SerenityApi.Migrations.DefaultDB;

namespace SerenityApi.Authentication.Migrations;

[DbContext(typeof(AuthDbContext))]
[Migration("20261206231000_WarehouseCredentialFence")]
public sealed class WarehouseCredentialFence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(DefaultDB_20261206_2310_WarehouseWriteFence.Protect(
            "auth.ManagedClients", "fence.ClientId = prior.ClientId COLLATE Latin1_General_100_BIN2"));
        migrationBuilder.Sql(DefaultDB_20261206_2310_WarehouseWriteFence.Protect(
            "auth.TokenFamilies", "fence.FamilyId = prior.Id"));
        migrationBuilder.Sql(DefaultDB_20261206_2310_WarehouseWriteFence.Protect(
            "auth.OpenIddictAuthorizations", "fence.AuthorizationId = prior.Id"));
        migrationBuilder.Sql(DefaultDB_20261206_2310_WarehouseWriteFence.Protect(
            "auth.OpenIddictTokens", "fence.AuthorizationId = prior.AuthorizationId"));
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Removing a credential fence can permit stale authority to commit.");
}
