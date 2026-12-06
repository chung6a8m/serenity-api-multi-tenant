# Bản nháp đầu vào staging đích — Bước 0–1

Cơ sở `main` tại `1e43fbadc41a2292cd9dd013a3232ff61d9cb072`. **Staging đích BLOCKED. Production NO-GO. Chưa mở traffic production.** Cột laptop ghi bằng chứng đã có. Khi có thông tin staging đích, điền vào cột cuối và giữ kết quả kiểm chứng theo từng môi trường. [Mẫu đầu vào](../templates/target-staging-inputs.md) · [Checklist staging đích](target-staging-checklist.md)

Các ô credential dùng ID hoặc đường dẫn tham chiếu trong kho bí mật, ví dụ minh họa `secret-ref:staging/sql/runtime-a`. Với danh tính tích hợp, ghi tên danh tính kỹ thuật. Giữ giá trị mật khẩu, token, khóa riêng và chuỗi kết nối trong kho bí mật.

## Host staging

| Trường | Laptop đã xác minh | Staging đích cần bổ sung |
| --- | --- | --- |
| Hostname hoặc ID máy, OS và kiến trúc | Máy local, Windows x64 `10.0.26300`, .NET SDK `10.0.404`. | **BLOCKED** · <hostname hoặc ID máy, OS, kiến trúc>. |
| Truy cập, deploy, cổng hoặc bastion/VPN | Publish Release bằng PowerShell trên laptop. Artifact từ `0a9f83a` đã đối chiếu SHA-256 140/140 tệp. | **BLOCKED** · <cách truy cập và deploy, cổng hoặc bastion/VPN nếu có>. |
| Danh tính deploy và chạy host | Publish bằng phiên local. Lượt tiền kiểm gần nhất chỉ build và đọc metadata SQL. | **BLOCKED** · <danh tính deploy, danh tính chạy host, tham chiếu secret nếu cần>. |
| Đường mạng từ host tới SQL | `sqlcmd` kết nối `localhost` từ laptop. | **BLOCKED** · <đường mạng và nguồn được phép kết nối từ host staging>. |

## Endpoint SQL Server và mapping Control Plane/A/B

| Trường | Laptop đã xác minh | Staging đích cần bổ sung |
| --- | --- | --- |
| Endpoint, phiên bản và edition | `localhost`, SQL Server Developer 2017 `14.0.2150.2`. | **BLOCKED** · <host/instance/cổng, phiên bản/edition, endpoint riêng nếu có>. |
| Xác thực và TLS | Truy vấn local dùng Windows Integrated Authentication và `sqlcmd -C` cho kết nối thử. Phiên chỉ đọc metadata tại `master` có `sysadmin=1`. | **BLOCKED** · <cơ chế xác thực, yêu cầu TLS và nguồn tin cậy>. |
| Fixture | Lượt A/B trước dùng catalog synthetic tách riêng, Warehouse ID/Code trùng và marker khác. Catalog và login thử đã dọn. | **BLOCKED** · <tên fixture A/B được phép dùng>. |
| Control Plane | Một catalog Control Plane synthetic trên instance local, tách catalog nghiệp vụ. `master` là catalog dùng cho probe metadata. | **BLOCKED** · <endpoint hoặc mặc định, tên catalog, khóa cấu hình Control Plane>. |
| Tenant A | Catalog synthetic riêng, khóa fixture `mt06-A`. | **BLOCKED** · <endpoint hoặc mặc định, tên catalog, Organization ID hoặc mã, Tenant ID hoặc mã, ConnectionKey>. |
| Tenant B | Catalog synthetic riêng, khóa fixture `mt06-B`. | **BLOCKED** · <endpoint hoặc mặc định, tên catalog, Organization ID hoặc mã, Tenant ID hoặc mã, ConnectionKey>. |

[Tiền kiểm laptop từ `0a9f83a`](../evidence/target-staging-preflight-01/closeout.md) · [Bằng chứng SQL A/B trên fixture laptop](../evidence/target-staging-step01/closeout.md)

## Danh tính và quyền theo vai trò

| Vai trò | Bằng chứng trên fixture laptop | Staging đích cần bổ sung |
| --- | --- | --- |
| Runtime Control Plane | Login riêng, `db_owner=0`, readiness 200. DDL và thao tác lifecycle bị chặn bởi SQL. | **BLOCKED** · <danh tính, tham chiếu secret, catalog và grants đọc registry/DML auth/fence>. Cần xác minh các quyền bị chặn. |
| Runtime A | Login riêng, `db_owner=0`, ghi và audit tại A, mở B trực tiếp bị chặn. | **BLOCKED** · <danh tính, tham chiếu secret riêng cho A, grants Warehouse/audit tại A>. |
| Runtime B | Login riêng, `db_owner=0`, ghi và audit tại B, mở A trực tiếp bị chặn. | **BLOCKED** · <danh tính, tham chiếu secret riêng cho B, grants Warehouse/audit tại B>. |
| Migration/provisioning | Danh tính migration và provisioning tách riêng. Provisioning A/B và kiểm tra catalog sai identity đã chạy trên fixture. | **BLOCKED** · <danh tính và tham chiếu theo luồng, catalog và quyền migration/provisioning>. |
| Backup/restore vật lý | Login thử `db_backupoperator` của A tạo backup checksum, DBA local xác minh backup. Restore vật lý đã diễn tập riêng trên laptop. | **BLOCKED** · <danh tính ghi backup, danh tính đọc/restore, tham chiếu secret, ACL kho và catalog restore thử>. |
| Registry operator nếu thử suspend | Lệnh lifecycle dùng role `TenantRegistryOperator` riêng trên fixture. | **BLOCKED** · <danh tính và tham chiếu secret nếu ca thử cần suspend>. |
| Restore operator | `inspect` đúng schema, finalize trực tiếp bị SQL chặn với 51103. | **BLOCKED** · <danh tính, tham chiếu secret, quyền `TenantRestoreOperator` trên Control Plane>. |
| Restore verifier | Finalize thành công trên catalog hợp lệ, ghi đúng một audit của verifier. | **BLOCKED** · <danh tính, tham chiếu secret, quyền `TenantRestoreVerifier` trên Control Plane>. |

[Phân quyền vận hành tenant](tenant-lifecycle.md) · [Quyền registry operator](registry-operations.md) · [Diễn tập restore trên laptop](../evidence/target-staging-step04/closeout.md)

- [ ] **BLOCKED** · Xác nhận phạm vi được phép chạy migration và kiểm quyền dương/âm trên fixture A/B.
- [ ] **BLOCKED** · Xác nhận được thử mất kết nối riêng Control Plane hoặc B và được khôi phục fixture sau thử.
- [ ] **BLOCKED** · Ghi đầu mối cấp quyền hoặc cung cấp thông tin · <điền>.
