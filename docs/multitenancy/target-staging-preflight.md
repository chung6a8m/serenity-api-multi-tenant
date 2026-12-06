# Lệnh tiền kiểm host, SQL và quyền A/B

Cơ sở `main` tại `bb79f125eb6e9701644767a2a1b793961bdd64e3`. **Staging đích BLOCKED. Production NO-GO. Chưa mở traffic production.** Chạy script chỉ đọc trên host staging sau khi xác nhận endpoint, catalog và quyền truy cập fixture. [Bản nháp đầu vào](target-staging-inputs-draft.md)

## Chuẩn bị cấu hình

Tạo tệp JSON ngoài Git theo mẫu. Điền `[Environment]::MachineName` của host staging, endpoint trùng `Data Source` trong secret, catalog, login kỳ vọng theo `ORIGINAL_LOGIN()` và GUID thực tế của Organization/Tenant. Với `ConnectionRef` dạng `env:TÊN_BIẾN`, cơ chế secret staging cấp biến môi trường cho phiên chạy. Giá trị biến là chuỗi kết nối của vai trò đó, giữ ngoài tệp, lệnh gọi và log. SQL client yêu cầu TLS và xác minh chứng chỉ.

```json
{
  "Environment": "staging",
  "ExpectedHost": "",
  "ControlPlane": {
    "Endpoint": "",
    "Catalog": "",
    "ExpectedLogin": "",
    "ConnectionRef": "env:STAGING_SQL_CONTROL_PLANE"
  },
  "A": {
    "Endpoint": "",
    "Catalog": "",
    "ExpectedLogin": "",
    "ConnectionRef": "env:STAGING_SQL_TENANT_A",
    "OrganizationId": "",
    "TenantId": "",
    "ConnectionKey": ""
  },
  "B": {
    "Endpoint": "",
    "Catalog": "",
    "ExpectedLogin": "",
    "ConnectionRef": "env:STAGING_SQL_TENANT_B",
    "OrganizationId": "",
    "TenantId": "",
    "ConnectionKey": ""
  }
}
```

## Chạy tiền kiểm

Từ checkout chứa script trên host staging, dùng PowerShell 7. `-ValidateOnly` kiểm tra cấu trúc mà không nạp secret hoặc chạm mạng.

```powershell
$inputFile = 'C:/staging/preflight-inputs.json'
pwsh -NoProfile -File scripts/Test-TargetStagingPreflight.ps1 -ConfigPath $inputFile -ValidateOnly
pwsh -NoProfile -File scripts/Test-TargetStagingPreflight.ps1 -ConfigPath $inputFile
```

Lượt mặc định kiểm Control Plane và catalog A/B trước khi thử mở catalog chéo theo cả hai chiều. Với Windows Integrated Authentication, chạy riêng từng vai trò trong phiên mang đúng danh tính tích hợp và inject tham chiếu của vai trò đó. Thay `A` lần lượt bằng `ControlPlane`, `A`, `B`. Chỉ kết luận ca chéo đạt sau khi cả hai kiểm tra catalog chính A/B đều thành công.

```powershell
pwsh -NoProfile -File scripts/Test-TargetStagingPreflight.ps1 -ConfigPath $inputFile -Role A
```

Script kiểm tên máy, login/catalog hiệu lực, mapping registry của tenant Active, identity trong catalog A/B, một số grant runtime cần thiết và quyền rộng không được cấp. Lỗi TLS, DNS, timeout hoặc mapping sai giữ ca **BLOCKED**. Nếu runtime mở được catalog bên kia, ca truy cập chéo **FAIL**. Lưu kết quả với UTC, SHA và hash tệp cấu hình tại nơi lưu evidence của staging.

Đây là tiền kiểm trước migration/provisioning, backup/restore, thử mất kết nối và đối soát HTTP/SQL MT-DB-02/03, MT-DATA-03. [Script tiền kiểm](../../scripts/Test-TargetStagingPreflight.ps1) · [Kế hoạch bước 1](../superpowers/plans/2026-12-06-target-staging-verification.md#1-kiểm-quyền-sql-và-định-tuyến-trước-khi-thử-lỗi)
