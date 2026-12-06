# Kế hoạch đóng điều kiện mở production cho solo dev

**Điểm xuất phát** · `main` tại `d770c744df6a180e9fa3442a02c6f71deabe4a0a` (merge PR #16). **Trạng thái hiện tại: NO-GO, production ingress đóng.** Kế hoạch lập ngày 2026-12-06 theo giờ Asia/Bangkok. Các checkbox là công việc dự kiến.

**Mục tiêu** · Tạo đủ bằng chứng về bản phát hành trên staging, khôi phục Control Plane và catalog tenant, cutover/rollback, cùng hồ sơ để chủ dự án ra quyết định riêng về việc mở production. Phạm vi giả định cho đợt đầu là auth, web/native và Warehouse trên một host, một Control Plane SQL Server và hai catalog tenant A/B trên staging. Chủ dự án chọn tenant và chức năng sẽ mở trong hồ sơ cuối. [Điều kiện mở production](../../multitenancy/production-readiness.md) · [ADR-007](../../decisions/ADR-007-tenant-per-database.md)

**Cách thực hiện** · Một người chạy từng chặng trong checkout hiện tại. Dùng dữ liệu synthetic đại diện cho schema, volume và quan hệ legacy. Dùng danh tính SQL riêng theo chức năng dù cùng một người vận hành. Kế hoạch kết thúc ở hồ sơ quyết định, với production ingress vẫn đóng.

## Thứ tự và điểm bàn giao

| Chặng | Điều kiện bắt đầu | Đầu ra cần có để tiếp tục |
| --- | --- | --- |
| 1. Chốt candidate và dựng staging | Có nguồn `main` và quyền dựng staging | Artifact, topology, quyền SQL và smoke A/B trên đúng artifact |
| 2. Diễn tập restore Control Plane và một catalog tenant | Chặng 1 qua smoke, có kho backup và hồ sơ sự kiện độc lập | Đối soát authority, phiên cũ bị từ chối, RPO/RTO đo được |
| 3. Đóng các ca còn thiếu trên staging | Có staging đã xác minh và bản khôi phục dùng để reset khi cần | HTTP/SQL receipts cho auth, sự cố SQL và Warehouse |
| 4. Diễn tập cutover và rollback | Restore đã đạt, các ca bắt buộc cho phạm vi phát hành đã đạt | Timeline thao tác, kết quả chuyển đổi và quay lui, mốc khóa ghi |
| 5. Đóng hồ sơ phát hành | Có bằng chứng 1–4 | Hồ sơ vận hành, CI theo SHA và quyết định của chủ dự án |

Dừng mỗi chặng khi có kết quả sai hoặc thiếu khả năng kiểm chứng. Ghi case, expected, observed, blocker và bước tiếp theo. Chạy lại đúng ca sau khi sửa, cùng smoke của luồng bị ảnh hưởng. Chốt xong một chặng trước khi bắt đầu thao tác phá hủy trạng thái staging ở chặng tiếp theo.

## 1. Chốt candidate và dựng staging

- [ ] Ghi full source SHA của candidate, hash manifest và artifact publish Release, phiên bản runtime/SQL Server, phiên bản web/native, cấu hình đã che bí mật và fingerprint khóa công khai. Dùng `d770c74` làm điểm xuất phát, chốt lại SHA nếu có sửa để đóng gate. Tra cứu hai job SQL/Windows và `mt08-gate` ở đúng SHA, lưu kết quả ở chặng 5. [Hướng dẫn MT-08](../../multitenancy/verification-handoff.md)
- [ ] Dựng staging truy cập nội bộ với profile managed và proof mode tắt. Đối chiếu HTTPS/trusted proxies, host allowlist, issuer, redirect, CORS, quota đăng nhập, kho secret và độ bền key ring. Kiểm tra TLS và time sync trước khi thử lỗi phiên.
- [ ] Chuẩn bị một Control Plane và hai catalog A/B. Ghi mapping server-side, schema version, role và quyền hiệu lực của runtime, migration/provisioning, backup/restore và restore verifier. Xác minh principal runtime không thể chạy thao tác vận hành hoặc DDL. Dùng lệnh migration/provisioning theo đúng loại database và lưu receipt từng catalog. [Provisioning MT-03B](../../evidence/MT-03B/closeout.md) · [Upgrade catalog MT-05B](../../evidence/MT-05B/closeout.md) · [Vòng đời tenant](../../multitenancy/tenant-lifecycle.md)
- [ ] Seed A/B cùng Warehouse ID và Code, khác marker. Chạy smoke qua ingress staging thực với đăng ký web/native của staging, gồm PKCE, chọn/chuyển tenant, refresh, CRUD/lookup giới hạn quyền và token A không đọc/ghi B. Đối soát catalog/mapping và audit trong SQL. Dùng runner MT-08 làm hồi quy riêng vì runner tự khởi động host và tạo catalog synthetic. [Acceptance matrix](../../multitenancy/acceptance.md) · [Managed clients](../../operations/managed-clients.md)

**Đạt khi** · Artifact đang chạy khớp hash đã chốt, hai catalog được nhận diện độc lập và ca quyền âm tính qua đúng đường HTTP dự kiến. Gắn fingerprint/cấu hình đã lọc vào receipt.

## 2. Diễn tập restore Control Plane và catalog tenant

- [ ] Trước buổi diễn tập, ghi mục tiêu RPO/RTO và retention do chủ dự án chọn, lịch và chuỗi backup khả dụng, người giữ kho/credential, cùng nơi lưu hồ sơ sự kiện **ngoài** Control Plane. Nếu còn thiếu mục tiêu, vẫn đo thực tế và giữ điều kiện production ở trạng thái chưa đạt.
- [ ] Tạo fixture snapshot cũ có account, membership, ACL, managed client và tenant đang có quyền. Giữ đại diện của access token, refresh token, cookie SSO và authorization code chưa redeem bằng client thử nghiệm. Sau backup, tạo thay đổi đã commit có thể đối soát cho disable/revoke, revision và tenant tombstone. Lưu backup ID, UTC, LSN/watermark và trạng thái mong đợi ngoài database.
- [ ] Mô phỏng mất Control Plane. Ghi thời điểm bắt đầu sự cố, đóng ingress staging, dừng host và mọi worker/writer. Phục hồi bản backup vào database riêng bằng quy trình SQL có checksum và `DBCC CHECKDB`. Đối chiếu SQL identity, schema, mapping và kho khóa trước khi cho kết nối ứng dụng vào bản phục hồi.
- [ ] Dựa trên hồ sơ sau watermark, đối chiếu account/password state, Organizations/Tenants, membership, ACL, managed clients, các revisions, tombstones, audit và mapping. Giữ scope chưa xác minh ở trạng thái đóng. Chạy offline invalidation bằng quy trình phù hợp schema đã xác nhận và lưu số lượng/thời điểm đã commit. [Runbook baseline](../../operations/sapi-04a-recovery.md) · [Script baseline](../../../scripts/Invalidate-RestoredSessions.sql)
- [ ] Đối chiếu phạm vi script baseline. Script tăng account revision, thu hồi browser logins và token families, đồng thời tăng generation của managed clients trong snapshot khi bảng tồn tại. Phần đối soát và phục hồi tenant authority sau watermark cần bước riêng. Nếu thiếu công cụ hoặc không thể chứng minh trạng thái đúng, ghi blocker và chuẩn bị sửa riêng kèm test SQL, rồi diễn tập lại từ snapshot.
- [ ] Khởi động host trên mạng staging cô lập với cùng key ring thử nghiệm. Xác minh cả bốn loại artifact cũ bị từ chối khi còn hạn, và quyền của tenant/membership/client bị thu hồi vẫn bị từ chối khi đăng nhập mới. Phiên hợp lệ mới phải đọc đúng A/B. Đối chiếu revision/tombstone, audit và hàng đợi cleanup với SQL. Ghi receipt cho `MT-OPS-02`.
- [ ] Trong lượt độc lập, suspend A rồi backup/restore catalog A. Dùng `inspect` và `restore` theo runbook, đối chiếu identity, schema, dữ liệu và audit của A. Xác minh quyền hiện tại ở Control Plane và token cũ của A bị từ chối, B vẫn hoạt động. [Quy trình restore tenant](../../multitenancy/tenant-lifecycle.md#phục-hồi-tenant-database)
- [ ] Tính RPO từ mốc sự cố giả lập đến mốc commit gần nhất khôi phục và kiểm chứng được. Ghi riêng mọi thay đổi authority được đối soát sau mốc đó. Tính RTO từ lúc giả lập sự cố đến lúc private smoke và các chốt an toàn đạt. Ghi cả số đo Control Plane và catalog A, cùng retention và khả năng đọc lại backup.

**Đạt khi** · Kiểm tra SQL và HTTP cùng xác nhận quyền cũ không hồi sinh, scope hợp lệ chạy đúng, và các số đo đạt mục tiêu đã chọn. Giữ ingress đóng nếu thiếu security event cần thiết hoặc chưa chứng minh được phiên/quyền cũ bị từ chối.

## 3. Đóng các ca chưa kiểm chứng trên staging

Chạy từng ca độc lập, đưa staging về mốc sạch và kiểm tra health A/B trước ca kế tiếp. Dùng dữ liệu tổng hợp, mã tương quan và đối soát HTTP/SQL. Với ca cần thứ tự sự kiện, dùng test harness có đồng bộ và ghi evidence về thứ tự đã quan sát. [Chính sách evidence](../../verification/evidence-policy.md)

| Case | Việc cần làm và oracle |
| --- | --- |
| MT-AUTH-05 | Sau refresh tenant đã commit, kiểm chứng mất phản hồi, replay và restart host theo hợp đồng client hiện tại. Đối chiếu token family/generation theo tenant, không đổi tenant, không hồi sinh phiên bị revoke. Chạy web/native theo bề mặt phát hành. |
| MT-DB-02/03 | Làm Control Plane unavailable và làm riêng catalog B unavailable ở hai lượt. Request chịu ảnh hưởng phải bị chặn, không fallback hoặc đọc nhầm catalog. A tiếp tục hoạt động khi sự cố chỉ ở B. Đối soát bằng SQL và log đã lọc. |
| MT-DATA-03 | Chốt trước oracle về thời điểm quyền thu hồi có hiệu lực. Kiểm chứng mất phiên Control Plane sát commit Warehouse qua harness có thứ tự quan sát được. Đối soát kết quả HTTP, row/version và audit, kể cả request sau commit thu hồi. Kết quả sai hoặc thứ tự không chứng minh được giữ Warehouse writes ngoài phạm vi mở cho tới khi sửa và chạy lại. [Giới hạn MT-05B](../../evidence/MT-05B/closeout.md) |
| MT-DATA-04 | Ghi rõ bề mặt đợt đầu. Nếu file/upload/export hay business queue được đưa vào phạm vi, chạy ca quyền âm tính, A/B isolation và audit cho từng bề mặt. |

**Đạt khi** · Mỗi ca bắt buộc có kết quả quan sát trên đúng artifact và topology staging. Ca lỗi auth/SQL/transaction cần receipt SQL thật.

## 4. Diễn tập cutover và rollback

- [ ] Lập inventory nguồn legacy và mapping đến tenant. Chốt giới hạn thời gian cutover theo cửa sổ bảo trì. Chốt đối soát theo bảng/tenant gồm số dòng, ID/Code, FK/orphan, owner, phiên bản và audit. Đối chiếu riêng account/ACL ở Control Plane. Ghi binary, hash, SQL schema và cấu hình rollback đã xác minh.
- [ ] Trong staging, giới hạn ingress cho operator chạy probe, khóa mọi nguồn ghi legacy, dừng writer/worker, xác minh không còn transaction ghi. Ghi mốc khóa ghi/LSN và backup. Từ mốc đó chỉ có một bên giữ thẩm quyền ghi; giữ legacy bị khóa trong khi dữ liệu được chuyển.
- [ ] Chạy migration/copy trên bản đại diện từ mốc đã khóa. Đối chiếu SQL, mapping và quyền, rồi chạy private smoke trên web/native. Ghi thời lượng từng bước và thời điểm có thể quay lui hai phía của lần ghi có thẩm quyền đầu tiên.
- [ ] **Lượt A — dừng trước khi hệ mới nhận ghi có thẩm quyền.** Chủ động kích hoạt điều kiện dừng trên staging. Dừng candidate, xác nhận mốc legacy nguyên vẹn, đưa binary/config cũ đã xác minh lên và chỉ bỏ khóa writer legacy sau đối soát/smoke. Giữ chứng cứ cho cả failure và rollback.
- [ ] **Lượt B — dừng sau khi hệ mới đã commit.** Tạo một ghi nghiệp vụ và một thu hồi quyền synthetic sau cutover. Khóa ghi cả hai phía, đối chiếu chênh lệch từ mốc cutover, kiểm tra rollback binary nếu schema/state tương thích. Nếu cần đưa dữ liệu về legacy, chứng minh có thể giữ các commit đã nhận và các thay đổi quyền, đối soát lại rồi áp dụng bước vô hiệu hóa phiên phù hợp. Nếu chưa có đường quay lui bảo toàn dữ liệu và authority, giữ đóng, khôi phục tiến trên hệ mới và ghi điều kiện dừng rõ trong runbook.
- [ ] Tổng hợp timeline, checkpoint, mốc ghi có thẩm quyền đầu tiên, số đếm/đối soát và thời gian phục hồi. Dừng cutover nếu lệch mapping/checksum/kiểm đếm, quyền hoặc phiên cũ hồi sinh, chậm hơn cửa sổ đã chọn, hay bước rollback thiếu bằng chứng. Giữ backup nguồn và receipt rollback để tái lập. [Runbook triển khai](../../operations/deployment-and-upgrades.md) · [Diễn tập nâng cấp/rollback baseline](../../operations/sapi-04b-handoff.md)

**Đạt khi** · Cutover staging chạy được với một bên có thẩm quyền ghi tại một thời điểm, rollback trước lần ghi đầu tiên đã được chứng minh và nhánh sau lần ghi đầu tiên có kết quả diễn tập cùng giới hạn rõ ràng.

## 5. Đóng hồ sơ phát hành

- [ ] Kiểm thử tải theo volume và latency budget đã chọn. Kích hoạt thử cảnh báo routing/SQL, auth/revocation, provisioning, backup và audit. Xác minh người nhận cảnh báo, cách đóng ingress, xử lý lỗi và mở lại staging sau sự cố.
- [ ] Gom receipts theo candidate SHA và hash artifact. Ghi môi trường/SQL edition, command, UTC, expected/observed, log hoặc SQL snapshots đã lọc, SHA-256 và link đến case. Lưu backup, key và secret trong kho hạn chế quyền. Lưu kết quả hai job SQL/Windows và `mt08-gate` đúng SHA. Nếu thiếu kết quả cần thiết, giữ trạng thái chưa kiểm chứng theo policy.
- [ ] Đối chiếu bảy điều kiện trong [production-readiness](../../multitenancy/production-readiness.md) với receipt tương ứng. Chốt tenant, chức năng dự kiến mở, cấu hình, mốc cutover và giới hạn quay lui. Chủ dự án ghi quyết định cùng SHA, hash artifact và hồ sơ. Khâu thực thi mở traffic nằm ngoài kế hoạch này.

Các giá trị cần điền khi bắt đầu thực hiện gồm địa chỉ và quyền staging, topology/edition SQL đích, các client hỗ trợ, inventory legacy, mục tiêu RPO/RTO, retention, tải dự kiến và cửa sổ cutover. Kết quả từng chặng và quyết định NO-GO được lưu trong [hồ sơ phát hành](../../evidence/production-stage5/closeout.md).
