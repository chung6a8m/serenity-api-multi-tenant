# MT-08 — Nghiệm thu end-to-end A/B và hồi quy baseline

**LOCAL_VERIFIED** ngày 2026-12-06 (Asia/Bangkok) tại source `3a0e8ee98e84484377b80a7c9be53fcc264025ef`. Base `main` là `9f9cef73a30b4dae6b42697f1d18aab7f3b2bee0`. Lượt chính chạy trên Windows với .NET SDK 10.0.404, Node.js 26.13.1, Chrome 158.0.8127.108 và SQL Server Developer 2017 14.0.2150.2. MT-08 bổ sung harness, CI gate và chứng cứ bàn giao. Bản publish được đưa vào chính các process proof.

## Tenant A/B trên SQL Server

- Một Control Plane và hai SQL catalog tổng hợp có cùng Warehouse ID và Code. SQL xác nhận `DB_NAME()` và tenant identity khi seed; provisioning replay giữ Operation ID và Attempts của cả hai.
- Browser SDK nhận 409 khi gửi version của B vào A, 200/409 khi gửi hai Update cùng version A, và 404 khi B đọc ID chỉ có ở A. Hai tenant tạo cùng code độc lập, xóa ở A giữ bản ghi của B. SQL đối soát A ba commit và B một commit theo tenant, Organization, actor, client và correlation ID. Native đọc tên đã commit ở A và marker gốc tại B.
- Suite SQL riêng xác nhận hai writer chồng lấn bằng khóa SQL quan sát được, rollback dữ liệu cùng audit khi lỗi và hàng rào thu hồi quyền. Các ca MT-07 chạy backup/restore vật lý, drift, rollover khóa và decommission trong cùng suite.
- Chrome và native chạy PKCE, profile binding, chuyển tenant, refresh, bản nháp, cache và thu hồi phiên. Native mở lại phiên B từ DPAPI. Trong process proof, CLI suspend và mở lại A sau xác minh catalog; access token A cũ trả 401 trong cả hai trạng thái, B vẫn trả 200.

## Hồi quy baseline

- Process proof xác thực một tenant chạy web và native với tài khoản reader/denied. Xác minh callback sai state, refresh đồng thời, restart Kestrel và mất ACK sau refresh đã commit trên SQL.
- Process proof Warehouse một tenant chạy web/native CRUD, version, scope, DPAPI resume, logout/revoke và mất phản hồi. SQL đối soát mỗi Create không rõ kết quả chỉ commit một lần và các ca draft/denied không ghi dữ liệu.
- OpenAPI legacy và tenant khớp byte với snapshot checked-in. Cả hai SDK generated và serialization fixture khớp nguồn.

## Lệnh và receipt

```powershell
pwsh -NoProfile -File scripts/Test-MultiTenant.ps1 -OutputDirectory artifacts/mt-08/source-3a0e8ee
```

Manifest trong thư mục output ghi thời điểm, source, kết quả, lệnh và SHA-256 của từng log. `host/package-manifest.json` ghi hash từng tệp của bản publish. Dữ liệu tổng hợp và credentials tạo cho từng lần chạy, các receipt chỉ giữ dữ liệu đối soát cần thiết. Xem [hướng dẫn tái lập](../../multitenancy/verification-handoff.md).

| Receipt chính | Kết quả local |
| --- | --- |
| `sql-integration.txt` | **337 pass, 0 fail, 1 explicit skip**. Test explicit của baseline `RestoredSnapshotRequiresOfflineInvalidationBeforeReopeningTraffic` nằm ngoài lượt mặc định. Test restore catalog tenant MT-07 chạy và đạt. |
| `tenant-web-native.txt`, `baseline-auth-web-native.txt`, `baseline-warehouse-web-native.txt` | Cả ba process proof vượt qua với bản publish Release. |
| `generator-unit.txt`, `web-unit.txt`, `typescript-sdk.txt`, `dotnet-sdk-unit.txt` | Lần lượt 7, 4, 32 và 35 test đều đạt. |

Lượt chính chạy từ 20:19:52 đến 20:32:41 theo giờ Asia/Bangkok. Manifest báo nội dung tracked khớp source và đã đối soát SHA-256 của 21 receipt thành công. SHA-256 của `manifest.json` là `7303742629A717899AC5EFD5FB565238686F296E224B3921F17D09F35ADC91E7`. SHA-256 của `sql-integration.txt` là `EB9B0B3CDFF158F18B5428EB3B5667A38EB5BEA8A3B0642647CCA2C7EA6C4F44`.

Lượt diễn tập job Windows dùng `-Scope Clients -SqlServer '(localdb)\SapiMt08CiRehearsal' -OutputDirectory artifacts/mt-08/localdb-rehearsal` trên SQL Server Express LocalDB 2019 15.0.4382.1. Ba process proof đạt. Manifest của lượt này ghi nhận working tree có chỉnh sửa tài liệu acceptance và roadmap. Bản publish `SerenityApi.Web.dll` của hai lượt có cùng SHA-256 `85BD65CD7577387FD85A657C20B2E9EA18D71725F3F41423FE588D75DDA6B2E4`. Đã đối soát hash 140 tệp publish ở mỗi lượt và 15 log của lượt LocalDB. SHA-256 của manifest LocalDB là `0330B03E7B81DE0D87278FBCAC48E4C324D93A17A3E89E2851EB61FA86797C15`. Cú pháp workflow đã qua `actionlint` 1.7.7.

## Ranh giới bàn giao

`MT-OPS-04` có receipt **LOCAL_VERIFIED**. Workflow định nghĩa hai job SQL và Windows clients cùng `mt08-gate`; kết quả hosted CI cần receipt riêng ở đúng SHA. Điều kiện mở traffic production tiếp tục theo [quy trình vận hành](../../multitenancy/tenant-lifecycle.md) và [acceptance](../../multitenancy/acceptance.md).
