# Staging đích — Bước 4: Restore, cutover và rollback

**LOCAL_VERIFIED trên laptop ngày 2026-12-06 (Asia/Bangkok). Staging đích còn BLOCKED. Production NO-GO.** Candidate Release publish từ `main` `d1aa515febafc9a4300cada2a215b28616a37282` sau PR #21. Đã so SHA-256 140/140 tệp publish với manifest. Host managed và proof mode tắt, qua HTTPS loopback. SQL Server Developer 2017 `14.0.2150.2` trên Windows `10.0.26300`, .NET SDK `10.0.404`, Node.js `26.13.1`, Chrome `158.0.8127.108`. Chưa mở traffic production. [Kế hoạch bước 4](../../superpowers/plans/2026-12-06-target-staging-verification.md#4-restore-và-cutover-bằng-dữ-liệu-đại-diện)

## Dữ liệu và ranh giới diễn tập

Dùng một Control Plane và hai catalog SQL Server A/B riêng cho mỗi lượt. Fixture Warehouse có 750 dòng, lệch 600/150 giữa A/B, gồm dữ liệu cũ và mới, active/inactive, trường nullable, người tạo và lịch sử cập nhật. Lượt restore có ID và Code của dòng kiểm tra trùng giữa A/B với marker khác nhau. Lượt cutover có một catalog legacy riêng, chia hai nhóm Code theo ánh xạ đã biết, đối soát owner bằng tài khoản tổng hợp có cùng User ID. Bản chạy legacy mode là package từ `0f5c38d1406c3571dee89c620272b41a21c6c04d`, package rollback tenant từ `29667a74322c1a568d89c64ac1321acf2029a20b`. Chênh lệch nguồn từ hai bản này đến candidate chỉ gồm tài liệu.

## Restore offline Control Plane và catalog A

- **Control Plane.** Dùng backup `COPY_ONLY, CHECKSUM`, `RESTORE VERIFYONLY`, restore vào catalog mới và chạy `DBCC CHECKDB`. Dừng host trước restore, giữ bản phục hồi ở `RESTRICTED_USER`. Lượt đầu replay khi snapshot còn hàng rào pending bị SQL từ chối với 51068. Lượt sau chạy gate trước và vẫn nhận 51068, rồi đối soát đúng Fence ID/tenant/actor/client/correlation với catalog A. Có 0 audit khớp, 0 transaction ghi tại bốn catalog liên quan, xóa đúng 1 fence và còn 0 pending. Sau đó replay 5 sự kiện từ ledger ngoài SQL và vô hiệu hóa phiên offline. Đối soát account, membership, mapping, ACL, client, tombstone và số revision/phiên bị đổi.
- **Phiên qua Control Plane phục hồi.** Readiness 200. Access cũ A/B trả 401, refresh và authorization code cũ trả `invalid_grant`, cookie cũ trả 403. Phiên mới đọc đúng A/B, quyền Create bị thu hồi trả 403, native client bị tắt cho A nhận `access_denied`. Family cleanup về 0 sau 34,008 giây từ lúc mô phỏng sự cố.
- **Catalog A.** Suspend A, giữ Control Plane hoạt động và thu hồi quyền đọc riêng cho A. Restore vật lý catalog A, chạy `DBCC CHECKDB`, `inspect` xác nhận schema `20261206220000` và `restore` ghi đúng một audit theo Operation ID/Change ID. A về đúng 600 dòng và digest trước backup, B giữ 150 dòng và digest. A cũ trả 401/`invalid_grant`, A mới trả 403, B trả 200 trong và sau diễn tập.

| Lượt | Backup last LSN | Sự cố mô phỏng (UTC) | RPO quan sát | RTO đến đối soát và smoke |
| --- | --- | --- | ---: | ---: |
| Control Plane | `97000000232700001` | 16:52:27.883 | 654 ms | 6,920 s |
| Catalog A | `97000000119600001` | 16:53:25.044 | 513 ms | 7,454 s |

