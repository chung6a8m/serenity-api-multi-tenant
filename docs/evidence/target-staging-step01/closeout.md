# Staging đích — Bước 0 và bước 1

**Kết luận · Candidate đã chốt. Quyền SQL và định tuyến A/B đạt LOCAL_VERIFIED trên laptop. Staging đích còn BLOCKED. Production vẫn NO-GO.** Kiểm chứng ngày 2026-12-06 theo giờ Asia/Bangkok.

## Bước 0 — Candidate và đầu vào

| Hạng mục | Đã chốt hoặc còn thiếu |
| --- | --- |
| Candidate Release | Source `c8428f91305e27c7699b8bc4d6577867191d5bf7` trùng `main` trên laptop và GitHub. Tracked source khớp commit khi bỏ qua khác biệt EOL. Manifest báo working tree có thay đổi do EOL và kế hoạch Markdown ngoài Git. |
| Package | Framework-dependent, .NET SDK `10.0.404`, Windows `10.0.26300`. Đối chiếu SHA-256 của 140 tệp. Manifest `528C9B44D005C187EC90077C866418CA2C636210B21C097512A21D0C954CCDF4`. Host DLL `C55AE7ACC7537CD1D8A7C06AD059A3D662CD6FE88EB4F8B4B70317B2E56A1550`. |
| Package rollback tham chiếu | Bản `29667a74322c1a568d89c64ac1321acf2029a20b` đã qua rollback package ở chặng 4. DLL `8EBC60BC7ECAD58BFC8A668E7FB9F38120130805577D0CD87B010CA23038B2EF`. |
| Cấu hình lab | SQL Server Developer 2017 `14.0.2150.2`, một instance local, một Control Plane và hai catalog riêng. SQL logins synthetic cho từng vai trò, managed profile bật và proof mode tắt. Web client `stage-web`, native registration `stage-native`, Chrome `158.0.8127.108`, Node.js `26.13.1`, ingress một hop loopback. Fingerprint khóa/chứng chỉ thử nằm trong receipt. |
| Hosted CI đúng SHA | `windows-clients` in_progress, `bootstrap` success và `mt08-gate` còn NOT_VERIFIED tại mốc chốt. [Hosted CI](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47664986010) |
| Đầu vào staging đích | **BLOCKED** vì chưa có hostname/ingress, SQL endpoint/topology/edition, quyền truy cập và các danh tính runtime, migration/provision, backup/restore, operator/verifier của môi trường đích. Cấu hình client, khóa và kho backup phải chốt cùng môi trường đó. |
| Dữ liệu và mục tiêu vận hành | **BLOCKED** ở phạm vi đích. Chưa có inventory/mapping legacy đại diện, phạm vi pilot, ngân sách tải/soak, RPO/RTO, retention, cửa sổ cutover và kênh alert/người nhận. |

## Bước 1 — Quyền và định tuyến A/B trên laptop

| Ca | Bằng chứng quan sát |
| --- | --- |
| Runtime Control Plane | Login CP riêng, `db_owner=0`, managed readiness 200. SQL chặn DDL với 262 và gọi thủ tục lifecycle với 229. Quyền hiệu lực BACKUP DATABASE và ALTER ANY ROLE bằng 0. Cả hai migration hàng rào hiện diện, 10 trigger bảo vệ bật, không còn hàng rào sau giao dịch ghi bình thường. |
| Runtime A và B | Login SQL A/B riêng, `db_owner=0`. Mỗi login bị chặn khi mở catalog bên kia. Qua HTTP, mỗi tenant ghi cùng Code và nhận 200, có đúng một audit ở catalog tương ứng. Đọc chéo ID trả 404 cả hai chiều. Seed ban đầu dùng ID/Code trùng và marker khác. |
| Migration và provisioning | Login migration có `db_owner` trong catalog synthetic, tách khỏi runtime và provisioning. Provisioning role chạy checkpoint A/B; mỗi catalog đạt schema `20261206220000`, replay giữ Operation ID/Attempts. Cấu hình trỏ catalog đã thuộc tenant khác bị từ chối với `TenantDatabaseIdentityMismatch`. Tenant lỗi ở `FAILED`, A/B tiếp tục đọc được. |
| Backup/restore và verifier | Login `db_backupoperator` của A tạo backup checksum. DBA local chạy `RESTORE VERIFYONLY`. Restore operator inspect đúng schema, bị SQL từ chối finalize trực tiếp với 51103. Verifier finalize thành công và có đúng một audit mang danh tính verifier. Lượt trỏ catalog restore sai bị từ chối, A vẫn Suspended và không có audit finalize. Physical restore và ACL kho backup bằng danh tính staging đích còn BLOCKED. |
| MT-DB-02/03 | Chỉ B offline thì A 200, B 503. Control Plane offline thì A/B đều 503. Mapping A trỏ B cũng trả 503 trong khi B 200. Khôi phục cấu hình/SQL và restart host để làm sạch pool, A/B đọc lại đúng marker, audit vẫn 1/1. |
| MT-DATA-03 | Lượt riêng dùng bản chẩn đoán cùng source với điểm chèn lỗi tạm và các login runtime tách biệt. Khi phiên Control Plane rớt sát commit, SQL chặn thu hồi xung đột bằng 51068. Warehouse trả 503, có 0 dòng ghi và 0 audit, hàng rào được giải phóng. Thu hồi lại thành công, A trả 403 và B 200. |

Các kiểm tra trên dùng danh tính và grant thử của laptop. Bước 1 trên staging đích vẫn **BLOCKED** cho tới khi có endpoint, chính sách grant đích và quyền chạy các ca dương/âm trên catalog thử. Bước này chưa thực thi diễn tập restore vật lý hay cụm mất phụ thuộc trên hạ tầng đích.

## Receipt và kiểm chứng

Artifact và log đã lọc nằm ở `artifacts/production-readiness/target-staging-step01-c8428f9/`. Lệnh publish là `pwsh -NoProfile -File scripts/Publish-SapiHost.ps1 -OutputDirectory artifacts/production-readiness/target-staging-step01-c8428f9/host`. Ba harness là `step01-laptop.mjs`, `step01-negative.mjs` và `step01-fence.mjs`. Bản chẩn đoán thêm điểm dừng ngoài source tracked. Password SQL synthetic được tạo trong bộ nhớ cho từng lượt. Catalog, login và backup tạm đã dọn.

| Receipt | SHA-256 |
| --- | --- |
| `lab-attempt2.txt` | `06B68520A3DA8A3E62B0AE6C9751FAA417CAF4A0D5AFB4106BAE6C99B69610A7` |
| `lab-negative.txt` | `94745F478930A6DD4934A3615B13E1BAC2315842587A5A291FF9E017A42EE653` |
| `lab-fence.txt` | `411C20968DDECEB2FA9D32DA8AED8FE7935EEDC365F5D43C4BDAB034C7B2BA03` |
| `diagnostic-host/SerenityApi.Web.dll` | `28508757EE55287D025A11609B3BFBE26D2E43AEAFFF8448766C335923065CD7` |

[Kế hoạch staging đích](../../superpowers/plans/2026-12-06-target-staging-verification.md) · [Hồ sơ GO/NO-GO trên main](../production-stage5/closeout.md) · [Điều kiện mở production](../../multitenancy/production-readiness.md)
