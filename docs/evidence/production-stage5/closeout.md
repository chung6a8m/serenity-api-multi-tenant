# Chặng 5 — Vận hành staging và quyết định phát hành

**Quyết định ngày 2026-12-06 (Asia/Bangkok) · NO-GO cho production.** Chốt hồ sơ tại `main` `0f5c38d1406c3571dee89c620272b41a21c6c04d`. Candidate là bản publish Release dùng trong chặng 4. Phạm vi đã diễn tập gồm một managed host, một Control Plane, hai catalog tenant thử nghiệm A/B và bề mặt auth, web/native, Warehouse. Tenant production, thời điểm cutover và quyết định GO của chủ dự án vẫn chưa được chốt.

## Tải trên staging laptop

Chạy qua HTTPS reverse proxy loopback với proof mode tắt trên SQL Server Developer 2017 `14.0.2150.2`, Windows, .NET SDK `10.0.404`, Node.js `26.13.1` và Chrome `158.0.8127.108`. Hai tenant có cùng Warehouse ID và Code đã seed, khác marker. Kịch bản local chọn 80% Retrieve, 10% Lookup, 10% Create, chia đều A/B, giới hạn 12 request đồng thời và p95 đến khi HTTP client trả response trước bước parse JSON tối đa 500 ms. Đây là ngân sách thử nghiệm trên laptop.

| Pha | Tải đặt và thời lượng | Hoàn tất | Lỗi hoặc bỏ lượt | p50 / p95 / p99 |
| --- | --- | ---: | ---: | --- |
| Ổn định | 16 request/giây trong 25 giây | 400 | 0 | 20 / 112 / 195 ms |
| Tăng tải ngắn | 32 request/giây trong 10 giây | 320 | 0 | 16 / 87 / 201 ms |

HTTP kiểm marker và kết quả theo tenant. SQL đối soát mỗi catalog có một Warehouse seed, 36 Create và đúng 36 audit. Có 0 audit sai tenant/actor và 0 hàng rào ghi còn treo. Hai pha tải tổng hợp ngắn là bằng chứng chức năng và số đo tham chiếu local. Cần profile dữ liệu, thời lượng soak, throughput và latency budget của hệ đích.

## Cảnh báo và thao tác vận hành

Bộ nhận thử là process độc lập `laptop-operator-sink`. Process ghi tập tin và trả ACK cho từng chuyển trạng thái. Chủ dự án kiêm operator cho đợt diễn tập. Cảnh báo được kích hoạt thử bằng trạng thái quan sát qua HTTP/SQL trên fixture. Kênh nhận, phân quyền, lịch trực và quy tắc cảnh báo production cần được xác minh trên staging đích.

| Cảnh báo | Tín hiệu đã kích hoạt | Phục hồi đã quan sát |
| --- | --- | --- |
| Routing/SQL | B `OFFLINE`, HTTP B 502 và A 200. Đóng ingress trả 503 và bộ đếm upstream tăng 0. | Đưa B online, restart host, mở lại proxy loopback và xác minh private readiness. A/B đều trả 200. |
| Auth/revocation | Một family đã revoke còn pending 90 giây theo đồng hồ SQL, phiên A cũ trả 401 và B trả 200. | Worker đưa số pending về 0, phiên cũ vẫn trả 401. |
| Provisioning | Fixture thiếu mapping, CLI thoát 1 và tenant lỗi vẫn chưa có mapping hoặc trạng thái ACTIVE. | Replay provisioning hợp lệ trả COMPLETED. Fixture lỗi vẫn được cách ly và được dọn khi kết thúc. |
| Backup | `RESTORE VERIFYONLY` trên đường dẫn backup thử còn thiếu báo lỗi SQL. | Tạo backup A bằng checksum và `RESTORE VERIFYONLY WITH CHECKSUM` thành công. |
| Audit | Cố ý làm audit insert lỗi trong catalog A. HTTP trả 503, thay đổi hàng và audit đều bằng 0. | Gỡ lỗi thử và dùng thao tác mới với Code khác. HTTP 200, đúng một Warehouse và một audit, B giữ nguyên. |

Quy trình xử lý khi một điều kiện an toàn sai là đóng ingress và ghi marker sự cố. Đối chiếu SQL, audit và quyền trước khi private smoke được phép chạy. Chỉ mở lại staging sau khi điều kiện phục hồi đạt. Với một mutation mất ACK, đối chiếu outcome trước khi thực hiện thao tác mới. [Vận hành host](../../operations/deployment-and-upgrades.md) · [Phục hồi hàng rào Warehouse](../../multitenancy/warehouse-write-fence.md)

## Đối chiếu bảy điều kiện production

