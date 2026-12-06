# Acceptance matrix — Multi-Tenant

**Chốt nghiệm thu MT-00–MT-08:** hoàn tất phạm vi local tại main merge PR #15. Production **NO-GO**. Xem [kết quả từng increment và các ca còn cần chứng minh](production-readiness.md).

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

## Bằng chứng local MT-02A đến MT-04B

Chạy trên Windows với SQL Server Developer 2017 và database tổng hợp.
Các trạng thái sau áp dụng cho tình huống đã chạy và source ghi trong
receipt. Warehouse HTTP, SDK đa tenant, production restore/cutover và
kiểm chứng tích hợp CI thuộc các mốc tiếp theo.

| ID | Trạng thái | Tình huống đã kiểm chứng |
| --- | --- | --- |
| MT-CP-03, MT-AUTH-03 | **LOCAL_VERIFIED** | Active membership, Organization/Tenant và account state. Consent từ chối khi thiếu membership hoặc client grant. [MT-02A](../evidence/MT-02A/closeout.md) · [MT-02B](../evidence/MT-02B/closeout.md) |
| MT-AUTH-01/02/04/05/06/07/08 | **PARTIAL_LOCAL_VERIFIED** | PKCE, consent, ràng buộc family, refresh, revoke và profile theo tenant. Case lifecycle còn lại theo MT-07/08. [MT-02B](../evidence/MT-02B/closeout.md) · [MT-04B](../evidence/MT-04B/closeout.md) |
| MT-DB-01/02/03/04 | **LOCAL_VERIFIED** | Hai catalog A/B cùng SQL instance, trùng Warehouse ID/code. Resolver từ chối thiếu context/mapping, catalog sai và B offline. Control Plane mới không tạo bảng Warehouse. [MT-03A](../evidence/MT-03A/closeout.md) |
| MT-CP-02, MT-DB-05/06 | **LOCAL_VERIFIED** | Hai catalog provision bằng operation ID, replay trả receipt cũ. B giữ checkpoint khi lỗi kiểm tra identity và resume sau sửa mapping. [MT-03B](../evidence/MT-03B/closeout.md) |
| MT-ACL-01/03/04/05 | **LOCAL_VERIFIED** | Admin và thành viên bị scope theo tenant; quyền được cấp/thu hồi quan sát qua cache đã làm nóng. Lookup, reference, tree, revision conflict và audit được thử trên SQL thật. [MT-04A](../evidence/MT-04A/closeout.md) · [MT-04B](../evidence/MT-04B/closeout.md) |
| MT-ACL-02 | **PARTIAL_LOCAL_VERIFIED** | Super-admin global không có bypass tenant ACL. Warehouse HTTP tenant còn đóng; test data-plane thuộc MT-05. [MT-04A](../evidence/MT-04A/closeout.md) |

## Bằng chứng local MT-05A và MT-05B

| ID | Trạng thái | Tình huống đã kiểm chứng |
| --- | --- | --- |
| MT-DATA-01 | **LOCAL_VERIFIED** | List, Retrieve và Lookup qua HTTP trả dữ liệu A/B đúng bearer khi Warehouse ID/code trùng. Header và ID do client cung cấp không đổi catalog. Owner scope áp dụng cùng bộ lọc. [MT-05A](../evidence/MT-05A/closeout.md) |
| MT-ACL-02, MT-DB-01/02 | **LOCAL_VERIFIED** | Warehouse từ chối global super-admin thiếu tenant grant. Mapping sai giữa A/B trả 503, tenant A vẫn đọc được. [MT-05A](../evidence/MT-05A/closeout.md) |
| MT-DATA-02 | **LOCAL_VERIFIED** | Create cùng code ở A/B thành công độc lập. Dùng token A và header B chỉ sửa/xóa A. TenantId giả bị từ chối. ID chỉ có ở B và bản ghi của owner khác trả 404. Version B dùng với ID trùng ở A trả 409. [MT-05B](../evidence/MT-05B/closeout.md) |
| MT-DATA-03 | **LOCAL_VERIFIED** | Hai request cùng version chờ cùng khóa SQL, một commit và một 409. Lỗi ở audit rollback cả dữ liệu lẫn audit. Thu hồi quyền chờ qua commit khi phiên Control Plane vẫn giữ khóa; request sau thu hồi bị từ chối. [MT-05B](../evidence/MT-05B/closeout.md) |
| MT-DATA-04 | **PARTIAL_LOCAL_VERIFIED** | Audit Create/Update/Delete ghi actor, owner, tenant, tổ chức, client và version đúng catalog. Lookup có bằng chứng ở MT-05A; export thuộc phạm vi kiểm chứng tiếp theo nếu mở surface này. [MT-05B](../evidence/MT-05B/closeout.md) |

