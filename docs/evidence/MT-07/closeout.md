# MT-07 — Vòng đời tenant

**LOCAL_VERIFIED** tại `72157d85dc60cf6c285afb34c7c23f0cb3f6053e`, ngày 2026-12-06 (Asia/Bangkok). Base `main` là `9e4dbb34e0d6670efc7b3c208cbbc2539ee9dd30`. Laptop Windows dùng .NET SDK 10.0.404 và SQL Server Developer 2017 14.0.2150.2 qua Windows Authentication. Các ca vòng đời chạy với một Control Plane và hai tenant catalog tổng hợp A/B. A/B dùng cùng Warehouse ID và Code, marker đọc khác nhau để xác định catalog thực.

| Kiểm tra | Quan sát |
| --- | --- |
| Suspend | SQL giữ khóa khi work A đang chạy. Lệnh suspend chờ tới khi work kết thúc và tăng revision một lần. HTTP và refresh A bị từ chối sau commit. Work A cũ bị chặn và B tiếp tục đọc đúng catalog. |
| Retire | A chuyển sang `RETIRED`; token và work binding của A bị từ chối. Restore từ trạng thái này bị chặn. Bài test giữ khóa SQL để chứng minh lệnh suspend và retire cạnh tranh được tuần tự hóa. |
| Restore | `BACKUP ... COPY_ONLY, CHECKSUM`, `RESTORE VERIFYONLY`, `RESTORE DATABASE ... CHECKSUM` và `DBCC CHECKDB` chạy trên catalog tổng hợp A. Mapping A trỏ B, FK audit bị vô hiệu hóa và rowversion cũ đều bị từ chối. Sau khi phục hồi A, Warehouse trở về dữ liệu backup, token cũ vẫn trả 401 và token mới chỉ nhận quyền còn hiệu lực tại Control Plane. Role lập kế hoạch bị SQL chặn nếu gọi finalize trực tiếp. |
| Decommission | Lệnh thất bại khi thiếu phê duyệt hoặc dùng phê duyệt của tenant khác. Approval và decommission có receipt riêng gắn với tenant, revision, change ID và actor SQL. A chuyển sang `DECOMMISSIONED`, giữ dữ liệu và mapping. B tiếp tục phục vụ. |
| Rollover khóa | Managed host dùng cùng Control Plane qua các lần restart. Trong overlap, cả hai bearer cũ đọc đúng catalog và cả hai refresh thành công. Sau khi gỡ khóa overlap, bearer cũ và refresh cũ chưa xoay bị từ chối, bearer cấp qua khóa mới hoạt động đúng tenant. |
| Audit và metrics | So sánh replay với receipt gốc, từ chối thay đổi payload trên cùng Operation ID, giữ receipt suspend qua migration Control Plane và đo counter cho decommission thành công và schema drift. |

## Lệnh và kết quả

Dùng `SAPI_SQL_TEST_CONNECTION` trỏ SQL Server local có quyền tạo, backup và restore catalog đồng thời cho hai tenant tổng hợp.

| Lệnh | Kết quả |
| --- | --- |
| `dotnet build SerenityApi.slnx --artifacts-path artifacts/mt-07/receipt-build -p:RestoreLockedMode=true` | 0 warning, 0 error · `receipt-build.txt` |
| `dotnet test --project tests/SerenityApi.IntegrationTests --artifacts-path artifacts/mt-07/receipt-build --no-build` | 337 pass, 0 fail, 1 explicit skip · `receipt-full.txt` |
| `dotnet test --project tests/SerenityApi.IntegrationTests --artifacts-path artifacts/mt-07/receipt-build --no-build -- --filter-class SerenityApi.IntegrationTests.TenantLifecycleTests --filter-class SerenityApi.IntegrationTests.BootstrapTests --filter-class SerenityApi.IntegrationTests.TenantRegistryOperationTests --filter-class SerenityApi.IntegrationTests.TenantProvisioningTests --filter-class SerenityApi.IntegrationTests.TenantRoutingTests` | 15 pass, 0 fail, 0 skip · `receipt-targeted.txt` |
| `dotnet test --project tests/SerenityApi.SdkTests --artifacts-path artifacts/mt-07/receipt-build --no-build` | 35 pass, 0 fail, 0 skip · `receipt-sdk.txt` |
| `node scripts/api-contract.mjs check` và `node scripts/api-contract.mjs check-tenant` | Cả hai pass. Tenant OpenAPI export khớp snapshot byte-for-byte. |

Log cục bộ nằm dưới `artifacts/mt-07/`. SHA-256 của `receipt-targeted.txt` là `2EFC33532AE67931AF8C07FB7F1F2654EE1FB683DA31E23A2124F67171133701`. SHA-256 của `receipt-full.txt` là `BC74B32332F1F86197BF9F84C5B8FAB5F5BFC68EAD4CAE2C290443FED3902ED0`. Suite mặc định bỏ qua ca explicit `RefreshLifecycleTests.RestoredSnapshotRequiresOfflineInvalidationBeforeReopeningTraffic`; ca restore tenant MT-07 đã chạy và đạt.

## Giới hạn

Receipt restore áp dụng cho catalog nghiệp vụ. Khôi phục Control Plane và cutover dữ liệu production cần diễn tập riêng. Bài test job gọi worker gate với binding đã ghi và kiểm tra tranh chấp khóa SQL. Repo hiện chưa có queue nghiệp vụ tenant chạy production. Kiểm tra drift xác minh các điều kiện mô tả trong [runbook](../../multitenancy/tenant-lifecycle.md), cùng khóa phối hợp với migration của ứng dụng. DDL và RESTORE do DBA chạy trực tiếp cần cửa sổ bảo trì. `MT-OPS-04` và xác minh CI final HEAD thuộc MT-08.