RPO đo từ marker SQL có trong backup đến sự cố mô phỏng. Thay đổi quyền sau watermark được áp lại từ ledger riêng. RTO đo theo đồng hồ đơn điệu đến khi đối soát SQL, HTTP và quyền hoàn tất. Các lượt có tải đồng thời trên laptop trong những cửa sổ khác nhau. Số đo chỉ áp dụng cho fixture và hạ tầng này. [Runbook hàng rào](../../multitenancy/warehouse-write-fence.md) · [Chính sách recovery](../../operations/sapi-04a-recovery.md)

## Cutover và rollback

- **Cutover.** Dừng host legacy và đặt catalog legacy `READ_ONLY`, kiểm 0 transaction ghi và tạo backup checksum. Copy theo ánh xạ A/B. Số dòng và SHA-256 của projection có thứ tự gồm ID, Code, version, owner và trường thời gian khớp hai phía. Có 0 owner ngoài mapping, audit A/B 0/0, một account active với hai membership và hai quyền Read, 0 fence pending. Web và native A/B đọc 200, web đọc chéo trả 404 cả hai chiều.
- **Trước lần ghi đầu tiên.** Sau điểm dừng, tắt candidate, khóa ghi Control Plane và A/B, xác nhận digest legacy vẫn khớp. Khôi phục package legacy và chạy smoke trên loopback trước khi gửi ghi thử. HTTP legacy 200, bearer tenant cũ trả 401 và ghi thử 200, SQL thấy đúng dòng thay đổi. A/B vẫn khóa ghi, audit 0/0. Từ khóa nguồn đến smoke candidate **21,237 giây**, từ điểm dừng đến ghi thử legacy xác nhận **5,913 giây**.
- **Sau lần ghi đầu tiên.** Create A trả 200, SQL audit A/B 1/0. Audit ghi commit lúc 16:53:41.779 UTC cho Warehouse `f5ff9bea-7b51-4d81-9867-fea87c99f6ff`. Thu hồi quyền Read và family A, quan sát A cũ 401, A mới 403, B 200. Dừng host và khóa ghi hai phía. Legacy có 750 dòng và quyền Read toàn cục, candidate có 751 dòng và A deny/B allow. Ra quyết định **STOP** chuyển ngược về legacy. Khởi động package tenant tương thích trên các catalog hiện tại, giữ legacy khóa ghi. Warehouse ID/version, audit 1/0, digest A/B và kết quả HTTP 401/403/200 khớp. Từ khóa nguồn đến smoke candidate **21,047 giây**, từ STOP đến xác nhận rollback package **5,160 giây**.

| Backup checksum đã xác minh | Last LSN |
| --- | --- |
| Legacy trước chuyển, lượt trước ghi | `97000000325000001` |
| Legacy trước chuyển, lượt sau ghi | `97000000325700001` |
| Catalog A sau Create | `97000000128600001` |
| Control Plane sau thu hồi | `97000000243500001` |

## BLOCKED trên staging đích

- Thiếu endpoint ingress/SQL, danh tính vận hành, quyền kho backup và key ring, retention, chuỗi backup và RPO/RTO đã duyệt. Chưa đo RPO/RTO hoặc diễn tập restore trên hạ tầng đích.
- Thiếu inventory legacy đã khử định danh hoặc profile dữ liệu đã duyệt, ánh xạ nhiều owner/account, phiên bản legacy thực tế, cửa sổ cutover và mốc dừng đã chốt. Fixture chỉ bao phủ Warehouse cùng các trạng thái authority được tạo cho ca thử, ledger không bao phủ lịch sử đầy đủ. Chưa kiểm đường chuyển ngược có thể giữ delta dữ liệu và quyền sau lần ghi đầu tiên.
- Bước 3 trên staging đích cũng còn **BLOCKED**. [Biên bản bước 3](../target-staging-step03/closeout.md)

