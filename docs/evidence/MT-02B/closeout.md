# MT-02B — OIDC ràng buộc tenant

**LOCAL_VERIFIED** cho các ca HTTP/SQL được liệt kê, tại
`ba362d6995794a7ded1eae83202ff0cc2ec1f538`, 2026-12-06 (Asia/Bangkok).
Windows, .NET SDK 10.0.404, SQL Server Developer 2017 14.0.2150.2.

Lệnh chạy `dotnet test --project tests/SerenityApi.IntegrationTests/SerenityApi.IntegrationTests.csproj --no-restore -- --filter-class 'SerenityApi.IntegrationTests.Tenant*'`
với `SAPI_SQL_TEST_CONNECTION` dùng Windows Authentication đến SQL local.
Kết quả **13 pass, 0 fail, 0 skip**. Log local
`artifacts/multitenancy/mt-02b-sql.txt`, SHA-256
`264712D5D3CFA3678663CFEFAE4E39EA175FC9C3DA9208FE5D75D5822B4A1D3C`.

Test trên Control Plane và hai tenant catalog tổng hợp chứng minh consent
cần tenant GUID, active membership và active client grant. Consent cho A
từ chối sửa tenant thành B, dù cùng người dùng và client có quyền ở B.
Authorization Code + PKCE và refresh giữ tenant A, `/me` giữ A khi có header
B, và việc thu hồi membership/client grant làm access và refresh bị từ chối.
Khôi phục membership A không hồi sinh token cũ.

`MultiTenancy:Enabled` bật tenant authorization. Client gửi `tenant` cho
`/connect/authorize`. Quản trị Control Plane tạo từng cặp
`platform.TenantClients(TenantId, ClientId)` và từng membership bằng
quyền SQL vận hành. Client vẫn cần đăng ký OpenIddict và scope tương ứng.
Chế độ tenant đóng các route Warehouse và Administration của baseline.
JWT/refresh cũ thiếu binding sẽ bị từ chối tại chế độ này.

Phạm vi bằng chứng gồm MT-AUTH-01/02/03/04/05/06/07/08 ở các tình huống trên.
Các tình huống mất ACK, restart và race ở chế độ tenant, SQL data routing,
quyền/operations tenant thực tế, và production cutover chờ kiểm chứng.
