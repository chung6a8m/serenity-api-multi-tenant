# Chặng 2 — Diễn tập restore offline trên laptop

**LOCAL_VERIFIED** ngày 2026-12-06 (Asia/Bangkok) trong hai lượt SQL Server độc lập với dữ liệu tổng hợp. Ứng dụng chạy bản Release của `main` tại `d770c744df6a180e9fa3442a02c6f71deabe4a0a`, cùng artifact chặng 1. Host managed, proof mode tắt, proxy HTTPS loopback và hai catalog A/B có cùng Warehouse ID/Code với marker riêng. Môi trường là Windows, SQL Server Developer 2017 `14.0.2150.2`, .NET SDK `10.0.404`, Node.js `26.13.1`, Chrome `158.0.8127.108`. [Artifact chặng 1](../production-stage1/closeout.md)

## Control Plane

- Sao lưu bằng `COPY_ONLY, CHECKSUM`, xác minh `RESTORE VERIFYONLY` và giữ LSN `97000000214200001`. Sau backup, tạo năm thay đổi đã commit trong fixture và lưu ledger ngoài SQL gồm khóa account, thu hồi membership, tắt client native cho A, bỏ quyền tạo Warehouse ở A và tombstone managed client.
- Dừng host nguồn trước khi restore. Restore vào catalog mới bằng `MOVE` và `CHECKSUM`, chạy `DBCC CHECKDB` và đặt `RESTRICTED_USER`. Đối chiếu marker, áp lại năm sự kiện từ ledger trong SQL transaction. Sau đó chạy script invalidation với đúng tên database trước khi khởi động host. SQL báo tăng revision cho 3 account, thu hồi 2 browser login, thu hồi 2 token family và tăng generation cho 3 managed-client entries. Tombstone vẫn disabled, không có application ID và đã tăng generation từ 7 lên 8.
- Khởi động lại bằng cùng issuer, signing/encryption keys và DP ring thử. Access token cũ A/B trả 401. Refresh token cũ và authorization code chưa redeem trả `invalid_grant`. Cookie cũ bị từ chối với 403 ở trang tài khoản. Phiên mới đọc đúng hai catalog, quyền tạo đã thu hồi vẫn trả 403, client native bị tắt trên A nhận `access_denied`. Đối chiếu SQL xác nhận đúng mapping, account/membership đã thu hồi, tombstone và hàng đợi family cleanup về 0. [Script offline](../../../scripts/Invalidate-RestoredSessions.sql)

## Catalog tenant A

- Sao lưu và xác minh backup bằng checksum, LSN `97000000044800001`. Ghi một thay đổi Warehouse sau watermark để kiểm chứng điểm phục hồi.
- Suspend A, giữ Control Plane hiện tại và thu hồi quyền đọc của account thử trên A. Trong lúc đó token cũ A trả 401 và B trả 200. Restore vật lý riêng catalog A của fixture, chạy `DBCC CHECKDB`, rồi thực hiện `inspect` và `restore` bằng CLI. Schema xác nhận `20261206220000`, marker Warehouse về bản backup, audit restore có đúng Operation ID và Change ID.
- Sau restore, access token cũ A trả 401, refresh cũ trả `invalid_grant`, phiên A mới vẫn bị chặn đọc với 403 theo quyền hiện tại ở Control Plane, và B tiếp tục đọc đúng marker. [Runbook vòng đời](../../multitenancy/tenant-lifecycle.md#phục-hồi-tenant-database)

## RPO và RTO đo được

| Lượt | Marker đã xác minh (UTC) | Sự cố giả lập (UTC) | RPO quan sát | RTO đến smoke và kiểm tra quyền |
| --- | --- | --- | --- | --- |
| Control Plane | 14:23:42.835 | 14:23:43.515 | 680 ms | 6.269 s |
| Catalog A | 14:21:58.955 | 14:21:59.396 | 441 ms | 6.537 s |

RPO là khoảng cách từ marker SQL nằm trong backup đến lúc ghi nhận sự cố giả lập. Năm thay đổi authority sau watermark được đối soát và áp lại riêng từ ledger. RTO dùng đồng hồ đơn điệu từ khi bắt đầu sự cố đến khi SQL và private HTTP smoke đạt. Riêng family cleanup của Control Plane về 0 sau **33.454 s** tính từ sự cố. Số đo phản ánh dữ liệu tổng hợp trên laptop. Mục tiêu production và thời hạn lưu backup vẫn chưa được chốt.

## Tái lập và receipt

Thư mục `artifacts/production-readiness/stage2-d770c74/` giữ harness, log và ledger synthetic không chứa token, cookie, password hoặc private key. Bản publish dùng lại từ thư mục chặng 1. Hai test SQL tích hợp chạy riêng với `-explicit on`, gồm `RestoredSnapshotRequiresOfflineInvalidationBeforeReopeningTraffic` và `BackupRestoreRetireAndDecommissionKeepTenantGrantsAndCatalogsIsolated`, kết quả **2 đạt, 0 lỗi, 0 skip**.

```powershell
$base = Join-Path $PWD 'artifacts/production-readiness/stage1-d770c74'
$stage2 = Join-Path $PWD 'artifacts/production-readiness/stage2-d770c74'
$env:SAPI_PROOF_HOST_DLL = Join-Path $base 'host/publish/SerenityApi.Web.dll'
$env:NODE_EXTRA_CA_CERTS = Join-Path $stage2 'localhost-public.pem'
dotnet dev-certs https --export-path $env:NODE_EXTRA_CA_CERTS --format PEM
node (Join-Path $stage2 'managed-stage2.mjs') control
node (Join-Path $stage2 'managed-stage2.mjs') tenant-a

$env:SAPI_SQL_TEST_CONNECTION = 'Server=localhost;Integrated Security=True;Encrypt=True;TrustServerCertificate=True'
$test = Join-Path $base 'build/bin/SerenityApi.IntegrationTests/debug/SerenityApi.IntegrationTests.dll'
dotnet $test -explicit on -method '*RestoredSnapshotRequiresOfflineInvalidationBeforeReopeningTraffic' -method '*BackupRestoreRetireAndDecommissionKeepTenantGrantsAndCatalogsIsolated'
```

| Receipt | SHA-256 |
| --- | --- |
| `control-attempt7.txt` | `3EC878A6982265CD007CE5AAA065A5C5D7443A201CE68F9EDFBE99CFD15B94A4` |
| `tenant-a-attempt4.txt` | `F18C05EC42226349198A25FF36624C694D0903DE81BF2FFA1E8CD994D819B637` |
| `post-watermark-ledger.json` | `8716B192277E9605F59D26204A5519C18710510D4C89497006F0D205368BC42E` |
| `targeted-sql-tests.txt` | `48150C3D13D97D95E7515E0BDB2BAA13F816352938D875D8E285C85A9DED8266` |

Backup synthetic đã được đọc, xác minh và dùng để restore rồi dọn cùng catalog tạm. Quy trình replay ledger bao phủ đúng các sự kiện synthetic đã tạo. Staging đích còn cần kiểm chứng kho backup, retention, danh tính vận hành riêng, khối lượng dữ liệu đại diện và đối soát đầy đủ các sự kiện bảo mật/phát hành sau watermark. **Production vẫn NO-GO.** [Kế hoạch](../../superpowers/plans/2026-12-06-production-readiness.md) · [Điều kiện mở production](../../multitenancy/production-readiness.md)
