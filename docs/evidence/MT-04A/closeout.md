# MT-04A — Quản trị ACL theo tenant

**LOCAL_VERIFIED** tại `157e86e783c574abdedab7e27cfeb524c8141fa6`, 2026-12-06
(Asia/Bangkok), Windows, .NET SDK 10.0.404, SQL Server Developer 2017 14.0.2150.2.
Chạy `dotnet test --project tests/SerenityApi.IntegrationTests/SerenityApi.IntegrationTests.csproj --no-restore -- --filter-class 'SerenityApi.IntegrationTests.TenantAclTests' --filter-class 'SerenityApi.IntegrationTests.BootstrapTests'`
với `SAPI_SQL_TEST_CONNECTION` dùng Windows Authentication đến SQL local.
Kết quả **2 pass, 0 fail, 0 skip**. Log `artifacts/multitenancy/mt-04a-sql.txt`,
SHA-256 `3E7211465C396499776E48D64A9803D7A4307C142042AF42F79BA6FA0D935BF0`.

- `/api/v1/TenantAdministration` dùng bearer tenant, scope quản trị, và
  `TenantAdministration:Manage` trong tenant hiện hành. Các route thành
  viên chỉ truy cập active membership. Composite FK ràng buộc role và
  assignment vào cùng tenant. Quản trị tenant quản lý assignment và role;
  account global vẫn thuộc Control Plane.
- HTTP/SQL A/B chứng minh admin A không đọc/sửa/xóa role B, không đọc hoặc
  gán role cho member B, và không gán role B cho member A. Global
  super-admin thiếu tenant grant bị từ chối. Warehouse vẫn đóng ở chế độ
  tenant. `/me` phản ánh quyền đọc phát sinh từ role của tenant A.
- Administrator đầu tiên cần active membership và direct
  `TenantAdministration:Manage` do người vận hành cấp trên Control Plane.
  Tenant API chỉ ủy quyền các Warehouse permission đang do actor giữ.
  Các mutation quản trị yêu cầu `ExpectedRevision` lấy từ response tenant.

Phạm vi bằng chứng gồm MT-ACL-01, MT-ACL-02 và MT-ACL-03 cho các đường trên.
Cache, grant/revoke qua HTTP và audit của mutation thuộc MT-04B.
