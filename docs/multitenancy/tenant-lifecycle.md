# Vận hành vòng đời tenant

MT-07 bổ sung lệnh operator vào `--tenant-registry` sau khi áp dụng migration Control Plane `20261206230000` bằng `--migrate`. Danh tính chạy HTTP host không cần role operator. Tenant database tiếp tục dùng migration nghiệp vụ hiện hành.

| Lệnh | Điều kiện và kết quả | Connection string và role cùng tên |
| --- | --- | --- |
| `suspend` | `ACTIVE → SUSPENDED`. Tăng revision một lần. Token, refresh và work binding cũ của tenant bị từ chối khi thao tác suspend đã commit. | `TenantRegistryOperator` |
| `retire` | `ACTIVE/SUSPENDED → RETIRED`. Dừng quyền phục vụ của tenant và giữ mapping. | `TenantRegistryOperator` |
| `inspect` | Đọc trạng thái, xác minh catalog và trả schema version nếu kiểm tra thành công. Áp dụng cho tenant có mapping và đang `ACTIVE`, `SUSPENDED` hoặc `RETIRED`. | `TenantRestoreOperator` |
| `restore` | `SUSPENDED → ACTIVE` khi Organization đang active, catalog và schema đã được xác minh, và rowversion tenant còn khớp phép xác minh. Ghi change ID và schema version vào audit. | `TenantRestoreOperator` đọc kế hoạch, `TenantRestoreVerifier` commit |
| `approve-decommission` | Ghi phê duyệt cho tenant đang `RETIRED`, tại revision hiện tại, với change ID của hồ sơ vận hành. | `TenantDecommissionApprover` |
| `decommission` | `RETIRED → DECOMMISSIONED` khi có phê duyệt khớp tenant, Organization, revision và change ID. Database, mapping đã giữ chỗ và lịch sử audit được lưu lại. | `TenantDecommissionOperator` |

Cấu hình từng kết nối qua `ConnectionStrings__<tên>` hoặc nguồn bí mật tương đương, trỏ về Control Plane có thẩm quyền. DBA cấp role và quyền catalog phù hợp cho từng danh tính. Chỉ cấp credential `TenantRestoreVerifier` cho quy trình chạy CLI restore tin cậy. Danh tính SQL chỉ có role `TenantRestoreOperator` được đọc kế hoạch và inspect. Role approver và role decommission tách riêng, một solo operator có thể được cấp cả hai. Việc phê duyệt vẫn phải có receipt trước khi decommission.

```text
dotnet SerenityApi.Web.dll --tenant-registry suspend <org> <operation> <tenant>
dotnet SerenityApi.Web.dll --tenant-registry retire <org> <operation> <tenant>
dotnet SerenityApi.Web.dll --tenant-registry inspect <org> <operation> <tenant>
dotnet SerenityApi.Web.dll --tenant-registry restore <org> <operation> <tenant> <change>
dotnet SerenityApi.Web.dll --tenant-registry approve-decommission <org> <operation> <tenant> <change>
dotnet SerenityApi.Web.dll --tenant-registry decommission <org> <operation> <tenant> <change>
```

Mỗi mutation dùng Operation ID riêng. Nếu mất ACK, gửi lại cùng loại lệnh, Organization, Operation ID, Tenant ID và change ID đã dùng. SQL trả receipt gốc cho replay khớp, kể cả sau khi tenant đã chuyển trạng thái. `inspect` là phép đọc. `platform.TenantRegistryAudit` giữ actor SQL, thời điểm UTC, loại lệnh, revision, kết quả và thông tin phê duyệt hoặc xác minh thích hợp. Giữ audit và tombstone trong chính sách lưu giữ Control Plane.

## Phục hồi tenant database

1. Xác định tenant và mapping từ cấu hình phía server. Chuẩn bị inventory, backup, kiểm tra bản backup và phương án cutover, rollback. Suspend tenant trước khi thay catalog từ backup. Giữ Control Plane hiện tại làm nguồn quyền và token.
2. DBA phục hồi **tenant database** bằng quy trình SQL Server đã duyệt. Kiểm tra tính nhất quán của database sau restore, đối chiếu tenant identity, dữ liệu, audit và phiên bản migration. Cập nhật cấu hình mapping phía server nếu cutover sang catalog đã phục hồi.
3. Chạy `inspect`. Lệnh kiểm tra identity, phiên bản tenant, tên các cột Warehouse/audit cần thiết, khóa duy nhất Code và metadata của ràng buộc audit. DBA đối chiếu đầy đủ kiểu cột, định nghĩa ràng buộc và dữ liệu trong bước 2. Nếu sai mapping hoặc drift được phát hiện, tenant vẫn đóng.
4. Chạy `restore` cùng change ID. CLI giữ khóa phối hợp với migration tenant đến khi commit trạng thái và audit tại Control Plane. Khóa này phối hợp các lệnh ứng dụng. Giữ cửa sổ bảo trì độc quyền đối với RESTORE và DDL do DBA chạy trực tiếp. SQL kiểm tra lại rowversion trước khi chuyển trạng thái. Token cũ mang revision trước restore hết quyền sử dụng. Đăng nhập mới áp dụng grants và membership hiện tại.

Backup tenant chỉ chứa dữ liệu nghiệp vụ. Trường hợp khôi phục **Control Plane** cần quy trình offline riêng để giữ tombstone và ngăn phục hồi tài khoản, grants hoặc token đã thu hồi. Xem [hướng dẫn phục hồi host](../operations/deployment-and-upgrades.md).

## Công việc nền và quan sát

Mã job tenant nội bộ có thể gọi `TenantWorkerScope.RunAsync` với tenant ID và revision của Tenant và Organization đã ghi tại lúc duyệt work. Scope kiểm tra registry và giữ khóa đọc Control Plane trong lúc callback chạy trên kết nối tenant đã xác minh. Suspend có hiệu lực với work sau commit. Quản lý kết quả mutation giữa hai SQL database vẫn theo hợp đồng riêng của job.

Meter `SerenityApi.Multitenancy` cung cấp `serenity.tenant.lifecycle.operations` theo thao tác và kết quả, cùng `serenity.tenant.catalog.failures` theo lỗi có mã. Audit SQL là nguồn đối soát lâu dài cho CLI ngắn hạn. Vì signing/encryption thuộc authority dùng chung, xoay khóa qua cấu hình managed hiện có. Triển khai khóa mới ở index 0, giữ khóa cũ trong nhóm overlap cho tới khi artifact hợp lệ hết thời hạn và xác minh rollover. Xem [hướng dẫn xoay khóa](../operations/deployment-and-upgrades.md).