## Bằng chứng local MT-06

| ID | Trạng thái | Tình huống đã kiểm chứng |
| --- | --- | --- |
| MT-SDK-01 | **LOCAL_VERIFIED** | SDK .NET và TypeScript từ hợp đồng tenant chạy với một Control Plane và hai tenant catalog SQL Server có cùng Warehouse ID. Hai hồ sơ cùng subject đọc đúng catalog, token sai tenant hoặc sai OAuth client bị từ chối và role reference được kiểm tra theo revision trong từng tenant. |
| MT-SDK-02 | **LOCAL_VERIFIED** | Chrome và native chạy A → B, refresh, logout/revoke, bản nháp offline và mở lại. Native resume từ vault DPAPI của B. Credential của A và phản hồi đến muộn bị loại khi đóng phiên. |

Xem [closeout MT-06](../evidence/MT-06/closeout.md) cho lệnh và giới hạn kiểm chứng.

## Bằng chứng local MT-07

| ID | Trạng thái | Tình huống đã kiểm chứng |
| --- | --- | --- |
| MT-OPS-01 | **LOCAL_VERIFIED** | Suspend chờ công việc A đang giữ khóa kết thúc. Sau commit, API, refresh và worker gate từ chối token hoặc binding cũ của A. B tiếp tục phục vụ trên catalog riêng. |
| MT-OPS-02 | **LOCAL_VERIFIED** | SQL Server phục hồi backup catalog nghiệp vụ A, trong khi ACL tại Control Plane vẫn giữ quyền đã thu hồi. Restore từ chối catalog B, drift và rowversion cũ. Đăng nhập mới nhận quyền hiện tại. |
| MT-OPS-03 | **LOCAL_VERIFIED** | Decommission yêu cầu receipt phê duyệt đúng tenant và revision. Hai role SQL thực thi riêng. Catalog và dữ liệu A còn nguyên sau chuyển trạng thái, trong khi B tiếp tục phục vụ. |

Xem [closeout MT-07](../evidence/MT-07/closeout.md) cho lệnh, kiểm chứng xoay khóa và giới hạn.

## Bằng chứng tích hợp MT-08

| ID | Trạng thái | Tình huống đã kiểm chứng |
| --- | --- | --- |
| MT-DB-01/06, MT-DATA-01..04 | **LOCAL_VERIFIED** | Hai catalog A/B có cùng Warehouse ID và Code. Provisioning replay giữ receipt. Browser SDK ghi và đọc lại dữ liệu đúng catalog, xác minh 409 khi tranh version và 404 cho ID chỉ có ở tenant kia. SQL đối soát bốn commit trong process proof. Bộ SQL integration xác nhận overlap bằng hai request cùng chờ khóa và kiểm tra rollback khi audit lỗi. |
| MT-SDK-01/02, MT-OPS-01/02 | **LOCAL_VERIFIED** | Chrome và native chạy trên cùng host publish với SQL A/B. Kiểm tra token/cache/draft theo tenant, refresh, DPAPI resume và revoke. Suspend/restore A không làm token A cũ sống lại. B vẫn đọc được trong cả hai trạng thái. |
| MT-OPS-04 | **LOCAL_VERIFIED / CI_NOT_VERIFIED trong đợt nghiệm thu** | Bộ SQL tích hợp, client tenant A/B và web/native baseline chạy trên laptop. CI tổng hợp hai job SQL và Windows clients. Bằng chứng CI gắn với kết quả xác nhận của từng commit. |

