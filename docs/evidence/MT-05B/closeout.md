# MT-05B — Warehouse Create, Update và Delete theo tenant

**LOCAL_VERIFIED** tại `bac5b6472fe91505a4deb08acafada5f8aba1dbc`, 2026-12-06
(Asia/Bangkok). Windows, .NET SDK 10.0.404, SQL Server Developer 2017
14.0.2150.2. Dùng `SAPI_SQL_TEST_CONNECTION` qua Windows Authentication
đến SQL local với một Control Plane và hai tenant catalog tổng hợp.

| Kiểm tra | Kết quả và log local dưới `artifacts/multitenancy/` |
| --- | --- |
| `dotnet build SerenityApi.slnx --artifacts-path artifacts/multitenancy/mt-05b-final-build -p:RestoreLockedMode=true` | **0 warning, 0 error** · `mt-05b-final-build.txt` |
| `dotnet test --project tests/SerenityApi.IntegrationTests/SerenityApi.IntegrationTests.csproj --no-restore --no-build` | **332 pass, 0 fail, 1 skip** · `mt-05b-final-integration.txt` |
| `dotnet test --project tests/SerenityApi.IntegrationTests/SerenityApi.IntegrationTests.csproj --no-restore --no-build -- --filter-class 'SerenityApi.IntegrationTests.TenantWarehouseTests' --filter-class 'SerenityApi.IntegrationTests.TenantProvisioningTests' --filter-class 'SerenityApi.IntegrationTests.TenantAclTests'` | **8 pass, 0 fail, 0 skip** · `mt-05b-final-targeted.txt` |
| `dotnet test --project tests/SerenityApi.SdkTests/SerenityApi.SdkTests.csproj --no-restore --no-build` | **35 pass, 0 fail, 0 skip** · `mt-05b-sdk.txt` |

SHA-256 của `mt-05b-final-targeted.txt` là
`E4B54D341141863AA950A6BFCC53510B33731A15B4578A6C0A539E3CC79DEEF2`.
SHA-256 của `mt-05b-final-integration.txt` là
`878776CBBC23F7108BAFB0D5030027B0F0CA7122AD23E041EEAB5D4822394071`.
Suite bỏ qua ca restore baseline
`RefreshLifecycleTests.RestoredSnapshotRequiresOfflineInvalidationBeforeReopeningTraffic`
theo cấu hình test.

## Phạm vi kiểm chứng

- Cùng Warehouse ID/code tồn tại ở A và B. Tạo cùng code ở hai catalog
  thành công độc lập. Update/Delete với bearer A chỉ thay đổi A dù gửi
  header B. ID chỉ có ở B và bản ghi thuộc owner khác trả HTTP 404.
  Version B dùng cho ID trùng ở A trả HTTP 409. Trường TenantId trong JSON
  và phép ghi thiếu scope hoặc tenant grant bị từ chối.
- Hai update cùng version chờ cùng khóa SQL xác định được. Một update
  commit, request kia trả HTTP 409. SQL rollback tại bước insert audit
  giữ nguyên dữ liệu, version và audit. Sau khi bỏ lỗi tổng hợp, request
  mới từ caller dùng version đã đối chiếu ghi thành công.
- Ghi Warehouse và audit nằm trong một transaction tenant. Audit giữ
  TenantId, OrganizationId, WarehouseId, actor, owner, client, correlation
  ID và version trước/sau. Dữ liệu và audit B giữ nguyên khi thử lỗi tại A.
  Với phiên Control Plane đang giữ khóa, thao tác thu hồi quyền chờ
  Warehouse commit rồi chặn lần ghi kế tiếp bằng cùng bearer.
- Catalog có schema MT-05A vẫn đọc được. Ghi chờ migration
  `20261206220000`. Lệnh upgrade từ chối catalog sai trước khi chạy DDL,
  kể cả catalog có cùng TenantId. Sau upgrade riêng của B, B ghi được,
  A vẫn ở schema cũ và đọc bình thường.

## Vận hành upgrade

Với tenant mới, provisioning chuẩn áp dụng migration audit. Với catalog
đã có identity tenant, cấu hình key và credential như [MT-03B](../MT-03B/closeout.md)
rồi chạy lệnh sau bằng credential vận hành được cấp DDL.

```powershell
dotnet run --project src/SerenityApi.Web --no-launch-profile -- --tenant-provision upgrade <tenant-id>
```

Hai credential cho migration và runtime phải trỏ về cùng SQL instance và
catalog. Command xác minh identity, catalog và schema version qua các kết
nối tương ứng. Runtime cần quyền ghi Warehouse, quyền `INSERT` audit,
và quyền đọc metadata audit. Các lệnh triển khai trên dữ liệu thật cần
inventory, backup, rehearsal restore và kế hoạch cutover.

Khi mất ACK, đối chiếu Warehouse version và audit theo WarehouseId hoặc
correlation ID trước khi quyết định gửi lệnh mới. Với Create, tra Code
trong tenant đã chọn để tìm WarehouseId. Host giữ một transaction
đọc tại Control Plane cho tới lúc commit tenant và kiểm tra kết nối một
lần nữa trước commit. Hai phiên SQL vẫn độc lập. Thứ tự thu hồi khi phiên
Control Plane rớt sau lần kiểm tra cuối và trước tenant commit còn
**NOT_VERIFIED**. SDK tenant, production restore và cutover thuộc các mốc
tiếp theo.
