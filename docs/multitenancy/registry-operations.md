# MT-01B — Vận hành tenant registry

CLI `--tenant-registry` dành cho System operator có quyền ở Control Plane. Chạy CLI từ bản build đã áp dụng migration Control Plane `20261206150000` qua `--migrate`. Khi triển khai trên database có dữ liệu thật, tuân theo inventory, backup, diễn tập restore và cutover/rollback của [ADR-007](../decisions/ADR-007-tenant-per-database.md) và [roadmap](roadmap.md).

## Quyền truy cập

Các lệnh restore, retire và decommission thuộc [quy trình vòng đời MT-07](tenant-lifecycle.md).

- Cấu hình `ConnectionStrings:TenantRegistryOperator` qua nguồn bí mật của môi trường. Với biến môi trường dùng `ConnectionStrings__TenantRegistryOperator`. Kết nối phải trỏ đến Control Plane đã migrate.
- DBA cấp user SQL riêng cho từng operator hoặc danh tính automation và chỉ cấp role `TenantRegistryOperator` để thực thi `platform.ApplyTenantRegistryCommand`. Role có quyền thao tác registry ở scope System. Danh tính chạy HTTP host không cần role này. Audit dùng SQL `ORIGINAL_LOGIN()`, nên nhiều người dùng chung một SQL login sẽ có cùng actor trong audit.
- Dùng Organization ID đã có trong Control Plane. Cấp quyền theo Organization và tạo organizations nằm ngoài CLI này.

## Lệnh và kết quả

```text
dotnet SerenityApi.Web.dll --tenant-registry create <organization-id> <operation-id> <code> "<display-name>"
dotnet SerenityApi.Web.dll --tenant-registry suspend <organization-id> <operation-id> <tenant-id>
```

- **Create** chỉ nhận Organization đang `ACTIVE`. Tenant mới là `PENDING`, revision `1`. Database mapping được cấp ở bước provisioning MT-03B.
- **Tenant code** dài từ 1 đến 64 ký tự ASCII, gồm các nhóm chữ hoặc số nối bằng một dấu gạch ngang, ví dụ `North-2`. Code giữ nguyên cách viết và được kiểm tra duy nhất trong Organization theo quy tắc không phân biệt hoa thường.
- **Display name** nhận Unicode, tối đa 200 đơn vị UTF-16. Tên cần ít nhất một ký tự ngoài Unicode whitespace, zero-width space và BOM. Ký tự điều khiển C0/C1 và dấu phân cách dòng/đoạn Unicode bị từ chối ở mọi vị trí. CLI trả `InvalidRegistryCommand` khi đầu vào vi phạm.
- **Suspend** chuyển `ACTIVE` sang `SUSPENDED` và tăng revision đúng một lần. Lệnh suspend mới cho tenant đã `SUSPENDED` ghi receipt `Changed=false` và giữ revision. Các trạng thái `PENDING`, `PROVISIONING`, `FAILED`, `DECOMMISSIONED` trả `RegistryConflict`. Có thể suspend tenant thuộc Organization đã suspend.
- Tạo UUID mới cho mỗi ý định nghiệp vụ. Nếu mất ACK, gửi lại **cùng Organization ID, Operation ID, loại lệnh và toàn bộ payload**. SQL lưu receipt cùng transaction với mutation và trả lại kết quả đã commit, kể cả khi trạng thái hiện tại đã đổi. Dùng lại Operation ID với payload hoặc loại lệnh khác trong cùng Organization trả `RegistryConflict`.
- Stdout khi thành công là JSON gồm `OrganizationId`, `OperationId`, `TenantId`, `State`, `SecurityRevision` và `Changed`. `Changed` mô tả kết quả của lần chạy gốc. Lỗi trả mã 1 qua exit code và thông tin ngắn ở stderr. Sai cú pháp trả mã 2.
- DBA có thể đối soát `platform.TenantRegistryAudit` bằng Organization ID và Operation ID. Audit lưu kết quả commit, actor SQL, thời gian UTC và fingerprint của lệnh. Replay cùng lệnh dùng receipt có sẵn. Giữ các receipt trong chính sách backup và khôi phục Control Plane để duy trì idempotency.

MT-02 và MT-03 sẽ dùng lifecycle và revision để thực thi auth, từ chối token cũ và route kết nối tenant. Trong phạm vi MT-01B, suspend cập nhật Control Plane.

Khi nâng từ MT-01A, migration kiểm tra cả các tenant đã tồn tại. Nếu có tenant vi phạm `CK_PlatformTenants_RegistryLabels`, migration dừng và giữ dữ liệu gốc để operator đối soát trước khi chạy lại.
