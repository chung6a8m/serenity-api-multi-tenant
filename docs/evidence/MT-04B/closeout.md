# MT-04B — Cache quyền tenant, grants và audit

**LOCAL_VERIFIED** tại source `c1987ced626e462780a0386414f1de5a17561995`, 2026-12-06
(Asia/Bangkok), Windows, .NET SDK 10.0.404, SQL Server Developer 2017 14.0.2150.2.
Các lệnh chạy với `SAPI_SQL_TEST_CONNECTION` dùng Windows Authentication
đến SQL local. Kết quả dưới đây xuất phát từ một Control Plane và các
catalog tenant SQL tổng hợp, có cặp dữ liệu A/B trùng ID.

| Kiểm tra | Kết quả và log local dưới `artifacts/multitenancy/` |
| --- | --- |
| `dotnet build SerenityApi.slnx --artifacts-path artifacts/multitenancy/verified -p:RestoreLockedMode=true` | **0 warning, 0 error** · `final-build.txt` |
| `dotnet test --project tests/SerenityApi.IntegrationTests/SerenityApi.IntegrationTests.csproj --artifacts-path artifacts/multitenancy/verified --no-restore --no-build` | **327 pass, 0 fail, 1 skip** · `final-integration.txt` |
| `dotnet test --project tests/SerenityApi.SdkTests/SerenityApi.SdkTests.csproj --artifacts-path artifacts/multitenancy/verified --no-restore --no-build` | **35 pass, 0 fail, 0 skip** · `final-sdk.txt` |
| `dotnet test --project tests/SerenityApi.IntegrationTests/SerenityApi.IntegrationTests.csproj --artifacts-path artifacts/multitenancy/verified --no-restore --no-build -- --filter-class 'SerenityApi.IntegrationTests.TenantAclTests' --filter-class 'SerenityApi.IntegrationTests.TenantTokenTests'` | **5 pass, 0 fail, 0 skip** · `final-tenant-auth-acl.txt` |

SHA-256 của `final-integration.txt` là
`083B4315716EE79D5DE1A7B15726CD3613D45F6E4EE2A1D771C97C5DA39C1EFF`.
Test bị skip rõ ràng là
`RefreshLifecycleTests.RestoredSnapshotRequiresOfflineInvalidationBeforeReopeningTraffic`.
Source và test tree tại stack HEAD `8f654cd72f31d17e108f54dc02a403cb90969f42`
khớp commit đã build và chạy test.

## Các tình huống đã chạy

- Cùng subject ở A/B truy cập lần lượt bằng token tenant riêng. Cache đã
  làm nóng phản ánh grant và revoke của role ngay sau commit, direct deny
  ưu tiên hơn role, và B giữ quyền khi A thay đổi. Lookup và reference A
  chỉ trả role A. Reference A gửi cho B trả danh mục của B. Permission
  tree áp dụng grant tier và scope của caller.
- Hai mutation cùng revision chờ khóa SQL do test giữ. Chỉ một mutation
  commit và mutation còn lại nhận HTTP 409. Thu hồi session sau khi request
  bắt đầu chờ khóa làm mutation đó nhận HTTP 401. Cùng cookie vẫn tiếp tục
  consent cho B. Audit lưu actor, client, tenant, revision và thay đổi
  đã commit. Khi thiếu trigger cập nhật version, readiness trả 503 và
  phép ghi bị rollback.
- Managed client phải có registration đang hoạt động và tenant grant.
  Disable/re-enable client làm bearer cũ mất hiệu lực. Refresh khi client
  disabled nhận HTTP 401 với `invalid_client`.

## Sử dụng

Tenant administration ở `/api/v1/TenantAdministration`. Caller cần scope
`administration.read`; phép ghi cần thêm `administration.write`. Người
vận hành cấp direct permission `TenantAdministration:Manage` cho active
membership đầu tiên tại Control Plane. Tenant admins được ủy quyền các
Warehouse permission hiện do chính họ giữ. Các đường ghi role, assignment
và từng grant nhận `ExpectedRevision` từ response cùng tenant. Grant role
nhận `Grant` hoặc `Remove`. Grant cho member nhận thêm `Deny`.

Cache quyền dùng tenant ID, subject ID, revision của tổ chức, tenant và
membership, cùng epoch ACL hiện tại đọc từ SQL. Row mutation, revision
và audit commit trong cùng giao dịch. Bulk SQL vận hành phải giữ các
trigger revision hoạt động.

Warehouse HTTP và hợp đồng OpenAPI/SDK tenant thuộc MT-05/06. Kiểm chứng
SDK trên đây là hồi quy baseline. Restore/cutover dữ liệu thật và CI
tiếp tục theo MT-07/08.
