# MT-03A — Ranh giới migration và routing SQL

**LOCAL_VERIFIED** tại `de7443a9521160539a860e15d87d6df25aa28e3a`, 2026-12-06
(Asia/Bangkok), Windows, .NET SDK 10.0.404, SQL Server Developer 2017 14.0.2150.2.
Chạy `dotnet test --project tests/SerenityApi.IntegrationTests/SerenityApi.IntegrationTests.csproj --no-restore -- --filter-class 'SerenityApi.IntegrationTests.Tenant*'`
với `SAPI_SQL_TEST_CONNECTION` dùng Windows Authentication đến SQL local.
Kết quả **15 pass, 0 fail, 0 skip**. Log `artifacts/multitenancy/mt-03a-sql.txt`,
SHA-256 `5CC494F2A0F26D6E413B1EFAB550C27DD5264169E56EA14C05052853674BB9D9`.

- Control Plane mới giữ Users và OpenIddict, tenant migration tạo Warehouse
  với catalog identity và lịch sử version riêng. Hai catalog A/B cùng
  instance lưu cùng Warehouse ID/code và trả tên khác nhau đúng ngữ cảnh.
- Thiếu context, thiếu mapping, map A sang B hoặc Control Plane đều bị từ
  chối. Trong lúc B offline, mở B thất bại còn A tiếp tục trả dữ liệu A.
- Tenant resolver do ứng dụng sở hữu, đọc feature gắn sau bearer validation
  và mở kết nối theo `MultiTenancy:Databases:<ConnectionKey>` do server cấu
  hình. Caller sở hữu kết nối đã mở. Các API Warehouse vẫn đóng ở chế độ
  tenant. Hồi quy HTTP Warehouse và background routing là phạm vi sau.

MT-DB-01/02/03/04 và phần tách authority của MT-DB-05 có bằng chứng cho
các đường đã chạy. Mọi thay đổi SQL thực hiện trên database tổng hợp.
