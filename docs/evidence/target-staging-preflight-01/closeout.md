# Tiền kiểm staging đích — Bước 0–1 sau PR #24

**Staging đích BLOCKED. Production NO-GO.** Tiền kiểm lúc 00:30:57 ngày 2026-12-07 (Asia/Bangkok), từ `main` `0a9f83afeef31f139b0607ac4ef8175cde0e8935`. Chưa mở traffic production. [Checklist đầu vào](../../multitenancy/target-staging-checklist.md) · [Hồ sơ GO/NO-GO](../target-staging-step05/closeout.md)

## Kết quả tiền kiểm

| Hạng mục | Kết quả quan sát |
| --- | --- |
| Bước 0 · Candidate laptop | Publish Release thành công trên Windows x64 `10.0.26300`, .NET SDK `10.0.404`. Đối chiếu SHA-256 **140/140 tệp** trong manifest với package. Manifest báo working tree dirty do khác biệt line endings. Khi bỏ qua CR ở cuối dòng, nội dung tệp tracked khớp commit đã publish. Đối chiếu lại hash DLL rollback tham chiếu tại `29667a74322c1a568d89c64ac1321acf2029a20b`. Chưa chốt cấu hình triển khai và package rollback trên hạ tầng đích. |
| Bước 0 · Host staging đích | **BLOCKED**. Không thấy cấu hình truy cập host staging trong các tệp cấu hình đã dò hoặc tên biến phiên PowerShell. GitHub trả danh sách environment, repository variable và repository secret trống trong phạm vi đã truy vấn. Biến SQL test mang tên dự án khác không được dùng. Chưa xác nhận hostname, OS, đường deploy hoặc quyền truy cập host đích. |
| Bước 1 · Kết nối SQL | Trên laptop, dịch vụ SQL chạy và `sqlcmd` kết nối `localhost` vào `master` bằng Windows Integrated Authentication. Truy vấn chỉ đọc trả SQL Server Developer 2017 `14.0.2150.2` và `sysadmin=1` cho phiên local. Kết nối từ host staging đích **BLOCKED** vì thiếu host/endpoint và danh tính đích. |
| Bước 1 · Quyền Control Plane và A/B | **BLOCKED**. Chưa có tên catalog, mapping và danh tính runtime đích để kiểm grants, truy cập chéo hoặc routing A/B. Không chạy mutation, migration hay diễn tập mất kết nối trong lượt này. Kết quả Local Verified trước đó thuộc fixture laptop. [Receipt quyền và routing trước đây](../target-staging-step01/closeout.md#bước-1--quyền-và-định-tuyến-ab-trên-laptop) |
| Hosted CI đúng SHA | Khi lấy snapshot, run báo `queued`, job `bootstrap` báo `queued`, `windows-clients` báo `in_progress`. Chưa có kết quả `mt08-gate`. [Hosted run](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47679368974) |

## Đầu vào bạn cần cung cấp

1. **Để bắt đầu bước 0–1:** Host/OS staging và cách truy cập để deploy, đường từ host đó tới SQL, host/instance/cổng và phiên bản/edition SQL dự kiến. Chỉ rõ tên Control Plane và hai catalog A/B cùng tenant/connection key tương ứng. Xác nhận dùng bộ fixture A/B tổng hợp hoặc chỉ định bộ dữ liệu thử.
2. **Để kiểm quyền:** Danh tính hoặc tham chiếu secret riêng cho runtime Control Plane, runtime A/B, migration/provisioning, backup/restore và restore operator/verifier. Chỉ rõ catalog mỗi danh tính được phép truy cập và quyền dùng fixture riêng cho migration, các ca kiểm quyền âm tính và ngắt riêng Control Plane hoặc B. Cấp quyền và secret qua kho của staging.
3. **Để chạy các bước sau:** Ingress HTTPS, upstream/trust/TLS, đăng ký client/key ring và quyền điều khiển route. Kênh cảnh báo, route staging và người ACK. Kho backup/đích restore, quyền, retention và RPO/RTO. Dữ liệu đại diện, mục tiêu tải và cửa sổ cutover. [Chi tiết theo từng nhóm](../../multitenancy/target-staging-checklist.md#bạn-cần-cung-cấp-hoặc-xác-nhận)

## Receipt

Tệp dưới `artifacts/production-readiness/target-staging-preflight-01-0a9f83a/` trên laptop. Receipt lưu kết quả probe và metadata. Chỉ khảo sát tên biến cấu hình, không đọc giá trị credential.

```powershell
$step = 'artifacts/production-readiness/target-staging-preflight-01-0a9f83a'
pwsh -NoProfile -File scripts/Publish-SapiHost.ps1 -OutputDirectory "$step/host"
pwsh -NoProfile -File "$step/Verify-Preflight.ps1"
```

| Receipt | SHA-256 |
| --- | --- |
| `host/package-manifest.json` | `6473AF65E0C08521BA4FD7F562186634ED4C34963EEC3E1E83BEB7021B7B3BFD` |
| `host/publish/SerenityApi.Web.dll` | `5730C1C909F4DB28789A06AE8853EBDB6466463E822A920767A15D62776FA4CA` |
| `preflight.json` | `61B71857A4C20342500ABF2FA2193863BB98A478DCDA5632D68B748DA9E5FF3E` |
| `publish.txt` | `011E8D5F98F25C72C245C898282FBC441085533A5AC5A12C1C26D09001F3A729` |
