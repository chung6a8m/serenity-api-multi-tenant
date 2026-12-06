# Nghiệm thu MT-00–MT-08 và điều kiện mở production

## Quyết định ngày 2026-12-06

| Phạm vi | Kết luận |
| --- | --- |
| Tích hợp trên main | **Đã chốt nghiệm thu local** tại `2aa59613280a1e10320e67738549fb632f9b7e59`, commit merge [PR #15](https://github.com/chung6a8m/serenity-api-multi-tenant/pull/15). |
| Phát hành production | **NO-GO** cho đến khi hoàn thành các điều kiện bên dưới và chủ dự án xác nhận cho mở traffic. |
| Bằng chứng hiện tại | Dùng các lượt đã chạy theo [chính sách evidence](../verification/evidence-policy.md). Trạng thái CI lịch sử được giữ theo từng increment. |

Source của lượt MT-08 là `3a0e8ee98e84484377b80a7c9be53fcc264025ef`. Chênh lệch từ source đó đến main được nghiệm thu chỉ gồm closeout MT-08, acceptance và roadmap. Receipt hiện có dùng Windows, bản publish Release, một Control Plane và hai catalog tenant trên SQL Server Developer 2017. Dữ liệu Warehouse có cùng ID và Code ở cả hai catalog. Suite SQL ghi **337 pass, 0 fail, 1 explicit skip**. Cả ba process proof đạt, gồm tenant A/B trên Chrome và native, hồi quy xác thực baseline, và hồi quy Warehouse baseline. OpenAPI legacy và tenant cùng các SDK generated khớp snapshot. Lượt chốt này đối chiếu receipt hiện có, không chạy lại suite. [Closeout MT-08](../evidence/MT-08/closeout.md) · [Lệnh tái lập](verification-handoff.md)

Hồ sơ ngày 2026-12-06 đối chiếu bằng chứng chặng 1–5 trên staging laptop và giữ quyết định **NO-GO**. [Hồ sơ GO/NO-GO](../evidence/production-stage5/closeout.md)

[Kế hoạch staging đích](../superpowers/plans/2026-12-06-target-staging-verification.md) và [biên bản bước 0–1](../evidence/target-staging-step01/closeout.md) ghi kết quả Local Verified trên laptop và các đầu vào còn bị chặn ở staging đích.

[Biên bản bước 4](../evidence/target-staging-step04/closeout.md) ghi kết quả **LOCAL_VERIFIED** trên laptop cho restore Control Plane/catalog A, cutover và rollback trước/sau lần ghi đầu tiên. Staging đích vẫn **BLOCKED** cho đến khi có dữ liệu đại diện đã duyệt, quyền kho backup và mục tiêu RPO/RTO, cùng cửa sổ cutover.

[Hồ sơ GO/NO-GO staging đích ngày 2026-12-07](../evidence/target-staging-step05/closeout.md) tổng hợp bằng chứng bước 0–4 và điều kiện còn mở. **Staging đích BLOCKED. Production NO-GO.**

## Kết quả theo increment

| Increment | Bằng chứng | Phạm vi đã chốt |
| --- | --- | --- |
| MT-00 | SOURCE_REVIEWED · [Provenance](baseline-provenance.md) | Import 412 tệp, tree Git `49b9f37384669197bf5bc5b3861ba60f23ef8cb7`. Tenant runtime tại mốc import là NOT_IMPLEMENTED. |
| MT-01A | MAIN_CI_VERIFIED tại mốc lịch sử · [Closeout](../evidence/MT-01A/closeout.md) | Schema Control Plane, migrations, hierarchy, FK và uniqueness. |
| MT-01B | PR_CI_VERIFIED tại mốc lịch sử · [Closeout](../evidence/MT-01B/closeout.md) | Registry, create idempotent, suspend và audit. |
| MT-02A | LOCAL_VERIFIED · [Closeout](../evidence/MT-02A/closeout.md) | Chọn tenant, active membership và principal/context theo tenant. |
| MT-02B | LOCAL_VERIFIED · [Closeout](../evidence/MT-02B/closeout.md) | OIDC/PKCE, token family, refresh/revoke, managed client và `/me`. |
| MT-03A | LOCAL_VERIFIED · [Closeout](../evidence/MT-03A/closeout.md) | SQL routing theo tenant, deny khi context/mapping không hợp lệ và migration tách riêng. |
| MT-03B | LOCAL_VERIFIED · [Closeout](../evidence/MT-03B/closeout.md) | Provisioning A/B, checkpoint, replay và recovery. |
| MT-04A | LOCAL_VERIFIED · [Closeout](../evidence/MT-04A/closeout.md) | Role, user role, permissions và quản trị theo phạm vi tenant. |
| MT-04B | LOCAL_VERIFIED · [Closeout](../evidence/MT-04B/closeout.md) | Permission cache, role lookup/tree, grants, revoke và audit. |
| MT-05A | LOCAL_VERIFIED · [Closeout](../evidence/MT-05A/closeout.md) | Warehouse read/list/lookup A/B với ID trùng. |
| MT-05B | LOCAL_VERIFIED · [Closeout](../evidence/MT-05B/closeout.md) | Warehouse writes A/B, version race, audit cùng transaction và khóa tại hàng rào thu hồi quyền. |
| MT-06 | LOCAL_VERIFIED · [Closeout](../evidence/MT-06/closeout.md) | OpenAPI tenant, TypeScript/.NET SDK, web/native và hồi quy contract legacy. |
| MT-07 | LOCAL_VERIFIED · [Closeout](../evidence/MT-07/closeout.md) | Suspend, retire, restore catalog tenant và decommission, với tenant còn lại tiếp tục phục vụ. |
| MT-08 | LOCAL_VERIFIED · [Closeout](../evidence/MT-08/closeout.md) | E2E A/B và hồi quy baseline trên bản publish. |

## Phạm vi còn NOT_VERIFIED

| Case | Phần cần kiểm chứng trước khi mở phạm vi tương ứng |
| --- | --- |
| MT-AUTH-05 | Mất ACK sau refresh đã commit, replay và restart trên luồng tenant A/B đạt **LOCAL_VERIFIED** trên laptop. Staging đích còn **BLOCKED**. Chạy lại qua ingress và đăng ký client đích, xác minh binding và từ chối phiên đã thu hồi. [Biên bản ingress và MT-AUTH-05](../evidence/target-staging-step02/closeout.md) |
| MT-DB-02, MT-DB-03 | Ngắt kết nối Control Plane và làm catalog B unavailable trên topology đích. Đối soát từ HTTP tới SQL rằng các request chịu ảnh hưởng bị từ chối, không fallback và không đọc nhầm catalog. Xác minh A tiếp tục phục vụ khi sự cố chỉ ở B. |
| MT-DATA-03 | Hàng rào bền vững đã qua ca mất phiên Control Plane trên SQL Server A/B tại laptop. Trước khi mở Warehouse writes, chạy lại trên staging đích và xác minh quyền SQL, cảnh báo hàng rào pending và quy trình đối soát offline. [Bằng chứng HTTP/SQL](../evidence/production-stage3-warehouse-fence/closeout.md) · [Runbook](warehouse-write-fence.md) |
| MT-OPS-02 | Diễn tập restore Control Plane và vô hiệu hóa authority cũ trong chế độ offline. Receipt MT-07 bao phủ restore catalog tenant. Test baseline `RestoredSnapshotRequiresOfflineInvalidationBeforeReopeningTraffic` là explicit skip trong lượt mặc định. |
| MT-DATA-04 | Audit và lookup có receipt. Nếu đợt phát hành mở file/upload/export hoặc business queue, bổ sung ca quyền âm tính và cô lập dữ liệu A/B cho từng bề mặt được mở. |

## Điều kiện mở production

| Điều kiện | Việc cần hoàn tất | Bằng chứng trước khi mở |
| --- | --- | --- |
| Bản phát hành | Chốt source SHA, artifact và hash, cấu hình triển khai, phiên bản/edition SQL Server và các phiên bản client hỗ trợ. Đối chiếu gate release đã định nghĩa trong roadmap và lưu kết quả hosted SQL/Windows của `mt08-gate` theo SHA phát hành. | Hồ sơ cùng SHA, hash artifact đưa lên staging và kết quả gate. |
| Topology và quyền SQL | Dựng staging theo topology đích với một Control Plane và hai catalog tenant. Xác minh mapping và quyền tối thiểu của tài khoản runtime, migration/provisioning, backup/restore và restore verifier. Chạy các ca lỗi SQL và ca Warehouse ở trên. | Receipt từ đúng artifact, môi trường và tài khoản dự kiến dùng. |
| Ingress và client | Xác minh managed host, tắt proof mode, kiểm tra HTTPS, trusted proxy, host allowlist, issuer, redirect, CORS và giới hạn đăng nhập. Chạy web/native với đăng ký client và kho khóa/secret của môi trường đích. | Smoke, ca quyền âm tính và receipt MT-AUTH-05 trên staging. |
| Dữ liệu và cutover | Chốt inventory dữ liệu legacy, mapping tenant và danh mục kiểm đếm. Diễn tập backup, restore, migration, khóa ghi theo mốc dữ liệu, đối soát và rollback. Chốt tiêu chí dừng và thời điểm có thể quay lui. | Runbook có checkpoint, số đếm trước/sau, mốc dữ liệu và kết quả rollback rehearsal. |
| Khôi phục và thu hồi phiên | Diễn tập restore catalog tenant và restore Control Plane. Đối soát tenant, memberships, ACL, managed clients, revision và tombstone sau mốc backup. Vô hiệu hóa phiên và quyền có thể hồi sinh sau restore khi còn offline, rồi thử access/refresh token, cookie và authorization code trước khi mở lại. Chốt retention, đo RPO/RTO và kiểm tra theo mục tiêu đã duyệt. | Receipt restore và đối soát SQL, ca từ chối phiên cũ, RPO/RTO đo được. |
| Vận hành | Bước 3 trên staging đích còn **BLOCKED**. Cần chạy cảnh báo routing/SQL, backlog auth/revocation, provisioning, backup, audit và Warehouse fence pending qua kênh thật. Cần diễn tập đóng/mở ingress và chạy tải đại diện. [Biên bản bước 3](../evidence/target-staging-step03/closeout.md) | Kết quả diễn tập, cảnh báo đã kích hoạt thử và runbook có người chịu trách nhiệm. |
| Quyết định phát hành | Chủ dự án đối chiếu các receipt trên, xác nhận tenant và chức năng được mở cùng mốc cutover. | Quyết định GO ghi cùng source, artifact và hồ sơ cutover. |

[Acceptance matrix](acceptance.md) · [Vòng đời tenant](tenant-lifecycle.md) · [Triển khai và nâng cấp](../operations/deployment-and-upgrades.md) · [Runbook khôi phục baseline](../operations/sapi-04a-recovery.md)
