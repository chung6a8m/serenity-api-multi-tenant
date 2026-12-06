# Kế hoạch kiểm chứng staging đích để đóng các mục NO-GO

**Cơ sở** · `main` tại `c8428f91305e27c7699b8bc4d6577867191d5bf7` sau PR #18. Khác biệt so với source laptop `0f5c38d1406c3571dee89c620272b41a21c6c04d` chỉ gồm tài liệu. Chốt lại source SHA và hash bản publish dùng ở staging trước khi chạy. Trạng thái production hiện tại là **NO-GO**. Kế hoạch kết thúc ở hồ sơ để chủ dự án quyết định phát hành. [Hồ sơ chặng 1–5](../../evidence/production-stage5/closeout.md) · [Điều kiện production](../../multitenancy/production-readiness.md)

**Phạm vi dự kiến** · Một managed host, một Control Plane và hai catalog SQL Server A/B theo topology sẽ triển khai. Kiểm chứng auth, web/native và Warehouse. Chỉ bổ sung file/upload/export hoặc business queue khi bề mặt đó thuộc đợt mở, kèm quyền âm tính và cô lập A/B theo MT-DATA-04. Một solo operator thực hiện tuần tự với danh tính kỹ thuật riêng theo vai trò. Production ingress giữ đóng.

## 0. Khóa đầu vào cho đợt kiểm chứng

