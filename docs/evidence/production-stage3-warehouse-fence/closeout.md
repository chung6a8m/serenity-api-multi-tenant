# MT-DATA-03 — Warehouse và mất phiên Control Plane

**Source kiểm chứng** · `29667a74322c1a568d89c64ac1321acf2029a20b`. Commit sau source này chỉ cập nhật tài liệu và evidence.

**Kết quả LOCAL_VERIFIED trên laptop.** Phạm vi gồm một Control Plane, hai catalog SQL Server A/B, managed host chạy Release qua HTTPS loopback và proof mode tắt. A/B có cùng Warehouse ID và Code, khác marker. SQL Server Developer 2017 `14.0.2150.2`, .NET SDK `10.0.404), Node `26.13.1` và Chrome `158.0.8127.108`. Production vẫn **NO-GO**.

## Kết quả HTTP/SQL ngày 2026-12-06

Lượt đỏ tại `d770c744df6a180e9fa3442a02c6f71deabe4a0a` đóng phiên authority sau lần kiểm tra cuối. SQL xác nhận thu hồi đã commit khi request Warehouse còn đang chờ. Sau khi cho request tiếp tục, HTTP trả 200 và A có một bản ghi Warehouse cùng một dòng audit.

Lượt xanh dùng bản Release có điểm dừng chỉ cho diễn tập. Điểm dừng đóng đúng kết nối authority của request, sau lần kiểm tra cuối và trước commit tenant. Kết quả giữ nguyên SQL Server, topology và điều kiện đối chiếu của lượt đỏ.

| Quan sát | Kết quả |
| --- | --- |
| Đóng kết nối authority | `2026-12-06T14:40:38.2773541Z` |
| Thu hồi lần đầu trong lúc hàng rào còn tồn tại | SQL trả `51068`. Hàng rào và grant hiện tại đều còn đúng một dòng trước khi request tiếp tục. |
| Request Warehouse tiếp tục | HTTP **503**. A có **0** Warehouse và **0** audit từ thao tác. SQL xác nhận hàng rào được giải phóng sau rollback. |
| Thu hồi lại sau khi xác nhận kết quả | SQL commit thu hồi. Request Warehouse A tiếp theo trả **403** và không ghi thêm. |
| Tenant B | HTTP **200** với marker B trong lúc lỗi. SQL không có Warehouse hoặc audit phát sinh từ phép thử. |

Lượt riêng dùng bản Release không có điểm dừng đã qua hồi quy PKCE web/native, mất ACK sau refresh commit, replay và restart host. Tám integration tests SQL đích đạt, 0 lỗi, 0 bỏ qua. Các test kiểm tra ghi đồng thời, rollback cùng audit, thứ tự thu hồi khi phiên còn sống, phạm vi hàng rào A/B và guard offline khi còn hàng rào pending.

## Receipt

Các log và harness nằm dưới `artifacts/production-readiness/mt-data-03-fix/` trên laptop. Lượt đỏ ở `artifacts/production-readiness/stage3-d770c74/data-attempt1.txt`. Bằng chứng ghi status, trạng thái SQL, marker và thời điểm, không chứa bearer, cookie hay private key.

| Receipt | SHA-256 |
| --- | --- |
| `data-fixed-attempt2.txt` | `C5C77F312BBBBEA3D680DF7C9AB8B20058917C576006CCF8E2567B3DFDBB4FBC` |
| `auth-regression.txt` | `B4F9DE46DCE1C66358215CF2AAA032CEA7486B4A721C819408D7DA02E9E788B3` |
| `final-targeted-sql.txt` | `8AD6FEDDA0ED8DC5A687A8241A91EC69175B14FD6FB0D2D16FA9B540696826F3` |
| `candidate-host/SerenityApi.Web.dll` | `8EBC60BC7ECAD58BFC8A668E7FB9F38120130805577D0CD87B010CA23038B2EF` |
| `instrumented-host/SerenityApi.Web.dll` | `FECF5D62A172D400A5C6272FDA6A0A82004264E6ACE676C4FBF1A74E61481EED` |

Lượt SQL đích dùng Windows Authentication trên SQL Server local. Runner xUnit được gọi với `-explicit on -method '*TenantWarehouseTests*' -method '*BootstrapTests.CleanHostStartsWithSyntheticDatabase' -method '*RestoredSnapshotRequiresOfflineInvalidationBeforeReopeningTraffic'` để bao gồm kiểm tra restore. `managed-stage3.mjs data` là lượt có chèn lỗi, còn `managed-stage3.mjs auth` dùng đúng bản candidate không instrument.

[Quy trình xử lý và phục hồi hàng rào](../../multitenancy/warehouse-write-fence.md) · [Điều kiện mở production](../../multitenancy/production-readiness.md)