Xem [closeout MT-08](../evidence/MT-08/closeout.md) và [lệnh bàn giao](verification-handoff.md).

## Trạng thái acceptance sau MT-01A (2026-12-06)

MT-01A chỉ kiểm chứng **schema Control Plane trên SQL Server thật** tại PR HEAD `4f5925b9`, merge `fffab2f8`. [Hồ sơ closeout](../evidence/MT-01A/closeout.md).

| ID | Trạng thái MT-01A | Ranh giới chứng minh |
| --- | --- | --- |
| MT-CP-01 | **SCHEMA_CI_VERIFIED / OVERALL_PARTIAL** | Đã test hai Organization, nhiều Tenant, FK, unique keys và ràng buộc dữ liệu trên SQL thật; chưa có operator API/managed provisioning |
| MT-CP-02 | **NOT_VERIFIED** | Unique constraints đã test, nhưng idempotency key, create retry và DB provisioning state machine chưa triển khai (MT-01B/03B) |
| MT-CP-03 | **NOT_VERIFIED** | Đã test giá trị trạng thái hợp lệ và ACTIVE phải có ConnectionKey; chưa có đường xác thực/deny theo lifecycle (MT-02) |
| MT-CP-04 | **NOT_VERIFIED** | ConnectionKey là opaque config key, không phải connection string; chưa có client-facing registry API hoặc thử nghiệm chống rò secrets |
| MT-AUTH/DB/ACL/DATA/SDK/OPS | **NOT_VERIFIED** | Không suy diễn bảo mật multi-tenant từ schema tests hay baseline một tenant |