| Điều kiện | Bằng chứng hiện có | Trạng thái và việc còn lại |
| --- | --- | --- |
| Bản phát hành | Candidate `0f5c38d`, package manifest có 140 tệp được đối chiếu SHA-256. Snapshot hosted CI ghi `bootstrap` success, `windows-clients` in_progress. [Cutover và artifact](../production-stage4/closeout.md) · [Hosted CI đúng SHA](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47662889038) | Chốt cấu hình triển khai, SQL Server edition và phiên bản client hỗ trợ trên hệ đích. `mt08-gate` còn NOT_VERIFIED tại mốc chốt. |
| Topology và quyền SQL | Một Control Plane và A/B tách catalog. Hai ca SQL offline có fail-closed, MT-DATA-03 đạt với hàng rào bền vững. [Staging A/B](../production-stage1/closeout.md) · [Thử lỗi SQL A/B](../production-stage3/closeout.md) · [Hàng rào Warehouse](../production-stage3-warehouse-fence/closeout.md) | Cần topology staging đích và kiểm chứng riêng danh tính runtime, migration/provisioning, backup/restore và restore verifier. |
| Ingress và client | Managed host HTTPS loopback, proof mode tắt, web/native A/B và mất ACK/replay/restart đã qua trên laptop. [Receipt MT-AUTH-05](../production-stage3/closeout.md) | Kiểm tra proxy, issuer, redirect, CORS, host allowlist, quota, time sync, client registrations và kho khóa/secret của hệ đích. |
| Dữ liệu và cutover | Đối soát từng dòng theo hash, khóa ghi, backup có LSN. Quay lui trước lần ghi đạt, quay lui package tương thích sau lần ghi giữ nguyên commit và thu hồi. [Chặng 4](../production-stage4/closeout.md) | Chốt inventory/mapping dữ liệu thật và cửa sổ cutover. Chuyển ngược về legacy sau lần ghi vẫn bị chặn nếu không bảo toàn commit và quyền. |
| Khôi phục và thu hồi phiên | Restore offline Control Plane và restore catalog A đạt trên source `d770c74`. Test SQL đích của hàng rào tại `29667a7` kiểm tra restore từ chối khi còn hàng rào pending. [Chặng 2](../production-stage2/closeout.md) · [Guard restore](../production-stage3-warehouse-fence/closeout.md) | Chạy trên staging đích với candidate phát hành, dữ liệu đại diện, mục tiêu RPO/RTO, retention và kiểm quyền kho backup/key. |
| Vận hành | Hai pha tải đạt ngân sách local. Năm cảnh báo vào bộ nhận local, đóng/mở lại ingress staging được đối chiếu HTTP và bộ đếm proxy. | Chốt mức tải, soak, ngưỡng cảnh báo, kênh nhận thật, retention và diễn tập với danh tính vận hành đích. |
| Quyết định phát hành | Hồ sơ này chốt **NO-GO** trên nguồn và artifact đã nêu. | Chủ dự án đối chiếu bằng chứng trong môi trường đích rồi ghi quyết định riêng với tenant, chức năng, mốc cutover và ngưỡng dừng. |

Khác biệt giữa các source được giữ trong hồ sơ từng chặng. Bằng chứng MT-00–MT-08 vẫn theo [biên bản nghiệm thu local](../../multitenancy/production-readiness.md). Chặng 5 dùng staging laptop, không mở traffic production.

## Lệnh và receipt

Cột latency đo tới khi lời gọi Playwright APIRequestContext hoàn thành, trước bước parse JSON dùng để đối soát. Lượt đạt dùng package đã kiểm chứng từ `artifacts/production-readiness/stage4-0f5c38d/host/`. Hàm test, proxy loopback và receiver ở `artifacts/production-readiness/stage5-0f5c38d/`. Logs lưu số liệu thống kê, status và số đếm đã lọc. SQL catalog và backup tạm của phép thử được dọn sau khi kết thúc.

```powershell
$stage5 = Join-Path $PWD 'artifacts/production-readiness/stage5-0f5c38d'
$env:SAPI_PROOF_HOST_DLL = (Resolve-Path 'artifacts/production-readiness/stage4-0f5c38d/host/publish/SerenityApi.Web.dll').Path
$env:NODE_EXTRA_CA_CERTS = (Resolve-Path 'artifacts/production-readiness/stage2-d770c74/localhost-public.pem').Path
$env:STAGE5_ALERT_FILE = Join-Path $stage5 ('receiver-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.jsonl')
node (Join-Path $stage5 'stage5.mjs')
```

| Receipt | SHA-256 |
| --- | --- |
| Package manifest của candidate | `974959FD99B943D8AC91FE839953F805B13547A9ECF288A1883584A6A71965ED` |
| Candidate host DLL | `402567798FC85AE54F6CA3E4568C22FC0FBBBF2B214ADBA0D22E1D495873D77E` |
| `operations-attempt1.txt` | `37C4F61DF2947736A0136134AFB4BEF4D8C328BB08A6D40FD76FE0ED7A1E1CAC` |
| `receiver-attempt1.jsonl` | `7ADF74D3CCB5F45BF6D8E3EFC56255E9D8DE6396767781507F9E70442CFDD10C` |
| `stage5.mjs` | `182CEFE2D1B5D58F3A5AC185C997ED7F86B927CC1C8B74DD76EA94F55299B3BE` |

[Kế hoạch chặng 5](../../superpowers/plans/2026-12-06-production-readiness.md#5-đóng-hồ-sơ-phát-hành) · [Chính sách evidence](../../verification/evidence-policy.md)
