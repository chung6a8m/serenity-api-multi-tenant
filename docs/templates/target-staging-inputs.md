# Mẫu điền đầu vào staging đích — Bước 0–1

Cơ sở `main` tại `b94e4b3234c166e2d234a853e9319d6b5701c9cb`. **Staging đích BLOCKED. Production NO-GO. Chưa mở traffic production.** [Checklist staging đích](../multitenancy/target-staging-checklist.md) · [Biên bản tiền kiểm](../evidence/target-staging-preflight-01/closeout.md)

Sao chép mẫu vào nơi làm việc nội bộ rồi thay các trường `<điền>`. Ghi `BLOCKED — <đầu vào còn thiếu>` nếu chưa có thông tin. Trường credential chỉ điền tham chiếu như `secret-ref:staging/sql/runtime-a` hoặc `danh tính tích hợp` nếu dùng xác thực tích hợp. Giữ mật khẩu, token, khóa riêng và chuỗi kết nối trong kho bí mật của staging.

## Host staging

| Trường | Giá trị |
| --- | --- |
| Hostname hoặc ID máy staging, OS/kiến trúc | <điền> |
| Cách truy cập và deploy, cổng hoặc đường bastion/VPN nếu có | <điền> |
| Danh tính deploy, danh tính chạy host và tham chiếu secret nếu cần | <điền> |
| Đường mạng từ host staging tới SQL, nguồn kết nối được phép | <điền> |

## Endpoint SQL Server và mapping

Ghi endpoint theo dạng `host[:port]` hoặc `host\instance`. Nếu các catalog dùng endpoint khác nhau, ghi rõ trong từng dòng. Cột `ConnectionKey` nhận khóa cấu hình phía server.

| Trường | Giá trị |
| --- | --- |
| Endpoint mặc định, phiên bản/edition SQL Server | <điền> |
| Cách xác thực, yêu cầu TLS và nguồn tin cậy | <điền> |
| Fixture A/B được phép dùng, ví dụ tên bộ dữ liệu synthetic đã chọn | <điền> |

| Vai trò catalog | Endpoint hoặc mặc định | Tên database | Organization/Tenant ID hoặc mã registry | ConnectionKey hoặc khóa cấu hình Control Plane |
| --- | --- | --- | --- | --- |
| Control Plane | <điền> | <điền> | Không áp dụng | <điền> |
| Tenant A | <điền> | <điền> | <điền cả Organization và Tenant> | <điền> |
| Tenant B | <điền> | <điền> | <điền cả Organization và Tenant> | <điền> |

## Danh tính và quyền theo vai trò

Ghi catalog đích và grants/role đã cấp hoặc dự kiến. Mỗi dòng runtime dùng tham chiếu riêng.

| Vai trò | Danh tính kỹ thuật và tham chiếu secret | Catalog và quyền cần xác nhận |
| --- | --- | --- |
| Runtime Control Plane | <điền> | <điền> · Đọc registry và DML cần cho auth/fence. Kiểm chặn DDL, backup/restore, đổi quyền và thao tác operator. |
| Runtime A | <điền> | <điền> · Warehouse và audit tại A. Kiểm truy cập B bị chặn. |
| Runtime B | <điền> | <điền> · Warehouse và audit tại B. Kiểm truy cập A bị chặn. |
| Migration/provisioning | <điền danh tính và tham chiếu cho từng luồng> | <điền> · Migration đúng stream và provisioning trên fixture A/B. |
| Backup/restore vật lý | <điền danh tính ghi backup và danh tính đọc/restore> | <điền> · Quyền kho, verify checksum và restore vào catalog thử riêng. |
| Registry operator nếu thử suspend | <điền> | <điền> · Control Plane, `TenantRegistryOperator`. |
| Restore operator | <điền> | <điền> · Control Plane, `TenantRestoreOperator` cho lập kế hoạch và `inspect`. |
| Restore verifier | <điền> | <điền> · Control Plane, `TenantRestoreVerifier` cho finalize qua quy trình được cấp quyền. |

- [ ] Xác nhận có quyền chạy migration và kiểm quyền dương/âm trên fixture A/B.
- [ ] Xác nhận có quyền thử mất kết nối riêng Control Plane hoặc B trên fixture và khôi phục sau thử.
- [ ] Ghi mục còn BLOCKED và đầu mối cấp quyền hoặc cung cấp thông tin · <điền>.

[Vòng đời tenant và phân quyền restore](../multitenancy/tenant-lifecycle.md) · [Quyền registry operator](../multitenancy/registry-operations.md)
