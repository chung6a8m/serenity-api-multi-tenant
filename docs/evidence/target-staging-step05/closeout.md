# Staging đích — Bước 5: Hồ sơ GO/NO-GO

**Quyết định ngày 2026-12-07 (Asia/Bangkok) · Production NO-GO · Staging đích BLOCKED.** Đối chiếu hồ sơ tại `main` `cbe124019792d7a73e053e33da8dd5f7b3147e43` sau PR #22. Kết quả **LOCAL_VERIFIED** giữ theo source, artifact và phạm vi laptop của từng lượt. Bước 5 chốt hồ sơ bằng chứng hiện có. Chưa mở traffic production. [Kế hoạch staging đích](../../superpowers/plans/2026-12-06-target-staging-verification.md#5-gói-evidence-và-chốt-hồ-sơ) · [Điều kiện mở production](../../multitenancy/production-readiness.md)

## Bằng chứng bước 0–4

| Bước | Kết quả đã đối chiếu | Source và receipt |
| --- | --- | --- |
| 0 · Candidate | Package Release laptop có 140/140 tệp khớp manifest. SQL Server Developer 2017 `14.0.2150.2`, một Control Plane, hai catalog tenant, managed profile và HTTPS loopback. Artifact và cấu hình phát hành trên staging đích còn **BLOCKED**. | `c8428f91305e27c7699b8bc4d6577867191d5bf7`. [Candidate và đầu vào](../target-staging-step01/closeout.md#bước-0--candidate-và-đầu-vào) |
| 1 · SQL A/B | **LOCAL_VERIFIED** cho grants theo vai trò, kiểm chéo catalog, MT-DB-02/03 và MT-DATA-03. B offline cho A 200/B 503, Control Plane offline cho A/B 503. Lượt chẩn đoán mất phiên Control Plane cho HTTP 503, SQL 51068 khi thu hồi xung đột, 0 ghi và 0 audit. | Cùng source bước 0, bản chẩn đoán riêng cho hàng rào. [Receipt HTTP/SQL](../target-staging-step01/closeout.md#bước-1--quyền-và-định-tuyến-ab-trên-laptop) |
| 2 · Ingress và client | **LOCAL_VERIFIED** qua HTTPS loopback cho trust/proxy/CORS/callback, web/native A/B và MT-AUTH-05. Mất ACK sau refresh đã commit, generation chỉ tăng một lần, có kiểm replay, restart và giữ tenant binding. Quota phục hồi qua restart, cửa sổ tự hết hạn chưa đo. | `31e08e20bd5635bc00e6d28cf4ed943eff2869ed`. [Receipt ingress, web/native và MT-AUTH-05](../target-staging-step02/closeout.md) |
| 3 · Vận hành | Tiền kiểm laptop và receipt lịch sử xác nhận 10 sự kiện `firing`/`resolved` ở năm rule qua bộ nhận file thử. Chặng 5 trên laptop còn có số đo tải ngắn và diễn tập đóng/mở proxy loopback. Kênh thật, diễn tập ingress đích và tải đại diện đều **BLOCKED**. | Tiền kiểm `6accc7489b0d6ed0cfe2b1b1b9cc1e79e4ee86fc`, tham chiếu lượt lịch sử `0f5c38d1406c3571dee89c620272b41a21c6c04d`. [Receipt tiền kiểm](../target-staging-step03/preflight.json) · [Hồ sơ bước 3](../target-staging-step03/closeout.md) · [Hồ sơ tải và cảnh báo laptop](../production-stage5/closeout.md) |
| 4 · Restore và cutover | **LOCAL_VERIFIED** trên fixture Warehouse 750 dòng (A/B 600/150). Restore Control Plane đối soát fence và ledger trước khi vô hiệu hóa phiên offline, RPO/RTO 654 ms / 6,920 s. Restore A giữ quyền hiện hành và B tiếp tục phục vụ, RPO/RTO 513 ms / 7,454 s. Cutover đối soát digest A/B. Rollback trước lần ghi quay về legacy. Sau lần ghi, dừng chuyển ngược và quay về package tenant tương thích, giữ bản ghi đã commit và quyền đã thu hồi. | `d1aa515febafc9a4300cada2a215b28616a37282`. [Hồ sơ và lệnh chạy](../target-staging-step04/closeout.md) · [Receipt HTTP/SQL](../target-staging-step04/rehearsal.json) |

Ba manifest laptop có 140 tệp mỗi gói. Tổng cộng đối chiếu 420/420 mục publish và 27 checksum artifact/receipt được tham chiếu. Chênh lệch từ các source đã build đến mốc chốt chỉ nằm trong `docs/`. Mốc chốt hồ sơ chưa có package triển khai và cấu hình phát hành đã chốt cho staging đích.

## Snapshot CI theo SHA

Snapshot lúc **00:04:48 ICT ngày 2026-12-07**. `bootstrap` và `windows-clients` là hai job phụ thuộc của `mt08-gate`. Gate chưa xuất hiện trong cả ba danh sách job tại mốc chốt, kết quả gate còn **NOT_VERIFIED**. Theo dõi kết quả hosted trên đúng SHA phát hành khi chọn được artifact đích.

| SHA | `bootstrap` | `windows-clients` | Run |
| --- | --- | --- | --- |
| `c8428f9` · bước 0 | success | in_progress | [Hosted CI bước 0](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47664986010) |
| `d1aa515` · bản build bước 4 | success | in_progress | [Hosted CI bước 4](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47675026687) |
| `cbe1240` · mốc chốt | in_progress | in_progress | [Hosted CI trên main](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47676496681) |

## Điều kiện còn mở và thứ tự xử lý

Chủ dự án là người chịu trách nhiệm chọn đầu vào, cấp hoặc xác nhận quyền của từng danh tính vận hành, chạy lại theo thứ tự và ký quyết định phát hành. Chủ dự án có thể kiêm operator trong đợt staging, dùng đúng danh tính kỹ thuật cho mỗi vai trò.

| Điều kiện | Trạng thái | Việc còn lại và receipt để đóng |
| --- | --- | --- |
| Bản phát hành | **BLOCKED** ở staging đích. Gate hosted của snapshot còn **NOT_VERIFIED**. | Chọn SHA, hash package triển khai và rollback, hostname, config đã lọc, SQL edition/topology, phiên bản và đăng ký web/native, TLS và khóa. Lưu run hosted SQL/Windows và `mt08-gate` đúng SHA. |
| Topology và quyền SQL | **BLOCKED** ở đích. | Cấp endpoint và danh tính runtime, migration/provisioning, backup/restore, restore operator/verifier. Chụp grants hiệu lực và kiểm dương/âm từng vai trò. Chạy lại MT-DB-02/03 và MT-DATA-03 với receipt HTTP, SQL, audit, fence và phục hồi A/B. |
| Ingress và client | **BLOCKED** ở đích. | Chốt proxy peer/hop, host allowlist, chuỗi TLS, giờ, issuer, CORS, callback, client registrations và key ring. Qua ingress đích, chạy web/native A/B, MT-AUTH-05, deny backend trực tiếp và xác minh quota hết hạn theo cấu hình. |
| Vận hành | **BLOCKED** ở đích cho cả ba mục. | Chọn route staging, collector/rule/router, kênh nhận, người ACK và mục tiêu phát hiện/ACK. Lưu event ID, delivery, ACK và resolved cho sáu nhóm, gồm Warehouse fence pending. Đóng/mở ingress với probe riêng và bộ đếm forward. Chốt profile dữ liệu/request, peak/soak và ngân sách rồi đo tải, lỗi và đối soát audit A/B. |
| Khôi phục và thu hồi phiên | **BLOCKED** ở đích. | Chốt quyền kho backup/key ring, retention, khả năng đọc chuỗi backup và mục tiêu RPO/RTO. Lặp restore offline Control Plane và catalog A bằng artifact/dữ liệu đích. Ghi LSN, ledger sau watermark, fence, đối soát SQL, ca phiên cũ bị từ chối và số đo trong mục tiêu. |
| Dữ liệu và cutover | **BLOCKED** ở đích. | Duyệt inventory/mapping legacy, tenant và chức năng pilot, owner/account, volume/history, cửa sổ và mốc dừng. Chạy đối soát SQL, private smoke, và rollback ở hai phía của lần ghi đầu tiên. Nếu pilot gồm file/upload/export hoặc business queue, bổ sung MT-DATA-04 cho từng bề mặt. |
| Quyết định phát hành | **NO-GO**. | Sau khi có đủ receipt đích, chủ dự án đối chiếu SHA, hash, phạm vi pilot, cửa sổ và ranh giới rollback rồi ghi quyết định riêng. |

**Ranh giới rollback đã quan sát.** Trước lần ghi nghiệp vụ đầu tiên, có thể quay về legacy khi đã khóa candidate, digest legacy khớp và private smoke đạt. Sau lần ghi, fixture cho legacy 750 dòng và quyền Read toàn cục trong khi candidate có 751 dòng và A deny/B allow. Dừng chuyển ngược. Nhánh đã Local Verified là rollback package tương thích trên các catalog tenant hiện hành, giữ legacy khóa ghi. Áp điều kiện dừng khi sai catalog, mất commit, quyền có thể hồi sinh hoặc vượt cửa sổ đã duyệt. [Biên bản cutover và rollback](../target-staging-step04/closeout.md#cutover-và-rollback)

## Kiểm chứng hồ sơ

Lệnh đối chiếu từ repo root là `pwsh -NoProfile -File artifacts/production-readiness/target-staging-step05-cbe1240/Audit-Step5.ps1`. Bản [báo cáo đối chiếu đã lọc](evidence-audit.json) trong hồ sơ khớp bản `evidence-audit.json` trên laptop, SHA-256 `833B52A76359781A04031C13B0FA1DF81F35E1725DB44E3ABD2F1706603D2C0D`. Báo cáo giữ danh mục 27 checksum, ba manifest, snapshot CI và kết quả truy vấn GitHub environments trống trong phạm vi repository đã kiểm. Các log chi tiết và lệnh runtime ở hồ sơ từng bước. Backup và catalog synthetic đã được dọn theo các biên bản chạy. Retention của kho đích còn phải chốt ở bước 0. Bước 5 đối chiếu receipt, liên kết và diff tài liệu. [Chính sách evidence](../../verification/evidence-policy.md)
