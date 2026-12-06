# Chặng 4 — Cutover và rollback trên staging SQL Server A/B

**LOCAL_VERIFIED** ngày 2026-12-06 (Asia/Bangkok). Candidate Release được publish từ `main` tại `0f5c38d1406c3571dee89c620272b41a21c6c04d`. Hai lượt dùng catalog SQL Server Developer 2017 `14.0.2150.2` độc lập trên laptop, managed host với proof mode tắt, proxy HTTPS loopback, Chrome `158.0.8127.108`, .NET SDK `10.0.404` và Node.js `26.13.1`. **Production NO-GO.**

## Đối soát khi chuyển

Mỗi lượt dựng một catalog legacy và một Control Plane với hai catalog A/B. Hai dòng legacy `CUT-A` và `CUT-B` được ánh xạ đến đúng tenant/organization. SQL đối chiếu ID, Code, Version, owner, trường sửa đổi và số dòng bằng SHA-256 của projection có thứ tự. A và B nhận đúng một dòng, digest khớp nguồn và không có owner ngoài mapping. Control Plane có một account thử active, hai membership, hai quyền đọc và không có hàng rào ghi pending.

Dừng process legacy rồi đặt catalog nguồn `READ_ONLY`. SQL ghi nhận **0 transaction ghi** ở mốc khóa. Chạy backup `COPY_ONLY, CHECKSUM` và `RESTORE VERIFYONLY` trước khi chuyển dữ liệu. Web/native đọc đúng catalog qua ingress riêng, web đọc chéo A/B trả 404 cả hai chiều, audit Warehouse A/B vẫn là **0/0**. Lượt A mất 18,800 giây và lượt B mất 19,030 giây từ lúc khóa legacy đến khi private smoke đạt. Các thời lượng chỉ áp dụng cho fixture synthetic.

## Lượt A — Rollback trước lần ghi nghiệp vụ đầu tiên

- Kích hoạt dừng lúc **21:54:40.959**, khi hai catalog mới chưa có Warehouse audit. Dừng candidate, đặt Control Plane và A/B `READ_ONLY`. SQL xác nhận inventory legacy khớp mốc khóa.
- Khởi động lại profile legacy bằng artifact đã dùng lúc bắt đầu. Hai lượt đọc đều trả 200, bearer do tenant mode cấp trả 401 tại legacy. Lần ghi probe trên legacy trả 200, SQL thấy tên mới đúng dòng cũ. Audit mới của A/B vẫn 0/0 và cả hai catalog bị khóa ghi.
- Hoàn tất lúc **21:54:46.361**, sau **5,402 giây** từ điểm dừng. Backup legacy trước chuyển có LSN `97000000209000001`.

## Lượt B — Rollback sau lần ghi nghiệp vụ đầu tiên

- First Create trên tenant A trả 200. SQL ghi một audit Create lúc **21:54:41.435894** cho Warehouse `e36128d6-25ff-43b6-a421-425fae3bf9bb`, version `062daedb-9a57-427f-af7b-56121bb0ae85`. Sau đó commit bỏ quyền đọc và thu hồi family của account A. Request A cũ trả 401, phiên A mới trả 403 và B tiếp tục trả 200.
- Đóng host và khóa ghi cả legacy, Control Plane và A/B. SQL đối chiếu legacy có **2 dòng**, candidate có **3**, audit A/B **1/0**. Quyền đọc toàn cục ở legacy sẽ cho phép cả hai trong khi Control Plane ghi **A deny, B allow**. Điểm quyết định lúc **21:54:44.676** là **STOP** đối với chuyển dữ liệu và quyền quay về legacy.
- Quay về bản publish tenant đã Local Verified từ source `29667a74322c1a568d89c64ac1321acf2029a20b` trên chính các catalog hiện tại. Diff source từ bản đó đến candidate chỉ gồm tài liệu, nên schema và hàng rào MT-DATA-03 cùng phiên bản. Legacy tiếp tục `READ_ONLY`. Đối soát lại đúng Warehouse ID, version, audit và digest sau lần ghi. HTTP vẫn là **A cũ 401, A mới 403, B 200**.
- Hoàn tất rollback package lúc **21:54:49.403**, sau **4,726 giây** từ điểm STOP. LSN của backup legacy là `97000000208900001`, của catalog A sau ghi là `97000000048800001` và Control Plane sau thu hồi là `97000000249200001`.

## Biên bản và tái lập

Raw HTTP/SQL checkpoints và harness ở `artifacts/production-readiness/stage4-0f5c38d/`. Hai lượt thành công trả exit code 0. Đã đối chiếu 140 tệp publish theo package manifest. Manifest báo working tree có tệp Markdown ngoài Git và khác biệt line ending khi checkout. Kiểm tra nội dung tracked bỏ qua CR-at-EOL khớp source.

| Tệp | SHA-256 |
| --- | --- |
| `host/package-manifest.json` | `974959FD99B943D8AC91FE839953F805B13547A9ECF288A1883584A6A71965ED` |
| `host/publish/SerenityApi.Web.dll` | `402567798FC85AE54F6CA3E4568C22FC0FBBBF2B214ADBA0D22E1D495873D77E` |
| DLL dùng rollback package | `8EBC60BC7ECAD58BFC8A668E7FB9F38120130805577D0CD87B010CA23038B2EF` |
| `before-attempt5.txt` | `426420747363E9A3B693F67CDB223079AC8AB2D9C9E9935227A5188465C064A0` |
| `after-attempt5.txt` | `DA784CFED4FF4DB2BD866A3AC6519FFE3BFD45E96D58F6161E1B463C65E8B847` |
| `cutover-stage4.mjs` | `A8F348F6EEAB29A2CF6E6A1CF66108532B1A0351260F9537476F290D0FA8F400` |

```powershell
pwsh -NoProfile -File scripts/Publish-SapiHost.ps1 -OutputDirectory artifacts/production-readiness/stage4-0f5c38d/host
$stage4 = Join-Path $PWD 'artifacts/production-readiness/stage4-0f5c38d'
$env:SAPI_PROOF_HOST_DLL = Join-Path $stage4 'host/publish/SerenityApi.Web.dll'
$env:SAPI_PROOF_NATIVE_DLL = (Resolve-Path 'artifacts/production-readiness/stage1-d770c74/build/bin/SerenityApi.DotnetProbe/debug/SerenityApi.DotnetProbe.dll').Path
$env:NODE_EXTRA_CA_CERTS = (Resolve-Path 'artifacts/production-readiness/stage2-d770c74/localhost-public.pem').Path
$env:SAPI_CUTOVER_ROLLBACK_DLL = (Resolve-Path 'artifacts/production-readiness/mt-data-03-fix/candidate-host/SerenityApi.Web.dll').Path
node (Join-Path $stage4 'cutover-stage4.mjs') before
node (Join-Path $stage4 'cutover-stage4.mjs') after
```

SQL đã dọn các catalog synthetic. Bốn backup thành công được giữ ngoài repo trong thư mục dữ liệu của SQL instance local, có tên và LSN trong raw receipt. Dữ liệu thực, phiên bản legacy production, kho backup đích và cửa sổ bảo trì production cần kiểm chứng riêng. [Kế hoạch chặng 4](../../superpowers/plans/2026-12-06-production-readiness.md#4-diễn-tập-cutover-và-rollback) · [Điều kiện mở production](../../multitenancy/production-readiness.md)
