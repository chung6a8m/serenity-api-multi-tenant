# ADR-007 — Multi-tenant theo database-per-tenant

| Thuộc tính | Giá trị |
| --- | --- |
| Ngày | 2026-12-06 (Asia/Bangkok) |
| Trạng thái | **ACCEPTED: topology và security invariants**; **DESIGN SPIKE REQUIRED:** chi tiết tích hợp Serene Identity/Role |
| Baseline | `serenity-api@288a1c714e9f`; 0 patch Serenity core là mục tiêu |
| Ràng buộc | System (1) → Organization (n) → Tenant (n); một SQL Server database cho mỗi tenant |

## Bối cảnh

`serenity-api` là một host với `ConnectionStrings:Default` chung cho Serenity Users/Roles/Permissions, Warehouse và EF Core OpenIddict. `UserRow`, `RoleRow`, `UserRoleRow`, `UserPermissionRow`, `RolePermissionRow` hiện chưa tenant-aware. `WarehouseReadScope` chỉ lọc owner, không lọc tenant. Dùng baseline như thể đã có cách ly tenant có thể lộ dữ liệu và quyền.

Tài liệu Serenity có ví dụ `IMultiTenantRow`/`MultiTenantBehavior` cho **shared database**. Những ví dụ đó không thay thế thiết kế tenant-per-database ở đây, nhưng nguyên tắc ngăn đọc/ghi ngoài phạm vi, đặc biệt trên List/Retrieve/Save/Delete và lookup, vẫn phải được kiểm chứng. Tham khảo: https://serenity.is/docs/v/10.5.0/tutorials/multi_tenancy/multi_tenancy

## Quyết định kiến trúc

1. **Topology:** một host ASP.NET Core, một Control Plane SQL Server và **N database nghiệp vụ tách biệt**, một database trên mỗi tenant. Không sinh microservice auth/tenant hoặc fork Serenity core chỉ để routing.
2. **Hierarchy:** một System có nhiều Organization; mỗi Organization có nhiều Tenant. Không đánh đồng Customer/Distributor/Legal entity/Sales point với Tenant nếu chưa có mapping nghiệp vụ.
3. **Control Plane:** registry `Organizations`, `Tenants`, lifecycle `Pending/Provisioning/Active/Suspended/Failed/Retired/Decommissioned`, mapping đến **server-owned** connection key/secret reference, revision, operations/audit. Không trả SQL connection string qua API.
4. **Identity và authorization:** global subject và account state được duy trì trong Control Plane. Một user chỉ có quyền trên tenant nếu có membership Active; role/permission effective phải gắn tenant, có revision/revoke. Chính xác cách tái sử dụng các bảng Serene admin phải được quyết định bằng spike MT-02/MT-04, không đoán rằng super-admin global tự được đọc tenant data.
5. **Tenant selection:** client có thể khởi tạo login với tenant slug/id đã đăng ký; server tra registry và xác nhận membership. Access token, refresh family và mọi resource authorization phải **ràng buộc một active tenant**. Tenant claim không được tin chỉ vì có trong payload: luôn kiểm tra issuer/audience/signature, lifecycle, membership, security revision và đúng client.
6. **Connection routing:** API dữ liệu dùng kết nối tenant đã kiểm chứng; không chấp nhận client chọn database, connection string, SQL catalog qua header, body, query hoặc route. Không fallback ngầm về `Default`, tenant đầu tiên hay database legacy khi thiếu/không hợp lệ tenant context.
7. **Administrative scope:** System/Organization operators chỉ quản lý control metadata theo quyền riêng; không có quyền đọc dữ liệu tenant mặc định. Tenant-admin chỉ quản trị users/roles/grants của tenant được ủy quyền; đổi tenant phải có phiên/ngữ cảnh riêng.
8. **Isolation:** tenant DB là hàng rào dữ liệu chính, song server vẫn chặn cross-tenant ID, joins, lookups, exports, files, audit, cache, background tasks và cross-tenant object references. ID toàn cục không đồng nghĩa quyền truy cập.
9. **Provisioning:** bootstrap/migration tách Control Plane khỏi Tenant DB, idempotent, có checkpoint và receipt; failure của tenant B không đánh dấu B Active hoặc làm thay đổi quyền tenant A. Không tuyên bố atomicity xuyên database.
10. **Security operation:** revoke/suspend phải có hiệu lực tại server ngay cả khi access token chưa hết hạn; restore dữ liệu cũ không được hồi sinh grants đã thu hồi. Mọi thay đổi membership/role/permission/tenant status làm cache cũ không còn được phục vụ.
11. **Compatibility:** giữ ngữ nghĩa JSON Serenity, OpenAPI versioning, SDK TS/.NET, OpenIddict Authorization Code+PKCE/refresh và nhận diện subject ổn định. Không suy diễn các client proof cũ là đã tenant-safe.
12. **Cutover legacy:** database đơn tenant hiện có phải có plan inventory, seed tenant, xác minh dữ liệu và dual-run prohibition; không tự ý chuyển schema, xóa dữ liệu hoặc biến NULL tenant thành quyền truy cập toàn cục.

## Những điểm phải chứng minh trước khi triển khai

- Cách giữ `UserRow` và Serenity permission services trong control DB trong khi role/user grants được phân tách theo tenant; cache key và logic super-admin cần kiểm chứng trên SQL thật.
- Cách chọn tenant trong luồng cookie → authorize → code → access/refresh, chống request forgery và token switching; managed clients tenant scope.
- Cách mở `ISqlConnections` cho Warehouse theo request **mà không dùng scoped state trong singleton** hoặc sửa Serenity core; kiểm chứng pool reuse.
- Cách tách FluentMigrator DefaultDB và EF OpenIddict migrations; thiết kế SQL schema, version và upgrade/rollback.

Nếu spike chứng minh một yêu cầu không thể đạt với extension path, ghi ADR mới về trade-off. Không tự chuyển sang shared-DB `TenantId` chỉ vì tài liệu Serenity minh họa như vậy.

## Trạng thái bằng chứng

MT-00 chỉ xác nhận import Git tree. **Không** có bằng chứng runtime cross-tenant, SQL provisioning, CI tenant-isolation hoặc production. Điều kiện mở traffic đa tenant phải theo [acceptance matrix](../multitenancy/acceptance.md).
