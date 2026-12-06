# MT-05A — Warehouse List, Retrieve và Lookup theo tenant

**LOCAL_VERIFIED** tại `4ce41a9f0aa99d4bbf202f11ee2497c9f251d647`, 2026-12-06
(Asia/Bangkok). Windows, .NET SDK 10.0.404, SQL Server Developer 2017 14.0.2150.2.

Chạy với `SAPI_SQL_TEST_CONNECTION` dùng Windows Authentication đến SQL local.

```powershell
dotnet test --project tests/SerenityApi.IntegrationTests/SerenityApi.IntegrationTests.csproj --no-restore -- --filter-class 'SerenityApi.IntegrationTests.TenantWarehouseTests' --filter-class 'SerenityApi.IntegrationTests.TenantAclTests' --filter-class 'SerenityApi.IntegrationTests.EndpointInventoryTests'
```

**33 pass, 0 fail, 0 skip**. Log `artifacts/multitenancy/mt-05a-sql.txt`,
SHA-256 `93001042C49C75FEDAC61EF682DCB7CA34F61F0C38ADE9951D117AEB1339B7FC`.

- Cùng subject đăng nhập A/B, hai catalog có cùng Warehouse ID và code.
  List, Retrieve và Lookup trả marker đúng tenant. Gửi header của tenant
  kia không đổi đích, ID chỉ có ở B trả 404 tại A, filter A không thấy
  bản ghi B và owner scope vẫn ẩn bản ghi riêng của người dùng khác.
- JSON có trường TenantId bị từ chối. Mapping B trỏ A trả 503, A vẫn đọc
  được dữ liệu A. Global super-admin thiếu grant tenant và reader bị
  thu hồi quyền đều nhận 403.
- Chế độ tenant chọn controller riêng nhưng tái sử dụng request, handler,
  owner scope, JSON và connection wrapper của Serenity. Kiểm tra tenant
  grants chạy trước mở kết nối. Warehouse Create/Update/Delete thuộc MT-05B.

Phạm vi bằng chứng gồm MT-DATA-01, MT-ACL-02 và đường HTTP của MT-DB-01/02.
