# Chặng 1 — Artifact và smoke staging A/B

**LOCAL_VERIFIED** ngày 2026-12-06 (Asia/Bangkok) cho bản publish và smoke trên staging cô lập trên laptop. **Staging theo hạ tầng đích còn NOT_VERIFIED. Production NO-GO.**

## Candidate

| Thuộc tính | Giá trị |
| --- | --- |
| Source | `main` và `origin/main` tại `d770c744df6a180e9fa3442a02c6f71deabe4a0a`. Tracked content khớp HEAD. Manifest ghi untracked vì kế hoạch Markdown đang ở checkout. |
| Môi trường | Windows 10.0.26300, SDK .NET 10.0.404, Node.js 26.13.1, Chrome 158.0.8127.108, SQL Server Developer 2017 14.0.2150.2 qua Windows Authentication. |
| Publish | Release, framework-dependent. Đã đối chiếu SHA-256 của 140 tệp publish với package manifest. |
| Package manifest SHA-256 | `3B0D45C3458B2E7ADB0126D9FA1D08FF517E30FF57164E26D22F5D4B65239453` |
| Host DLL SHA-256 | `5F8BC7D7D9433724681B53DC86C24DEC411DA951F06E65C4962622B879D753FE` |
| MT-08 manifest SHA-256 | `97D3E7FD96108637ACCA4EA52D5AD658410DBD29019F656A7D090C0E37BB10BB`. Đã đối chiếu 15 log và exit code của từng bước. |
| Hosted CI | Tại thời điểm đối chiếu, job `bootstrap` đã thành công và `windows-clients` còn chạy. [Run theo SHA](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47656874490) |

Thư mục receipt và package trên laptop là `artifacts/production-readiness/stage1-d770c74/`. Lệnh hồi quy dùng runner từ main. Lượt `Clients` đạt tenant web/native và hai process proof baseline, kiểm tra OpenAPI legacy/tenant cùng SDK generated. Lượt này chạy từ 21:11:47 đến 21:14:38 theo Asia/Bangkok. [Hướng dẫn runner](../../multitenancy/verification-handoff.md)

```powershell
pwsh -NoProfile -File scripts/Test-MultiTenant.ps1 -Scope Clients -OutputDirectory artifacts/production-readiness/stage1-d770c74
```

## Staging managed trên laptop

Lượt staging chạy **cùng DLL publish Release** qua HTTPS reverse proxy loopback, với host profile managed và proof mode tắt. Proxy dùng đúng một peer đã khai báo. Backend từ chối đường gọi thẳng với 400 và readiness qua proxy trả 200. Dùng hai managed client staging `stage-web` và `stage-native`, issuer HTTPS trên proxy, web HTTPS callback, native loopback callback và bộ khóa thử riêng cho signing, encryption và bảo vệ Data Protection. Chrome chỉ ghim SPKI của chứng chỉ web callback synthetic. Fingerprint và cấu hình đã lọc được ghi trong log.

| Kiểm tra | Kết quả quan sát |
| --- | --- |
| Control Plane và SQL A/B | Migration Control Plane và reconcile manifest client thành công. Provisioning hai catalog và replay giữ Operation ID/Attempts. SQL xác nhận identity đúng từng catalog. A/B có cùng Warehouse ID và Code với marker khác nhau. |
| Web | Chrome qua proxy chạy PKCE, chọn và chuyển tenant, refresh, role lookup/cache, CRUD, draft và revoke. B đọc ID chỉ tồn tại ở A nhận 404. Dùng version từ catalog khác nhận 409. Hai update cùng version nhận 200/409. SQL audit đối soát A ba commit và B một commit, cùng catalog, tenant, actor, client và correlation. |
| Native | Chạy PKCE, đọc đúng marker A/B, refresh, xử lý draft khi chuyển tenant, mở lại phiên B từ DPAPI và revoke. |
| Ingress và vòng đời | Proxy ghi nhận 130 request được forward. Trong ca suspend và sau restore logic A, access token cũ của A trả 401 và B trả 200. |
| Dọn staging | Runner đóng các process, xóa catalog synthetic và kho khóa thử tạm. SQL kiểm tra còn 0 database mang prefix của hai runner. |

Lượt managed thành công lưu tại `managed-attempt3.txt` với SHA-256 `63292C77E348A72FC0904FED90DC2832C36E59A16145ED410E28F9D94A8F5B6B`. Cùng thư mục giữ `generate-managed-stage1.mjs` và `managed-stage1.mjs` để tái lập. Harness được tạo từ runner gốc và tái sử dụng proxy fixture có sẵn. Hai lượt thử trước dừng khi cấu hình thư mục key ring và khi kiểm readiness qua trust của Node. Lượt đạt tạo thư mục key ring trước khi chạy và probe TLS bằng CA thử chỉ định.

```powershell
$stage1 = Join-Path $PWD 'artifacts/production-readiness/stage1-d770c74'
node (Join-Path $stage1 'generate-managed-stage1.mjs')
$env:SAPI_PROOF_HOST_DLL = Join-Path $stage1 'host/publish/SerenityApi.Web.dll'
$env:SAPI_PROOF_NATIVE_DLL = Join-Path $stage1 'build/bin/SerenityApi.DotnetProbe/debug/SerenityApi.DotnetProbe.dll'
node (Join-Path $stage1 'managed-stage1.mjs')
```

## Còn thiếu trước khi chốt staging đích

- Chưa có endpoint, topology/edition hoặc quyền staging đích được cung cấp. Lượt cô lập dùng cùng Windows principal có quyền phục vụ fixture và provisioning. Cần kiểm quyền hiệu lực bằng danh tính riêng thực tế cho runtime, migration/provisioning, backup/restore và restore verifier, gồm ca runtime bị từ chối DDL/lệnh vận hành.
- Cần kiểm lại đúng đăng ký client, TLS/issuer/CORS/host allowlist, kho key/secret, độ bền key ring, time sync và quota trên ingress đích. Lượt smoke local dùng khóa synthetic và chỉ kiểm luồng đăng nhập thông thường.
- Chặng này chưa thực hiện restore Control Plane, cutover/rollback hoặc mở traffic production. [Điều kiện mở production](../../multitenancy/production-readiness.md) · [Kế hoạch thực hiện](../../superpowers/plans/2026-12-06-production-readiness.md)
