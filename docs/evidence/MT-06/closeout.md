# MT-06 — OpenAPI và SDK theo tenant

**LOCAL_VERIFIED** tại `8d4936a6d6b2160a629c6dded50b9d71fbf44dff` ngày 2026-12-06, Asia/Bangkok. Base `main` là `2bb63db3f58fc505b3f8e09d701e3207f91ee4df`. Chạy trên Windows với .NET SDK 10.0.404, runtime 10.0.15, Node.js 26.13.1 và SQL Server Developer 2017 14.0.2150.2 qua Windows Authentication. Hai harness dùng Control Plane và hai tenant SQL catalog tổng hợp. Warehouse ID và Code trùng, tên bản ghi phân biệt A/B, một subject là thành viên của cả hai tenant. Probe chạy trên Chrome và native .NET với vault DPAPI riêng cho test.

## OpenAPI và SDK trên SQL Server

- Host tenant xuất 26 operation tại `/openapi/tenant-v1.json`. Snapshot bằng byte với live export. Test đối chiếu JSON thực của `/me`, Warehouse Retrieve và Role Reference với schema, kiểm tra cache header và metadata kết nối không xuất hiện trong response.
- OpenAPI legacy khớp snapshot trước MT-06. Cả hai lệnh kiểm tra generator thành công. SHA-256 của legacy là `212F8868D9747F66D021C97DAB1B8750CD1E5A13146A94C8488AA938E7C66A0E`. SHA-256 của tenant là `C71BAF0D7FE74D7D103D2B42E7873D6F89BCFF063BB36B52D8BFB8C7A5D44536`.
- .NET và TypeScript từ chối token thật của tenant hoặc OAuth client khác, kể cả cùng subject. Refresh nhận nhầm credential B không cập nhật phiên A. Role cache gửi revision để server xác minh lại và bỏ kết quả sau khi phiên bị vô hiệu hóa. Test .NET kiểm tra role ID của A trả 404 tại B và kiểm tra thay đổi role của A không xuất hiện trong cache B. Test TypeScript kiểm tra cả path, query có ký tự đặc biệt và revision kiểu `bigint`.

## Web và native

- Chrome đăng nhập A, refresh, tạo bản nháp khi offline, chuyển sang B bằng authorize mới, đọc record trùng ID của B rồi refresh và thu hồi phiên. Khi tải lại, browser hiển thị màn hình đăng nhập. Test xác minh storage rỗng sau callback và hai catalog không có bản ghi từ draft A.
- Native kiểm tra record trùng ID ở A/B, dùng `tenant <uuid>` để đổi tenant, yêu cầu lưu hoặc bỏ bản nháp, xoay token ở từng tenant, thoát rồi resume B từ DPAPI. Logout thu hồi phía server và xóa refresh token trong vault B.
- Test TypeScript mô phỏng phản hồi HTTP đến sau khi clear phiên để xác minh SDK bỏ kết quả của phiên cũ. Unit test này bổ sung cho kịch bản Chrome/SQL.

## Lệnh và kết quả

Dùng `SAPI_SQL_TEST_CONNECTION` trỏ tới SQL Server local với quyền tạo database synthetic.

| Lệnh | Kết quả |
| --- | --- |
| `dotnet build --artifacts-path artifacts/mt-06/build -p:RestoreLockedMode=true` | 0 warning, 0 error |
| `dotnet test --project tests/SerenityApi.IntegrationTests --artifacts-path artifacts/mt-06/build --no-build -- --filter-class SerenityApi.IntegrationTests.TenantContractTests` | 2 pass, 0 fail, 0 skip · `tenant-contract-tests.txt` |
| `dotnet artifacts/mt-06/build/bin/SerenityApi.SdkTests/debug/SerenityApi.SdkTests.dll` | 35 pass, 0 fail · `dotnet-sdk-tests.txt` |
| `npm --prefix clients/typescript-sdk test` | 32 pass, 0 fail · `typescript-tests.txt` |
| `npm --prefix clients/web-probe test` | 4 pass, 0 fail |
| `node --test scripts/api-contract.test.mjs` | 7 pass, 0 fail |
| `node scripts/api-contract.mjs check` và `node scripts/api-contract.mjs check-tenant` | Cả hai pass |
| `node scripts/tenant-sdk-proof.mjs` | Chrome/TypeScript và native/.NET trên SQL A/B pass · `process-proof-final.txt` |
| `node scripts/contract-client-proof.mjs` | Web/native baseline pass trên Chrome 158.0.8127.108 · `legacy-process-proof.txt` |

Hồi quy SQL trên cùng build đạt **14 pass, 0 fail, 0 skip** khi chạy thêm các lớp `OpenApiContractTests`, `TenantTokenTests`, `TenantAclTests`, `TenantWarehouseTests` và `TenantProvisioningTests` cùng `TenantContractTests` bằng các cờ `--filter-class SerenityApi.IntegrationTests.<tên-lớp>`. SHA-256 của `affected-sql-tests.txt` là `359BE3D685EAC188DCF16E806FEAB2DE3B6EBE01EBB41317EC87BFC6581FDACE`.

Log cục bộ nằm dưới `artifacts/mt-06/`. SHA-256 của `tenant-contract-tests.txt` là `DA6F1C3664BA685C94AECCDAEC90ABE01BFAD1D50C366D58E230FD656CF19801`. SHA-256 của `process-proof-final.txt` là `8373890E92E8D33940311104ECA9082DB3ECD2EE7FEB52FF3C61B0CCDA598DDC`.

Evidence runtime ở profile Development với dữ liệu tổng hợp. CI, managed-host triển khai thực tế và cutover production nằm ngoài phạm vi kiểm chứng của hồ sơ này. Các lệnh export và hướng dẫn probe nằm trong [hợp đồng tenant v1](../../contracts/tenant-v1.md).
