# Bàn giao kiểm chứng MT-08

MT-08 chạy cùng một bộ kiểm chứng từ commit đã xác định. Probe tenant khởi động bản publish Release của host với một Control Plane và hai catalog SQL Server tổng hợp mới. A và B có cùng Warehouse ID và Code. Marker và SQL audit xác định catalog thực của mỗi lượt đọc và ghi.

## Chạy trên laptop

Cần Windows, SDK .NET được pin trong `global.json`, Node.js 26.13.1, Chrome, `sqlcmd` và SQL Server local dùng Windows Authentication. Quyền SQL phải cho phép tạo, backup, restore và dọn database thử nghiệm. Cần chứng chỉ HTTPS Development được Windows và Chrome tin cậy. Runner dùng tên database ngẫu nhiên và các tài khoản tổng hợp.

```powershell
pwsh -NoProfile -File scripts/Test-MultiTenant.ps1
```

Mặc định dùng SQL Server tại `localhost` và sinh thư mục receipt mới dưới `artifacts/mt-08/`. Dùng `-SqlServer 127.0.0.1` hoặc `-SqlServer '(localdb)\<instance>'` nếu môi trường tương ứng đã chạy. Với LocalDB, dùng `-Scope Clients` để kiểm chứng nửa client như job Windows. Dùng `-OutputDirectory` với thư mục mới khi cần đặt tên artifact.

| Nhóm | Bằng chứng |
| --- | --- |
| Host và provenance | Build locked, publish framework-dependent, hash các tệp publish trong `host/package-manifest.json`, hash hai OpenAPI và kiểm tra SDK sinh mã. |
| Tenant web/native | SQL identity/provisioning replay A/B, PKCE, đổi tenant, refresh, cache, bản nháp offline, DPAPI resume/revoke. Browser SDK chạy Create/Update/Delete, version khác tenant trả 409, hai Update chung version cho 200/409, ID chỉ có ở A trả 404 tại B. Native đọc kết quả ghi của A. SQL đối soát tenant, Organization, actor và client, kiểm tra correlation ID khác nhau cho bốn lượt commit. |
| Vòng đời A/B | CLI suspend và xác minh restore A từ bản publish. Access token A cũ trả 401 ở cả hai thời điểm, B vẫn trả 200. Bộ SQL tích hợp kiểm tra riêng backup/restore vật lý, drift, revoke, khóa cạnh tranh, key rotation và phê duyệt decommission. |
| Baseline | Hai process proof đơn tenant chạy lại auth lẫn Warehouse qua Chrome và native, gồm mất ACK, restart và SQL đối soát. Scope mặc định còn chạy toàn bộ SQL integration, unit test SDK và serialization fixture. |

`manifest.json` ghi source SHA, trạng thái source tree, thời điểm chạy, kết quả và SHA-256 của từng log. Kiểm tra `trackedContentMatchesHead`, `hasUntrackedFiles` và `result` trước khi dùng receipt cho nghiệm thu. Manifest publish gốc cũng ghi trạng thái Git do script publish đọc. Clone Windows có thể báo EOL trong `workingTreeClean`; đối chiếu kiểm tra nội dung đã bỏ qua khác biệt EOL của runner.

## Gate CI

`bootstrap` chạy bộ SQL regression trên SQL Server 2022 với image pin. `windows-clients` chạy bản publish với Chrome, native DPAPI và các catalog trên LocalDB, rồi tải lên log, OpenAPI và manifest. `mt08-gate` kiểm tra cả hai job đã thành công. Artifact tải lên có retention 14 ngày. [Cấu hình workflow](../../.github/workflows/bootstrap.yml) · [Phần mềm trên runner Windows 2022](https://github.com/actions/runner-images/blob/main/images/windows/Windows2022-Readme.md).

Gắn trạng thái CI với kết quả của đúng commit. Receipt local ghi phần đã quan sát trên laptop. Việc mở traffic production cần rehearsal backup/restore và cutover theo [quy trình vòng đời](tenant-lifecycle.md) và [chính sách evidence](../verification/evidence-policy.md).