## Tái lập và receipt

Bản [receipt JSON đã lọc](rehearsal.json) ghi số đo restore và kết quả HTTP/SQL của hai nhánh cutover/rollback. SHA-256 `5F16BF2C8723F302070AB693432ACA5F2C2464AE505B4793FA7947D063A6ABC2`.

Harness, log HTTP/SQL đã lọc và ledger nằm dưới `artifacts/production-readiness/target-staging-step04-d1aa515/`. Hai lượt restore cuối và hai lượt cutover trả exit code 0. Lượt Control Plane đầu trả 1 do thứ tự replay đã nêu. Catalog và backup synthetic của các lượt được dọn sau khi kết thúc. [Chính sách evidence](../../verification/evidence-policy.md)

```powershell
$base = 'artifacts/production-readiness'
$step = Join-Path $base 'target-staging-step04-d1aa515'
pwsh -NoProfile -File scripts/Publish-SapiHost.ps1 -OutputDirectory "$step/host"
$env:SAPI_PROOF_SQL_SERVER = 'localhost'
$env:SAPI_PROOF_HOST_DLL = (Resolve-Path "$step/host/publish/SerenityApi.Web.dll").Path
$env:NODE_EXTRA_CA_CERTS = (Resolve-Path "$base/stage2-d770c74/localhost-public.pem").Path
$env:SAPI_PROOF_NATIVE_DLL = (Resolve-Path "$base/stage1-d770c74/build/bin/SerenityApi.DotnetProbe/debug/SerenityApi.DotnetProbe.dll").Path
$env:SAPI_CUTOVER_LEGACY_DLL = (Resolve-Path "$base/stage4-0f5c38d/host/publish/SerenityApi.Web.dll").Path
$env:SAPI_CUTOVER_ROLLBACK_DLL = (Resolve-Path "$base/mt-data-03-fix/candidate-host/SerenityApi.Web.dll").Path
node "$step/managed-stage2.mjs" control
node "$step/managed-stage2.mjs" tenant-a
node "$step/cutover-stage4.mjs" before
node "$step/cutover-stage4.mjs" after
```

| Receipt | SHA-256 |
| --- | --- |
| `host/package-manifest.json` | `AC71C26AD1533EE01552930CE0DBBEDBEB6B688E55232E98D1BBC92FD4DE5228` |
| `host/publish/SerenityApi.Web.dll` | `56736D7400BB8569117C8431424F3417AB6523D63FAADF263C03A267DD59E59E` |
| `control-attempt1.txt` | `1696FD1D9AF8C88E5DAD470A885288821D6EC0720F623F6ADD03B6E38CA897F8` |
| `control-attempt2.txt` | `1928E7A3A1FEBC3CCE643AF38700F16C1CE68628BF1285CD6E8F77D72B68427A` |
| `tenant-a-attempt2.txt` | `8FD1A0B9D4A491CD575F8EF3F2D19E8FB219D5C83E2AC87B0354FB2D3919B2A6` |
| `before-attempt1.txt` | `F7BFD75C94E64BC9A3AA42F295FEAF2BFA80DF777B129DF3D847F81DA114E9CF` |
| `after-attempt1.txt` | `F67910E02AB8DC35BB00B2CE0CACBCD8AF9A186687B929EA6BEF5DBDE3764769` |
| `post-watermark-ledger.json` | `546832422830E8D604DC98E66F47859B47E139019A98B51BD751FA543B17DF45` |
| `managed-stage2-initial.mjs` | `19E106598AE2B244DC2658BF585A70A1A11C8D89E80C32AE551FFBF418494902` |
| `managed-stage2.mjs` | `A5ACC7F16C17375B6B8E88189A9CAAADB72FFB8AEDBE7CDCFAA84C4B7991B88F` |
| `cutover-stage4.mjs` | `15E6F390AAB73F0AD6EBD15EC75A15E1FDC091B0026207D0754BDF387881880F` |
