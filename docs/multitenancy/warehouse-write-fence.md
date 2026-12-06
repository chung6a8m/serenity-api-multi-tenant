# Hàng rào ghi Warehouse và phục hồi

Warehouse giữ một hàng rào bền vững trong `platform.WarehouseWriteFences` của Control Plane trước khi bắt đầu kiểm tra ACL trong transaction. SQL bảo vệ các thay đổi có thể thu hồi quyền đang được dùng, gồm trạng thái organization/tenant, membership, ACL, account, client và token family. Catalog tenant vẫn commit dữ liệu Warehouse và audit trong một transaction riêng. Các kết nối vẫn có thể trỏ đến SQL instances khác nhau.

Triển khai cả migration Control Plane FluentMigrator `20261206231000` và migration auth EF `20261206231000_WarehouseCredentialFence` qua `--migrate`. Cấp danh tính ứng dụng quyền INSERT/DELETE trên bảng hàng rào cùng quyền runtime hiện hành. Giữ quyền DDL và thay đổi trigger ở danh tính vận hành. Đối chiếu quyền trên staging trước khi mở ghi. [Triển khai và nâng cấp](../operations/deployment-and-upgrades.md)

## Khi thu hồi xung đột

- Khi session bình thường, khóa quyền trong Control Plane giữ thứ tự giữa hai thao tác. Commit Warehouse xong mới giải phóng hàng rào và các khóa.
- Khi session mất nhưng hàng rào còn, SQL từ chối giao dịch thu hồi xung đột với mã 51068. Thao tác thu hồi chưa có hiệu lực. Sau khi kiểm tra kết quả request và xác nhận hàng rào đã được giải phóng, operator có thể chủ động thực hiện lại thu hồi. Không tự động gửi lại mutation có kết quả chưa rõ.
- Khi host biết session authority đã mất trước lúc bắt đầu commit, request trả lỗi và bỏ transaction Warehouse. Khi mất kết nối đúng lúc có thể đã commit, host giữ hàng rào để đối soát. HTTP lỗi sau một lần gửi ghi cần được so với audit SQL trước khi chạy lại.
- Hàng rào không tự hết hạn. Bên vận hành nên giám sát số hàng rào và tuổi hàng lâu nhất. Correlation ID khớp với `dbo.WarehouseMutationAudit` trong catalog đã được registry xác định.

## Đối soát offline

1. Giữ ingress đóng, dừng mọi host/worker/writer có thể còn thao tác đang ghi và xác nhận các SQL session/transaction ghi liên quan đã kết thúc. Cô lập kết nối bảo trì với đúng Control Plane và catalog tenant.
2. Ghi Fence ID, tenant, organization, người dùng, client, correlation ID và thời điểm UTC từ hàng rào. Kiểm tra identity/catalog theo registry và lấy bản lưu trạng thái phục vụ đối soát.
3. Tìm audit đã commit trong catalog theo tenant, correlation ID, actor và client. Audit cùng local transaction với Warehouse. Nếu có đúng một audit khớp, đối chiếu thao tác và trạng thái dữ liệu. Nếu audit không có và mọi writer đã dừng, ghi nhận transaction không có commit. Giữ nguyên hàng rào nếu kết quả hoặc mapping còn mơ hồ.
4. Khi đã ghi receipt xác nhận kết quả, trong Control Plane cô lập xóa đúng hàng rào theo Fence ID và Tenant ID. Xác minh số hàng bị xóa bằng một. Giải quyết yêu cầu thu hồi đang chờ, xác minh revision và thử quyền âm tính trước khi cân nhắc mở lại.
5. Nếu restore Control Plane từ backup cũ, đối chiếu cả các operation sau watermark với catalog và hồ sơ ngoài database trong khi tất cả writers còn dừng. Script vô hiệu hóa phiên dừng nếu snapshot vẫn chứa hàng rào pending. Hoàn tất đối soát và invalidation trước khi chạy lại host. [Runbook restore](../operations/sapi-04a-recovery.md)

Đây là quy trình recovery có người vận hành. Nó không cấp quyền cho một transaction mới và không phục hồi một hàng rào dựa trên tuổi của nó.