PR CI run [#47623348943](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47623348943) SUCCESS, SQL **310 PASS / 1 explicit skip / 0 FAIL** (311 total), TypeScript 30/30, .NET 35/35. Post-merge main run [#47624847217](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47624847217): **SUCCESS / MAIN_CI_VERIFIED** tại `fffab2f8`. Không chuyển các case chưa có oracle/receipt thành PASS.

## Phạm vi kiểm chứng MT-01B

| ID | Oracle của increment | Phạm vi còn lại |
| --- | --- | --- |
| MT-CP-01 | Tạo tenant qua lệnh Control Plane ở hai Organization. Tenant trùng code giữa hai Organization được chấp nhận. | Quản trị Organization nằm ngoài CLI MT-01B. |
| MT-CP-02 | Create đồng thời và replay sau commit dùng một tenant và một receipt. Cùng key khác payload hoặc thao tác bị từ chối. | Provision và cấp DB mapping thuộc MT-03B. |
| MT-CP-03, MT-OPS-01 | Suspend tăng revision đúng một lần. Sai Organization hoặc sai lifecycle bị từ chối. Hai tenant catalog giữ nguyên. | Deny API, worker và token sau suspend còn **NOT_VERIFIED**. |
| MT-CP-04 | SQL user thiếu role bị từ chối. Operator chỉ thực thi command, không đọc/ghi mapping trực tiếp. CLI receipt chỉ chứa metadata lệnh. | Chứng cứ cho các API/SDK tương lai còn **NOT_VERIFIED**. |

Xem [lệnh vận hành](registry-operations.md). Các oracle trên chỉ áp dụng cho Control Plane.

## Trạng thái acceptance sau MT-01B (2026-12-06)

**Implementation HEAD:** `3ef42dcc061091b33eb570491b9883255b19ae74`; **main merge:** `abe3a063b0e5a6e1c6a20d7091ba011e953b3108`. PR [#3](https://github.com/chung6a8m/serenity-api-multi-tenant/pull/3) đã MERGED; [PR CI #47628786129](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47628786129) **SUCCESS / PR_CI_VERIFIED** trên final HEAD (SQL 318 pass / 1 explicit skip / 0 fail). [Post-merge main CI #47629716783](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47629716783) **PENDING** tại thời điểm lập hồ sơ; chưa công bố MAIN_CI_VERIFIED. [Hồ sơ closeout](../evidence/MT-01B/closeout.md).

| ID | Kết quả riêng của MT-01B | Trạng thái acceptance tổng thể |
| --- | --- | --- |
| **MT-CP-01** | **CONTROL_PLANE_PR_CI_VERIFIED**: registry create trong hai Organization, trùng code được phép giữa hai Org, tenant `PENDING` với revision 1; database mapping chưa được cấp | **OVERALL_PARTIAL**: provisioning đầy đủ và Organization lifecycle qua API chưa có |
| **MT-CP-02** | **REGISTRY_IDEMPOTENCY_PR_CI_VERIFIED**: concurrent create/replay với cùng key cho một tenant + receipt, hash mismatch và reuse khác operation bị từ chối, rollback transaction khi audit fail | **OVERALL_PARTIAL**: DB provisioning/mapping, replay provisioning và recovery thuộc MT-03B; không tính PASS cho toàn CP-02 |
| **MT-CP-03** | **CONTROL_PLANE_LIFECYCLE_PR_CI_VERIFIED**: suspend `ACTIVE → SUSPENDED` và revision +1; replay không tăng lần nữa, invalid state/org bị từ chối | **END_TO_END_NOT_VERIFIED**: auth/token/HTTP/worker deny trên lifecycle chưa triển khai (MT-02/03) |
| **MT-CP-04** | **OPERATOR_SQL_BOUNDARY_PR_CI_VERIFIED**: user không có role không chạy procedure, operator chỉ có execute không thể đọc/sửa mapping; CLI JSON receipt không chứa connection secret; endpoint registry API vắng mặt | **CLIENT_SURFACE_NOT_VERIFIED**: không suy diễn cho client API/SDK tương lai |
| **MT-OPS-01** | **CONTROL_PLANE_PARTIAL**: suspend cập nhật revision và ghi audit đúng một lần; hai tenant catalog synthetic vẫn nguyên vẹn | **NOT_VERIFIED**: chưa thử/triển khai deny API/worker ngay sau suspend |
| **MT-AUTH-01..08, MT-DB-01..06, MT-ACL-01..05, MT-DATA-01..04, MT-SDK-01..02, MT-OPS-02..04** | **NOT_VERIFIED** đối với multi-tenant | Không được kế thừa PASS từ test baseline một tenant, synthetic DB hay Control Plane-only checks |

**Giới hạn evidence:** CI test là SQL Server thật của Control Plane, có hai catalog tenant synthetic để chứng minh **không bị thay đổi**; không có tenant DB routing, token-bound auth hoặc Warehouse A/B API proof. PR có artifacts `sapi-bootstrap` và `sapi-host`, nhưng raw XML/archive bên trong **chưa kiểm tra độc lập** trong closeout. Một case `RefreshLifecycleTests.RestoredSnapshotRequiresOfflineInvalidationBeforeReopeningTraffic` được explicit skip, không tính PASS.

## Evidence tối thiểu

Mỗi test quan trọng cần tenant key A/B, `DB_NAME()` hoặc catalog ID oracle, subject/client, request ID, SQL transaction outcome, chứng cứ quyền/status, status HTTP và source SHA. Không ghi raw bearer/refresh token/password hoặc secret. Test thiếu SQL thực, chưa chạy trên final HEAD hoặc skip không phải PASS.

Không sửa baseline source receipts `docs/evidence/SAPI-*`: các bằng chứng đó chỉ áp dụng một tenant.
