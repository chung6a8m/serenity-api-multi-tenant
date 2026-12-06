# MT-03B — Provisioning và phục hồi

**LOCAL_VERIFIED** tại `9ae9b5614cbac2d51e0b27fa25afa54401f479ff`, 2026-12-06
(Asia/Bangkok), Windows, .NET SDK 10.0.404, SQL Server Developer 2017 14.0.2150.2.
Chạy `dotnet test --project tests/SerenityApi.IntegrationTests/SerenityApi.IntegrationTests.csproj --no-restore -- --filter-class 'SerenityApi.IntegrationTests.TenantProvisioningTests'`
với `SAPI_SQL_TEST_CONNECTION` dùng Windows Authentication đến SQL local.
Kết quả **1 pass, 0 fail, 0 skip**. Log `artifacts/multitenancy/mt-03b-sql.txt`,
SHA-256 `F35EA116B8BEAFA37AD1064822DFE89609517A03800C1D023A65813D68E63550`.

Test tạo hai catalog tổng hợp. Hai lệnh đồng thời cho A trả cùng receipt
với một lần thực hiện. B migrate thành công nhưng runtime config trỏ A,
nên B giữ checkpoint `MIGRATED`, trạng thái registry `FAILED`, còn A
`ACTIVE`. Lệnh mới với operation ID khác bị từ chối. Sau khi sửa mapping
và gọi lại bằng operation ID gốc, B chuyển `ACTIVE` và chỉ có một version
migration tại B.

## Vận hành

- Chạy `dotnet run --project src/SerenityApi.Web --no-launch-profile -- --tenant-provision <organization-id> <tenant-id> <operation-id>`.
  Lưu operation ID để xem lại receipt hoặc tiếp tục sau lỗi.
- `ConnectionStrings:TenantProvisioningOperator` dùng login có role
  `TenantProvisioningOperator` ở Control Plane. Cấu hình key bằng
  `MultiTenancy:Provisioning:<tenant-guid>:Key`. Credential DDL nằm ở
  `MultiTenancy:ProvisioningDatabases:<key>`, credential runtime nằm ở
  `MultiTenancy:Databases:<key>`. Cấp chúng qua cấu hình bảo mật của các
  process tương ứng. Runtime cần quyền đọc identity, version và metadata
  Warehouse để xác minh catalog.
- Login provisioning có thẩm quyền ghi checkpoint và kích hoạt tenant.
  Giới hạn credential này cho process vận hành tin cậy thực hiện xác minh.
  Kết nối runtime vẫn kiểm chứng identity và schema bên trong catalog.
- Mặc định dùng catalog rỗng đã cấp sẵn. `CreateCatalog=true` trong mục
  provisioning của tenant cho phép login DDL tạo catalog đã cấu hình.
  Sau lỗi, đối chiếu registry và checkpoint, sửa mapping hoặc quyền rồi
  chạy lại cùng operation ID. Lệnh giữ catalog để phục hồi và không xóa
  dữ liệu. Receipt xuất GUID, phase, version, attempts, thời điểm và mã lỗi.

Có bằng chứng MT-CP-02, MT-DB-05 và MT-DB-06 trên đường chạy đã nêu.
Backup, rehearsal restore, cutover và rollback của dữ liệu thật chưa chạy.