- [ ] Ghi source SHA, hash package/manifest, bản publish rollback, SQL Server phiên bản/edition và topology, host/OS, hostname staging, ingress upstream, version client và ID đăng ký. Ghi fingerprint TLS/signing/encryption/DP wrapping và nơi lưu key ring theo metadata đã lọc. Lưu cấu hình staging đã che bí mật.
- [ ] Chốt inventory legacy, quy tắc map Organization/Tenant, danh mục bảng và quan hệ sẽ chuyển, cách ánh xạ account/owner ổn định, cùng phạm vi đọc/ghi được đưa vào đợt đầu. Dùng bản đại diện đã khử định danh theo phạm vi được duyệt, hoặc dữ liệu synthetic thể hiện được volume, lệch tải, lịch sử schema, permission và mật độ bản ghi. Dùng A/B có Warehouse ID/Code trùng và marker khác. Giữ dữ liệu thử, tài khoản, đăng ký client và khóa riêng của staging.
- [ ] Đặt trước ngân sách p95/p99, tỷ lệ lỗi, throughput, tỷ lệ đọc/ghi, peak và thời lượng soak. Chốt RPO/RTO cho Control Plane và catalog tenant, retention/khả năng đọc chuỗi backup, cửa sổ cutover và mốc buộc dừng. Hồ sơ laptop chỉ cung cấp số tham chiếu. Ghi rõ input nào chưa có chủ sở hữu hoặc chưa được chọn.
- [ ] Chọn người nhận và kênh thật dùng cho vận hành. Dành route thử nghiệm có nhãn staging, ghi nơi lưu ACK và thời hạn nhận/xác nhận theo mục tiêu đã chọn.
- [ ] Lưu trạng thái job SQL, Windows clients và `mt08-gate` đúng SHA phát hành. Lúc lập kế hoạch run của `c8428f9` đang chạy. Kết quả hosted là receipt độc lập với staging. [Run trên main](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47664986010) · [Hướng dẫn CI MT-08](../../multitenancy/verification-handoff.md#gate-ci)

**Điểm dừng** · Thiếu topology, quyền staging hoặc artifact thì ghi BLOCKED cho bước phụ thuộc. Có thể chuẩn bị runbook, inventory và hồ sơ cấu hình trong lúc chờ. Chỉ ghi đạt các mục có receipt thật.

## 1. Kiểm quyền SQL và định tuyến trước khi thử lỗi

Dùng đúng credential dự kiến với từng vai trò. Ghi danh tính hiệu lực, catalog, role/grants và kết quả từ chính kết nối được thử. Dùng SQL read-only để quan sát metadata hoặc thao tác âm tính trên fixture tách biệt. [Quy trình tenant](../../multitenancy/tenant-lifecycle.md) · [Hàng rào Warehouse](../../multitenancy/warehouse-write-fence.md)

| Danh tính | Ca hợp lệ | Ca phải bị chặn |
| --- | --- | --- |
| Runtime Control Plane | Readiness, tenant membership/client, DML auth và hàng rào Warehouse; tạo và giải phóng fence khi ghi thành công. | DDL, backup/restore, đổi quyền SQL, lệnh operator và finalize restore. |
| Runtime tenant A/B | Đọc/ghi Warehouse và audit trên catalog được cấp. Đối soát catalog, tenant identity, phiên bản schema và SQL audit. | Quyền trực tiếp tới catalog của tenant còn lại bằng credential chỉ dành cho một catalog. Kiểm thêm API với token A và ID chỉ có ở B. |
| Migration/provisioning | Dùng danh tính migration chạy đúng stream Control Plane/tenant. Kiểm replay Operation ID, mapping và schema; cả hai catalog độc lập. | Catalog sai identity hoặc cấu hình thiếu bị từ chối. Provisioning lỗi giữ tenant ngoài Active và không đổi A/B còn lại. |
| Backup/restore | Đọc/lưu backup vào đúng kho, verify checksum, restore bản riêng lúc diễn tập và ghi danh tính vận hành. | Credential runtime không có các quyền này. Thử quyền kho backup theo đúng vai trò, gồm ca bị từ chối đọc ở danh tính không được cấp. |
| Restore operator và verifier | Operator lập kế hoạch/inspect. Verifier finalize sau khi đúng identity, schema, rowversion và change ID. | Operator thường finalize trực tiếp bị từ chối. Verifier không mở catalog khi mapping hoặc kiểm tra schema chưa đạt. |

- [ ] Xác minh cả hai migration hàng rào Warehouse và trigger bảo vệ còn bật. Đối chiếu schema, grants, ACL và fence/audit từ bản publish chạy thật. [Bằng chứng MT-DATA-03 trên laptop](../../evidence/production-stage3-warehouse-fence/closeout.md)
- [ ] Trên A/B tạm, chạy MT-DB-02/03 riêng. Làm Control Plane unavailable và làm riêng B unavailable. HTTP chịu ảnh hưởng phải không trả payload nghiệp vụ, không fallback. A tiếp tục đúng catalog nếu chỉ B lỗi. Ghi cả trạng thái sau khi kết nối quay lại, thời điểm phục hồi pool và restart nếu cần.
- [ ] Chạy lại MT-DATA-03 bằng điểm chèn lỗi có kiểm soát trên artifact chẩn đoán được quản lý riêng. Ghi thời điểm mất phiên authority, kết quả thu hồi xung đột, kết quả HTTP, thay đổi Warehouse/audit và tình trạng hàng rào. Đối chiếu với kiểm chứng ghi/revoke bình thường trên bản Release. Yêu cầu không có commit stale sau khi thu hồi đã commit. Thực hiện ca cần đối soát hàng rào pending theo runbook offline.

**Đạt khi** · Mỗi vai trò có chứng cứ quyền dương và âm. Lỗi SQL chịu ảnh hưởng đúng phạm vi, đối soát thấy không có rò dữ liệu hoặc ghi sau thu hồi.

## 2. Ingress và client qua đường triển khai thật

- [ ] Đưa artifact lên staging qua ingress đã chọn. Xác nhận managed profile và proof mode tắt, TLS chain/SAN và time sync, issuer/authority, host allowlist, proxy peer/hop tin cậy, allowlist CORS và callback web/native. Kiểm đường backend không phục vụ khi gọi trực tiếp ngoài đường ủy quyền. Thử host, origin, callback hoặc metadata proxy ngoài cấu hình trong staging bằng client tổng hợp và ghi kết quả từ chối. [Cấu hình ingress](../../operations/deployment-and-upgrades.md) · [Managed clients](../../operations/managed-clients.md)
- [ ] Dùng đăng ký staging và client build dự kiến để chạy PKCE, đổi tenant, refresh, revoke, lookup và CRUD. Thử token sai tenant/client, callback không hợp lệ và thao tác vượt quyền. Đối soát catalog từ HTTP với SQL audit. Kiểm quota đăng nhập qua đúng proxy và khôi phục sau khi hết điều kiện giới hạn.
- [ ] Chạy MT-AUTH-05 qua ingress đích với phản hồi refresh bị gián đoạn sau commit, replay và restart. Giữ tenant binding, kiểm phiên bị thu hồi không hồi sinh và DP ring giữ hành vi resume mong đợi. Đối chiếu generation/family trong SQL, kết quả web/native và trạng thái trước/sau restart. [Receipt MT-AUTH-05](../../evidence/production-stage3/closeout.md)

**Đạt khi** · Request hợp lệ đi đúng HTTPS, issuer và catalog trên đường thật. Các ca sai trust, sai client/tenant và quyền âm tính có status và đối soát tương ứng.

## 3. Cảnh báo thật và tải đại diện

- [ ] Kích hoạt từng cảnh báo trên staging qua collector, rule, router và kênh người nhận đã chọn. Kiểm chứng routing/SQL, auth/revocation backlog, provisioning, backup, audit và thêm hàng rào Warehouse pending. Với mỗi rule lưu event ID, thời điểm phát sinh, delivery ID, ACK của operator, kiểm tra phục hồi và thời điểm resolved. So thời gian phát hiện/ACK với mục tiêu đã chọn.
- [ ] Diễn tập đóng ingress staging, đo số request còn forward và kiểm tra từ điểm probe riêng. Xử lý từng lỗi, xác nhận readiness cùng trạng thái dữ liệu/quyền rồi mở lại staging. Dùng log và receipt đã lọc, cùng checklist người nhận biết cách xử lý và escalation. Bộ nhận file local ở chặng 5 chỉ xác nhận pipeline thử nghiệm. [Runbook vận hành](../../operations/deployment-and-upgrades.md) · [Kết quả laptop](../../evidence/production-stage5/closeout.md#cảnh-báo-và-thao-tác-vận-hành)
- [ ] Chạy tải tăng dần, mức peak và soak theo ngân sách ở bước 0 trên dữ liệu đại diện. Đo p50/p95/p99, throughput thực, tỷ lệ lỗi và timeout, pool, deadlock, hàng đợi revoke/fence và tài nguyên SQL/host. Tách pha tải sạch khỏi pha chèn sự cố. Đối soát số ghi thành công với audit từng tenant và kiểm tra marker A/B dưới tải.

**Đạt khi** · Alert đến đúng người qua kênh đã chọn và có ACK/resolved trong mục tiêu. Tải đạt ngân sách và SQL không có sai lệch nghiệp vụ hoặc quyền. Dữ liệu bất thường làm dừng ca và giữ ingress staging ở trạng thái an toàn.

## 4. Restore và cutover bằng dữ liệu đại diện

- [ ] Chốt mốc backup/LSN, ghi ledger thay đổi bảo mật độc lập với Control Plane, xác minh retention, checksum và quyền kho. Restore Control Plane offline vào bản riêng, giữ host/worker/writer dừng, đối soát mapping, account/membership/ACL, managed client, revision, audit, tombstone và fence sau watermark. Xử lý từng fence pending theo runbook trước offline invalidation. Trong mạng staging cô lập và với keys dự kiến khôi phục, thử access/refresh, cookie và code cũ đều bị từ chối. Phiên mới dùng đúng quyền còn hiệu lực. [Receipt restore](../../evidence/production-stage2/closeout.md) · [Runbook recovery](../../operations/sapi-04a-recovery.md)
- [ ] Lặp restore riêng catalog A, kiểm SQL identity/constraint/audit, `inspect` và `restore`. Quyền hiện hành vẫn do Control Plane cấp và B tiếp tục phục vụ. Đo cả hai lượt RPO từ sự cố mô phỏng đến marker commit gần nhất phục hồi được, RTO từ sự cố đến SQL/HTTP/authority smoke đạt. Ghi cleanup backlog và đối chiếu với mục tiêu/retention đã chốt.
- [ ] Diễn tập chuyển legacy với inventory đại diện. Khóa các writer ở một mốc đã ghi, ghi LSN và xác nhận một nguồn có thẩm quyền ghi ở mỗi thời điểm. Copy/migrate rồi đối chiếu số dòng, checksum, ID/Code, versions, owner, FK/orphans và audit theo từng tenant. Đối chiếu membership/ACL riêng. Ghi elapsed và chạy web/native private smoke trước khi nhận lần ghi nghiệp vụ đầu tiên.
- [ ] **Trước lần ghi đầu tiên.** Mô phỏng điểm dừng. Dừng candidate, giữ A/B khóa ghi, kiểm tra mốc legacy và đưa artifact/config cũ lên. Chỉ bật writer legacy sau khi đối soát và smoke đạt. Ghi thời gian quay lui cùng SQL/HTTP receipts.
- [ ] **Sau lần ghi đầu tiên.** Tạo một commit nghiệp vụ và một lần thu hồi quyền, khóa ghi hai phía, đối chiếu delta. Kiểm thử package rollback có schema/state tương thích, giữ commit và thu hồi. Nếu nhánh chuyển dữ liệu ngược không giữ được delta hoặc A deny/B allow thì dừng chuyển về legacy và diễn tập phục hồi trên các catalog hiện tại. Chốt rõ mốc có thể quay lui và điểm phải dừng theo cửa sổ bảo trì. [Diễn tập laptop](../../evidence/production-stage4/closeout.md) · [Runbook nâng cấp](../../operations/sapi-04b-handoff.md)

**Đạt khi** · Có số liệu RPO/RTO trong mục tiêu, không hồi sinh phiên/quyền, dữ liệu và audit đối soát đủ trước/sau. Mỗi nhánh rollback có kết quả thực nghiệm và giới hạn được ghi lại.

## 5. Gói evidence và chốt hồ sơ

Mỗi dòng receipt ghi case/gate, UTC và timezone, SHA, hash artifact/config, topology/identity, lệnh, điều kiện thử, expected, observed, kết quả, mã tương quan và link/hash biểu mẫu HTTP/SQL/alert. Lưu thông tin môi trường đã lọc và retention của artifact. Dùng provenance theo chính sách repo. [Chính sách evidence](../../verification/evidence-policy.md)

| Điều kiện production | Receipt để đóng |
| --- | --- |
| Bản phát hành | Artifact/config/phiên bản client đã chốt tại bước 0, kết quả hosted SQL, Windows và `mt08-gate` đúng SHA. |
| Topology và quyền SQL | Ma trận danh tính, ca lỗi MT-DB-02/03, MT-DATA-03 và đối soát HTTP/SQL ở bước 1. |
| Ingress và client | Trust/TLS/PKCE/quota/kho khóa và MT-AUTH-05 ở bước 2. |
| Vận hành | Alert receipt từ kênh thật, đóng/mở ingress staging và báo cáo tải ở bước 3. |
| Khôi phục và thu hồi phiên | LSN, ledger, RPO/RTO, test phiên/quyền cũ và restore catalog ở bước 4. |
| Dữ liệu và cutover | Inventory, đối soát, checkpoint và bằng chứng cả hai nhánh rollback ở bước 4. |
| Quyết định phát hành | Chủ dự án ký nhận SHA, hash, scope, cửa sổ và rollback boundary sau khi đối chiếu các điều kiện phía trên. |

Mục còn thiếu receipt, vượt ngưỡng, sai catalog hoặc có khả năng hồi sinh quyền giữ quyết định **NO-GO** cho phạm vi liên quan. Hồ sơ ghi điều kiện còn mở, cách tháo gỡ và người chịu trách nhiệm. Việc mở ingress production nằm ngoài đợt staging này.
