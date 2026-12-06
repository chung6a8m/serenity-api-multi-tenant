# Staging đích — Bước 2, ingress và xác thực client

**LOCAL_VERIFIED trên laptop** ngày 2026-12-06 theo giờ Asia/Bangkok. **Staging đích còn BLOCKED. Production vẫn NO-GO.** Build Release từ `main` tại `31e08e20bd5635bc00e6d28cf4ed943eff2869ed`. Ba lượt độc lập dùng managed host qua HTTPS loopback, proof mode tắt, một Control Plane và hai catalog A/B trên SQL Server Developer 2017 `14.0.2150.2`, cùng SQL login runtime tách biệt. Môi trường Windows, SDK .NET `10.0.404`, Node.js `26.13.1`, Chrome `158.0.8127.108`. Native probe dùng build laptop đã xác minh từ chặng 1. Source trong `clients/` khớp với source lúc build probe.

## Ingress, TLS và giới hạn đăng nhập

| Kiểm tra | Kết quả quan sát |
| --- | --- |
| TLS, issuer và lệch thời gian | Client xác minh TLSv1.3 với chứng chỉ localhost được tin cậy, SAN có DNS localhost, issuer và endpoints OIDC khớp đúng HTTPS origin qua proxy. Mẫu local cho lệch SQL 9 ms và HTTP Date 983 ms so với đồng hồ client. |
| Proxy và host | Readiness qua ingress 200. Host sai trả 400 và proxy chuyển 0 request lên backend. Sáu ca gọi backend trực tiếp hoặc dùng metadata peer/hop/proto/host không hợp lệ đều trả 400. Metadata chuyển tiếp do client gửi bị loại ở proxy. |
| CORS, callback và cookie | CORS preflight origin hợp lệ trả 204 có `Access-Control-Allow-Origin`. Origin sai trả 204 thiếu header cho phép. Callback web/native ngoài đăng ký đều trả 400, không chuyển hướng. Cookie đăng nhập có Secure/HttpOnly, cookie đơn lẻ vào bearer API trả 401. Refresh bằng client sai trả 400 `invalid_grant`. |
| Quota theo nguồn và account | Qua proxy thực với hai nguồn TCP loopback độc lập, request nguồn thứ 300 thành công, thứ 301 trả 401. Metadata giả không thay đổi nguồn hiệu lực và nguồn kia vẫn đăng nhập được. Sau 50 lần sai cho cùng account, mật khẩu đúng của account đó từ nguồn kia vẫn bị trả 401, account đối chứng trả 200. Thiếu antiforgery trả 400. Restart host đưa cả hai ca quota về 200. Lượt này kiểm chứng khôi phục qua restart, cửa sổ 30 phút tự hết hạn chưa được đo. |

## Web/native trên hai tenant SQL Server A/B

- Web chạy PKCE, đổi A/B, refresh, tra cứu vai trò, kiểm cache, draft và revoke. SQL seed cùng Warehouse ID/Code với marker khác. HTTP đọc ID chỉ có ở catalog kia trả 404, version khác catalog trả 409, hai update cùng version trả 200/409. Đối soát SQL audit được ba commit tại A và một tại B với đúng tenant, organization, actor, client và correlation ID.
- Native chạy PKCE, đọc marker đúng mỗi tenant, refresh, đổi tenant và xử lý draft, khởi động lại client và resume phiên B qua DPAPI rồi revoke. Trong lượt lifecycle, token A cũ trả 401 khi A suspend và sau restore logic, B vẫn trả 200.

## MT-AUTH-05 — Mất ACK, replay và restart

- Web và native tenant A đều nhận sự cố sau khi SQL commit refresh. Proxy ghi upstream HTTP 200 và downstream 0 byte. SQL cho thấy mỗi family tăng generation từ 0 lên 1 đúng một lần, tenant giữ nguyên. B là đối chứng.
- Web replay refresh cũ bị từ chối, family chuyển sang revoked qua SQL. Sau restart host, access A cũ vẫn trả 401 và replay refresh cũ vẫn bị từ chối. Đăng nhập mới đọc đúng A, B giữ 200.
- Native xóa vault DPAPI khi mất ACK, rồi yêu cầu PKCE và tạo family mới khi khởi động lại client sau restart host. Đọc lại đúng A. Native không tự replay refresh cũ. Host khởi động lại với key ring staging đã lưu.

## Receipt và giới hạn

Raw receipts và harness nằm dưới `artifacts/production-readiness/target-staging-step2-31e08e2/`. Ba lượt trả exit code 0. Đã đối chiếu 140 tệp publish với package manifest. Biên bản bước 0–1 và conformance đối với SQL identities của laptop được giữ riêng. [Bước 0–1](../target-staging-step01/closeout.md)

| Tệp | SHA-256 |
| --- | --- |
| `host/package-manifest.json` | `1476572A76E9EDD9B6716CE2B6C2413907FFC07D5ACB473F3ED099F30593A859` |
| `host/publish/SerenityApi.Web.dll` | `9C294D11E7AC23E13E33E1BCE9DE3EAA93571451883887053E13E96FF4BFCA8D` |
| `web-native-ab-attempt1.txt` | `B6E38C84C9D666EB123F372A92F8B9F95D10E38C11FE12FA2A12F6B398E935AA` |
| `auth05-attempt1.txt` | `C762B7BC6221A2685459C5641BF6588D873F8FFDDAF6480EE80AC2C9E27F1C73` |
| `ingress-quota-attempt1.txt` | `D9F99E3904DCBB93B8B4DA9AC3459C70BB3519A21E6FBEF40CB565A153577983` |

Lệnh publish dùng `pwsh -NoProfile -File scripts/Publish-SapiHost.ps1 -OutputDirectory artifacts/production-readiness/target-staging-step2-31e08e2/host`. Lệnh fixture `node web-native-ab.mjs`, `node auth05.mjs auth` và `node ingress-quota.mjs ingress` được gọi từ repo root với đường dẫn fixture tương ứng dưới thư mục artifact. Dùng `SAPI_PROOF_HOST_DLL` trỏ bản publish, `SAPI_PROOF_NATIVE_DLL` trỏ probe build ở chặng 1 và `NODE_EXTRA_CA_CERTS` trỏ public cert localhost đã export trong chặng 2. Tài khoản, SQL login và DB synthetic được tạo theo từng lượt và đã dọn.

**Staging đích BLOCKED** vì còn thiếu endpoint và quyền tới ingress/SQL đích, các đăng ký web/native thật, chuỗi tin cậy TLS, cấu hình proxy/host allowlist, kho key ring/secret và mốc đồng bộ giờ của môi trường đích. Cần chạy lại trên các đầu vào thật và xác nhận quota hết hạn theo thời gian cửa sổ đã cấu hình. Production chưa mở traffic. [Kế hoạch staging đích](../../superpowers/plans/2026-12-06-target-staging-verification.md) · [Điều kiện mở production](../../multitenancy/production-readiness.md)
