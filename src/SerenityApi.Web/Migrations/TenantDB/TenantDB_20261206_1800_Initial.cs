using FluentMigrator;
using SerenityApi.Multitenancy;

namespace SerenityApi.Migrations.TenantDB;

[FluentMigrator.Tags("db:Tenant"), MigrationKey(20261206_1800)]
public sealed class TenantDB_20261206_1800_Initial(IServiceProvider services) : Migration
{
    public override void Up()
    {
        var tenant = services.GetRequiredService<TenantMigrationTarget>();
        Create.Table("TenantDatabaseIdentity")
            .WithColumn("Id").AsInt32().PrimaryKey()
            .WithColumn("TenantId").AsGuid().NotNullable();
        Execute.Sql("ALTER TABLE dbo.TenantDatabaseIdentity ADD CONSTRAINT CK_TenantDatabaseIdentity_Id CHECK (Id = 1)");
        Insert.IntoTable("TenantDatabaseIdentity").Row(new { Id = 1, tenant.TenantId });

        Create.Table("Warehouses")
            .WithColumn("WarehouseId").AsGuid().PrimaryKey()
            .WithColumn("Code").AsString(32).NotNullable()
            .WithColumn("Name").AsString(256).NotNullable()
            .WithColumn("Note").AsString(1000).Nullable()
            .WithColumn("ReadOwnerUserId").AsInt32().Nullable()
            .WithColumn("IsActive").AsBoolean().NotNullable().WithDefaultValue(true)
            .WithColumn("Version").AsGuid().NotNullable().WithDefault(SystemMethods.NewGuid)
            .WithColumn("CreatedAtUtc").AsDateTime2().Nullable()
            .WithColumn("CreatedByUserId").AsInt32().Nullable()
            .WithColumn("UpdatedAtUtc").AsDateTime2().Nullable()
            .WithColumn("UpdatedByUserId").AsInt32().Nullable();
        Create.Index("UQ_Warehouses_Code").OnTable("Warehouses").OnColumn("Code").Ascending().WithOptions().Unique();
        Create.Index("IX_Warehouses_ReadOwnerUserId_Name_WarehouseId").OnTable("Warehouses")
            .OnColumn("ReadOwnerUserId").Ascending()
            .OnColumn("Name").Ascending()
            .OnColumn("WarehouseId").Ascending();
    }

    public override void Down() => throw new NotSupportedException("Tenant migrations are forward-only.");
}
