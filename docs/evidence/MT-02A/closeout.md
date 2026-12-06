# MT-02A — Tenant identity và membership

**LOCAL_VERIFIED** trên checkout `codex/mt-02a-tenant-identity`, source
`089512c695ce09edddd6c81e02d7f814548a7d53`, 2026-12-06 (Asia/Bangkok).
Windows, .NET SDK 10.0.404, SQL Server Developer 2017 14.0.2150.2.

Chạy `dotnet test --project tests/SerenityApi.IntegrationTests/SerenityApi.IntegrationTests.csproj --no-build -- --filter-class 'SerenityApi.IntegrationTests.Tenant*'`
với `SAPI_SQL_TEST_CONNECTION` trỏ đến máy SQL local qua Windows Authentication.
Kết quả **11 pass, 0 fail, 0 skip**. Log local tại
`artifacts/multitenancy/mt-02a-sql.txt`. Fixture tạo một Control Plane và
hai tenant catalog tổng hợp chứa cùng ID với marker khác nhau.

## Quyết định tích hợp

- Giữ `UserRow` và account security revision global. Dùng GUID của registry
  để chọn tenant vì code có thể trùng giữa các Organization. Kiểm tra cùng
  truy vấn trạng thái account, membership, Organization và Tenant, kể cả
  tenant chưa có connection key. Snapshot giữ rowversion để phân biệt cả
  trường hợp vô hiệu rồi kích hoạt lại.
- `IUserAccessor` đọc principal của request. Principal adapter có sẵn nối
  subject với `NameIdentifier` và canonical username. `PermissionService`,
  `RoleListService` và `RolePermissionService` nguồn vẫn đọc authority
  global và có đường super-admin theo username. Tenant ACL cần authority
  riêng theo TenantId, với membership liên kết global user bằng UserId.
- SQL test xác minh chọn tenant với active membership và từ chối principal
  anonymous, tenant rỗng, tenant B thiếu membership, membership inactive,
  tenant hoặc Organization suspended, và account revision cũ.

MT-CP-03 và MT-AUTH-03 có bằng chứng ở bước selection. HTTP issuance/refresh,
bearer request context, tenant DB routing và tenant ACL tiếp tục chờ các
increment tương ứng. Schema chỉ thay đổi trên database tổng hợp.
