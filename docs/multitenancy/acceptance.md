# Acceptance matrix — Multi-Tenant

Tất cả case dưới đây là **NOT_VERIFIED** tại MT-00. `PASS` chỉ được gắn với final HEAD + môi trường + raw evidence (HTTP/SQL/CI). Dùng ít nhất hai tenant DB độc lập A/B và tối thiểu một global user có membership khác nhau; A và B phải có dữ liệu trùng code/ID kiểm soát để thử rò rỉ.

| ID | Oracle / điều kiện PASS |
| --- | --- |
| MT-CP-01 | Tạo Organization A/B và Tenant A/B riêng; hierarchy và unique keys có FK/index đúng |
| MT-CP-02 | Provision cùng idempotency key nhiều lần chỉ có một tenant/DB mapping hợp lệ |
| MT-CP-03 | Tenant Disabled/Suspended/Failed không được xác thực thành Active |
| MT-CP-04 | Client không đọc/ghi catalog, connection string hoặc secret reference |
| MT-AUTH-01 | Mỗi token được bind đúng subject+client+active tenant, issuer/audience/scope đúng |
| MT-AUTH-02 | Token A + header/route/body `TenantId=B` không truy cập DB B |
| MT-AUTH-03 | Subject không là active member của B không thể issue/refresh token B |
| MT-AUTH-04 | Revoke/suspend membership/tenant làm token cũ bị từ chối trước expiry |
| MT-AUTH-05 | Refresh rotation/reuse/lost ACK/restart không đổi tenant hoặc hồi sinh revoked token |
| MT-AUTH-06 | Cookie OIDC, CSRF, callback, native PKCE không cấp tenant vượt authorized scope |
| MT-AUTH-07 | Managed client disabled/reconfigured làm token tương ứng mất hiệu lực |
| MT-AUTH-08 | `/me` chỉ trả tenant active/permission/operations thực sự của bearer |
| MT-DB-01 | Tenant A/B cùng một SQL instance vẫn được route đến **hai catalog riêng** |
| MT-DB-02 | Missing/invalid tenant context hoặc registry outage: deny, **không fallback** |
| MT-DB-03 | DB B unavailable không trả dữ liệu A, không đổi tenant trong connection pool |
| MT-DB-04 | Control-plane migrations không tạo Warehouse schema một cách ngầm định |
| MT-DB-05 | Tenant migrations không tạo/cấp lại global authority; failed B không đánh dấu B Active |
| MT-DB-06 | Reprovision/restart/upgrade được resume idempotent; receipts theo từng tenant |
| MT-ACL-01 | Admin A không list/retrieve/update/delete User/Role/Grant của B |
| MT-ACL-02 | Super-admin System không tự có quyền đọc Warehouse A/B |
| MT-ACL-03 | Direct user permissions, role memberships, grant tiers được kiểm tra đúng tenant |
| MT-ACL-04 | Role Reference/Lookup/Permission Tree và cache không trả bản ghi tenant khác |
| MT-ACL-05 | Revoke/grant/role edit invalidates cache; concurrent mutations giữ strict version/audit |
| MT-DATA-01 | Warehouse List/Retrieve/Lookup của A không thể thấy record B, kể cả ID đoán được |
| MT-DATA-02 | Warehouse Create/Update/Delete của A không sửa B qua forged ID/JSON/filter |
| MT-DATA-03 | Concurrent read/write và version conflict vẫn rollback đúng tenant |
| MT-DATA-04 | Audit owner/actor/tenant được ghi đúng, không rò quyền qua export/lookup |
| MT-SDK-01 | TS/.NET SDK giữ token, refresh, cache riêng cho mỗi tenant/profile |
| MT-SDK-02 | Switch tenant, logout, revoke, restart và offline draft không áp token/cache A vào B |
| MT-OPS-01 | Suspend lập tức deny API/worker, không chỉ ẩn UI hoặc chờ TTL |
| MT-OPS-02 | Restore không hồi sinh grant/revision bị revoke; audit đầy đủ |
| MT-OPS-03 | Decommission có approval/audit, không tự xóa database |
| MT-OPS-04 | Full CI final HEAD: regression baseline + two-tenant SQL + native/web proof, artifacts đối soát |

## Evidence tối thiểu

Mỗi test quan trọng cần tenant key A/B, `DB_NAME()` hoặc catalog ID oracle, subject/client, request ID, SQL transaction outcome, chứng cứ quyền/status, status HTTP và source SHA. Không ghi raw bearer/refresh token/password hoặc secret. Test thiếu SQL thực, chưa chạy trên final HEAD hoặc skip không phải PASS.

Không sửa baseline source receipts `docs/evidence/SAPI-*`: các bằng chứng đó chỉ áp dụng một tenant.
