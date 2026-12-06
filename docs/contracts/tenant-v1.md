# OpenAPI và SDK tenant v1

Host bật multi-tenancy phục vụ [hợp đồng tenant](tenant-v1.openapi.json) tại `GET /openapi/tenant-v1.json`. Hợp đồng mô tả 26 operation Warehouse, TenantAdministration, danh tính và phiên. `GET /api/v1/me` trả `TenantId`, `OrganizationId`, `ClientId`, `Subject`, quyền và operation khả dụng theo bearer hiện tại. Server dùng bearer để xác định database và quyền. Trong chế độ này, `/api/v1/sessions` và `revoke-all` có phạm vi tenant hiện tại.

| Thành phần | Điểm vào |
| --- | --- |
| .NET | `SerenityApi.Sdk.Tenant.ApiClient`, `SerenityApi.Sdk.ClientProfile.WithTenant(Guid)` và `SerenityApi.Sdk.TenantSession.OpenAsync`. |
| TypeScript | `serenity-api-sdk/generated-tenant`, `serenity-api-sdk/client-profile` và `serenity-api-sdk/tenant-session`. |
| Probes | [Web](../../clients/web-probe/README.md) và [native](../../clients/dotnet-probe/README.md). |

## Đăng nhập, refresh và chuyển tenant

1. Tạo public-client profile cho HTTPS authority, client ID, callback, scopes và tenant UUID. Đưa tenant vào tham số `tenant` của `/connect/authorize` cùng PKCE S256 và callback state. Đổi code và refresh tại `/connect/token` theo OAuth. Tham số `tenant` chỉ áp dụng cho authorize.
2. Mở `TenantSession` với token mới. SDK xác minh tenant và client ID qua `/me`. Khóa phân vùng gồm authority, client ID, tenant UUID và subject. Khi resume, truyền subject đã xác minh trước đó. Mỗi refresh được đối chiếu lại tenant, client ID, tổ chức và subject trước khi dùng hoặc lưu.
3. Dùng `session.Api` hoặc `session.api` để gọi API. Role reference cache thuộc phiên đã xác minh và gửi revision để server kiểm tra lại mỗi lần đọc. Sau mutation ACL, có thể xóa cache bằng `InvalidateRoleReference` hoặc `invalidateRoleReference`.
4. Khi đổi tenant, dispose hoặc clear phiên hiện tại, dọn dữ liệu hiển thị và mở lượt authorize mới. `SignOutAsync` hoặc `signOut` gửi yêu cầu thu hồi trong tenant và luôn xóa phiên cục bộ. Sau HTTP 401, SDK vô hiệu hóa phiên. Nếu mất ACK của mutation, đọc lại trạng thái để đối chiếu trước khi gửi yêu cầu nghiệp vụ mới.

Web probe giữ token trong bộ nhớ tab, gắn bản nháp chờ đăng nhập lại với khóa phân vùng và xóa transaction PKCE tại callback. Native probe dùng Windows DPAPI cho refresh token và đối chiếu lại hồ sơ trước khi lưu token thay thế. Khi đổi tenant, probe native yêu cầu lưu hoặc bỏ bản nháp trước và xóa credential cũ tại vault của tenant đang thoát.

## Xuất và kiểm tra hợp đồng

Chạy từ thư mục gốc sau khi build.

```powershell
dotnet src/SerenityApi.Web/bin/Debug/net10.0/SerenityApi.Web.dll --export-openapi docs/contracts/tenant-v1.openapi.json --environment Development --Authentication:EnableProofClient=true --MultiTenancy:Enabled=true
node scripts/api-contract.mjs generate-tenant
node scripts/api-contract.mjs check-tenant
```

`node scripts/api-contract.mjs check` kiểm tra SDK legacy. `node scripts/tenant-sdk-proof.mjs` chạy web và native với hai SQL catalog synthetic trên SQL Server tại `localhost`. Cần quyền tạo/xóa database thử nghiệm, `sqlcmd`, Chrome, chứng chỉ HTTPS Development được tin cậy, bản build host và native probe, cùng `npm --prefix clients/web-probe ci --ignore-scripts` và `npm --prefix clients/web-probe run build`. Harness cấp tên ngẫu nhiên cho control database và hai tenant catalog rồi dọn chúng khi kết thúc.
