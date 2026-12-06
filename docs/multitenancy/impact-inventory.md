# Impact inventory — vị trí đơn tenant trong baseline

Snapshot nguồn: `288a1c714e9f9d206705ef6227654c017e6a33fd`. Đây là **đánh giá source**, chưa phải bằng chứng runtime.

| Surface / file nhóm | Trạng thái baseline / thay đổi cần có |
| --- | --- |
| `Initialization/BootstrapServices.cs` | `ConnectionStrings:Default` và Serenity DI một DB; tách Control Plane connection và tenant connection resolver, tránh scoped state trong singleton |
| `Initialization/BootstrapMigrations.cs` | Chạy một FluentMigrator stream tag Default; chia control vs tenant, version/checkpoints và upgrade/restore có biên giới |
| `Authentication/ProofAuthentication.cs` | EF `AuthDbContext` và OpenIddict dùng Default DB; giữ control-plane store, thêm tenant-bound issuance/refresh |
| `Authentication/ApiPrincipalAdapter.cs`, `ResolveBearerPrincipal.cs` | Subject, account revision, client generation; bổ sung tenant membership/status/revision và deny-before-routing |
| `Authentication/TokenFamily.cs`, `SessionService.cs` | Family/cookie issuance hiện không chứa tenant binding; không tái sử dụng refresh token giữa tenants |
| `Authentication/MeController.cs` | `/me` chưa trả tenant; thêm active tenant/membership context, kiểm tra generation và permissions |
| `Administration/User/UserRow.cs`, `Role/RoleRow.cs`, `UserRole`, `UserPermission`, `RolePermission` | Một namespace Serene global, chưa tenant-aware; quyết định roles/grants tenant-scoped và giữ stable global subject |
| `Common/AppServices/PermissionService.cs`, `PermissionGeneration.cs` | Cache/super-admin permission hiện chưa có tenant key; tuyệt đối không reuse cache cross tenant |
| `Administration/Api/AdministrationReader.cs`, `AdministrationWriteGuard.cs` và các writer | SQL trực tiếp `dbo.Users/Roles/Permissions` và app lock toàn DB; cần enforce tenant in query, transaction, association writes, audit |
| `Warehouse/WarehouseRow.cs`, `WarehouseReadScope.cs`, `WarehouseWriteScope.cs` | Chỉ owner scope và Default DB; route sang Tenant DB + kiểm tra subject authorization theo tenant |
| `Warehouse/WarehouseEndpoint.cs`, handlers, `WarehouseLookup.cs` | API List/Retrieve/CRUD/Lookup hiện phụ thuộc Default; bổ sung real DB routing và negative ID probes |
| `Authentication/ManagedClientRegistry.cs`, SDK `clients/*` | Registration, token profiles, cache, /me DTO và OpenAPI cần tenant-aware; không cho client gửi connection string |
| `tests/SerenityApi.IntegrationTests/ApiFixture.cs` | Fixture tạo một `SapiBootstrap_<guid>` DB; mở rộng 1 control + 2 tenant DB, oracle `DB_NAME()`, cleanup chắc chắn |
| `.github/workflows/bootstrap.yml` | CI baseline một DB; duy trì regression và bổ sung two-tenant SQL matrix, raw receipts, aggregate gate |

## Nguy cơ ưu tiên P0

1. **False tenancy**: thêm `TenantId` vào Row/response nhưng route vẫn `Default`, hoặc scope chỉ lọc List mà bỏ qua Retrieve/Lookup/Update/Delete.
2. **Cross-tenant authorization**: `PermissionService` cached theo user/username thay vì tenant, quyền super-admin đi thẳng vào tenant data.
3. **Token switching**: family tồn tại hợp lệ nhưng đổi tenant mà không kiểm tra membership/revision; disabled tenant dùng access còn hạn.
4. **DB failure fallback**: sai catalog/registry outage rơi về DB A/default; connection pool giữ state giữa requests.
5. **Migration cutover**: migrate DefaultDB để tạo/đổi schema trên tất cả DB hoặc restore làm sống lại grants.

Khi chốt mỗi increment, mở diff danh sách file ở trên và cập nhật matrix; không mặc định tất cả chỉ cần sửa một middleware.
