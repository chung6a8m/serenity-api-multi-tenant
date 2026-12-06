# Chặng 3 — Kiểm chứng lỗi trên staging SQL Server A/B

Các lượt lỗi chạy trên bản Release của `d770c744df6a180e9fa3442a02c6f71deabe4a0a`, cùng artifact của [chặng 1](../production-stage1/closeout.md). Phạm vi là managed host trên laptop, proxy HTTPS loopback, một Control Plane và hai catalog SQL Server Developer 2017 A/B. Kết quả MT-DATA-03 sau bản sửa dùng SHA riêng trong [biên bản hàng rào Warehouse](../production-stage3-warehouse-fence/closeout.md).

| Case | Kết quả | Đối soát HTTP/SQL |
| --- | --- | --- |
| MT-AUTH-05 | LOCAL_VERIFIED | Web và native có HTTP 200 từ upstream sau commit, proxy chuyển 0 byte xuống client. SQL ghi generation tăng đúng một lần, cùng tenant. Replay web bị từ chối, phiên A cũ trả 401, B vẫn trả 200. Native xóa vault và tạo family mới qua PKCE sau restart. |
| MT-DB-02 | LOCAL_VERIFIED | SQL xác nhận Control Plane `OFFLINE`. Cả A và B trả 502 qua proxy. Ngay sau `SET ONLINE` hai phía trả 503. Sau restart host để làm mới pool, A/B trả đúng marker riêng. Số Warehouse và audit giữ nguyên. |
| MT-DB-03 | LOCAL_VERIFIED | SQL xác nhận riêng catalog B `OFFLINE`. HTTP B trả 502 qua proxy và A vẫn trả 200 với marker đúng. B trả 503 ngay sau `SET ONLINE`. Sau restart host, hai catalog trả đúng marker và không có chênh lệch số dòng hoặc audit. |
| MT-DATA-03 | FAILED ở baseline. LOCAL_VERIFIED sau bản sửa. | Lượt baseline cho thấy thu hồi commit trước, nhưng Warehouse A vẫn trả 200 và tạo một dòng dữ liệu cùng một audit. Bản sửa hàng rào bền vững trả 503 và rollback cả hai trong ca tương ứng. Sau khi thu hồi thành công, A trả 403 và B trả 200. [Chi tiết và SHA bản sửa](../production-stage3-warehouse-fence/closeout.md) |

Hai test SQL bổ trợ ở baseline đạt cho thứ tự thu hồi khi phiên Control Plane còn sống và rollback khi audit lỗi. Staging đích còn cần kiểm tra lại qua đường ingress, phiên bản SQL Server và tài khoản dự kiến dùng.

## Receipt lưu trên laptop

Thư mục `artifacts/production-readiness/stage3-d770c74/` chứa log và harness. Bảng ghi hash của các receipt đã đối soát.

| Tệp | SHA-256 |
| --- | --- |
| `auth-attempt1.txt` | `6CFE673A15BF18D0D501F453E1A9CC15A3BEC42065BB102FEF5766E319416AB8` |
| `db-attempt2.txt` | `60B7646CD57BB46D7BBEDB96170B5B7F2CA2547D2269419D0018078875868A81` |
| `data-attempt1.txt` | `89283ECA7AC1E08982D09AF31A97C7C0B3CEC09CD7A49604F570CE030653131C` |
| `warehouse-regression.txt` | `3678F85BF07FB03BDE2993EA11C5549F286169ECBF424589ACE46F96BCFB33D7` |

[Hồ sơ GO/NO-GO và đối chiếu các điều kiện mở production](../production-stage5/closeout.md)
