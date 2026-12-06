# Kiến trúc và luồng multi-tenant (MT-00 design baseline)

> Khi bật `MultiTenancy:Enabled`, Control Plane giữ Users/OpenIddict, membership, ACL và registry. Provisioning xác minh catalog tenant trước khi kích hoạt. Warehouse dùng catalog đã xác minh cho List/Retrieve/Lookup và Create/Update/Delete. Phép ghi cần migration audit tại catalog đó. Hợp đồng OpenAPI/SDK tenant thuộc MT-06. Xem [bằng chứng hiện tại](acceptance.md).

## 1. Ranh giới dữ liệu

```text
Independent Web / Native SDKs
          |
   HTTPS + OpenIddict (Authorization Code / PKCE / refresh)
          |
  ASP.NET Core + Serenity host  (one deployment)
          |
   Tenant authentication & membership gate -- DENY unless Active
          |
          +-- Control Plane SQL Server database
          |   System / Organizations / Tenants / status / database mapping
          |   global identities / OpenIddict / token families / managed clients
          |   tenant memberships and effective permission revisions
          |
          +-- Server-side TenantConnectionResolver
                    +-- Tenant A SQL Server database: Warehouse + domain data
                    +-- Tenant B SQL Server database: Warehouse + domain data
                    +-- Tenant C SQL Server database: Warehouse + domain data
```

Tenant DB là các database riêng; có thể cùng một SQL instance trong môi trường dev. Control Plane chịu trách nhiệm tenant registry và quyền điều phối; không cung cấp SQL catalog/credentials cho client. API data-plane phải luôn có tenant context hợp lệ.

Global Users và OpenIddict ở Control Plane. Principal dùng subject và canonical username từ `UserRow`; `IUserAccessor` đọc principal của request. Các bảng tenant ACL ràng buộc role/permission vào TenantId và membership tại Control Plane. Tenant administration và `/me` dùng cùng authority ACL tenant. Xem [spike identity](../evidence/MT-02A/closeout.md) và [ACL tenant](../evidence/MT-04B/closeout.md).

## 2. Request flow có xác minh

1. Client yêu cầu đăng nhập/chọn tenant bằng identifier công khai, không phải connection string. Host tra registry và trạng thái tenant.
2. Host xác thực global user; xác minh membership/quyền tới đúng tenant và client registration, xác nhận revision; chỉ sau đó issue code/access/refresh gắn tenant.
3. Bearer validation kiểm tra token, family, account state, client generation **và** tenant status, membership revision, actor binding. Tenant-disabled/revoked phải bị từ chối kể cả token còn hạn.
4. `TenantContext` request-scoped bất biến được lấy từ principal đã xác minh, không đọc body/query/header tuỳ ý. Lệnh nghiệp vụ chỉ dùng `TenantConnectionResolver` từ context đó.
5. Permission evaluation chạy tại boundary tenant tương ứng; hệ thống quản trị global không bypass. List/Retrieve/Lookup/Save/Delete và SQL ad hoc đều chạy trên DB tenant đang xác minh.
6. Audit ghi user, tenant, org, client ID, correlation ID, kết quả; không log refresh token, password, secret hoặc raw connection strings.

### Các đường cần xử lý riêng

- **OAuth/refresh:** gia đình token gắn subject + client + tenant + revision; đổi tenant phải tạo hoặc cấp lại session được ủy quyền, không đổi header cho token cũ.
- **Cookie/admin:** System administration và Tenant administration khác quyền và route. Cookie login không tự chứng minh tenant membership cho business API.
- **Cache:** cache key phải gồm tenant và permission/membership generation hoặc được invalidated chính xác. Không cho `RoleReference` và `Permission/Tree` đi qua snapshot tenant khác.
- **Workers:** background jobs lấy tenant key từ persisted work đã được duyệt, verify status trước khi mở DB; không dùng HTTP context.
- **Migration:** Control migration trước, các tenant theo registry, mỗi DB có version/receipt riêng; có thể resume, tiếp tục với tenant khác nhưng cuối cùng trả aggregate failure khi còn tenant lỗi.

## 3. DB và transaction boundary

- Control Plane có `OrganizationId`, `TenantId` (opaque stable IDs), trạng thái, config revision và secret reference. Không để user gửi tên database vào mutation.
- Tenant DB dùng migrations nghiệp vụ độc lập, nhưng có thể triển khai cùng SQL Server 2017+/2022 theo tương thích đã kiểm chứng.
- Mọi transaction nghiệp vụ thuộc **một tenant DB**; transaction auth/control không tự thành atomic transaction với tenant DB. Các bước xuyên DB phải có saga/checkpoint/reconciliation thay vì rollback giả.
- UserId/Subject global có thể được audit trong DB tenant nhưng không xây foreign key SQL xuyên database; kiểm tra binding bằng gate và audit độc lập.
- Tên database, quyền SQL và connection pool được map ở server; secret đổi/rotate theo runbook, không hardcode metadata do client cung cấp.

## 4. Quy trình vận hành

Create tenant → ghi Pending + idempotency key → provisioning DB → migrate + seed/check → verify độc lập → Active. Khi provisioning lỗi, tenant vào Failed và dữ liệu còn để sửa chữa. Suspend tăng revision và chặn phiên cũ sau commit. Restore xác minh catalog rồi mở lại tenant đã suspend bằng revision mới. Retire kết thúc phục vụ và cho phép phê duyệt decommission. Decommission giữ database và ghi audit. Xem [quy trình MT-07](tenant-lifecycle.md).

## 5. Điều kiện đủ để công bố multi-tenant

Chỉ khi hoàn thành MT-01 đến MT-08 theo [roadmap](roadmap.md), SQL thực hai tenant, negative authorization tests, identity/refresh tests, migrations và CI; trạng thái tạm thời là **NOT_VERIFIED**. Không dùng trạng thái pass của baseline một tenant để kết luận tính cách ly.
