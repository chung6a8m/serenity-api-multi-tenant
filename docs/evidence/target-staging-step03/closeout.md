# Staging đích — Bước 3: Cảnh báo và tải đại diện

**Bước 3 trên staging đích: BLOCKED. Production: NO-GO.** Tiền kiểm lúc 23:40 ngày 2026-12-06 (Asia/Bangkok) từ `main` `6accc7489b0d6ed0cfe2b1b1b9cc1e79e4ee86fc`, sau PR #20. Chưa mở traffic production.

## Kết quả tiền kiểm

- Đối chiếu 140/140 tệp publish của bước 2 với package manifest SHA-256 `1476572A76E9EDD9B6716CE2B6C2413907FFC07D5ACB473F3ED099F30593A859`. Bản Release laptop được build từ `31e08e20bd5635bc00e6d28cf4ed943eff2869ed`. `git diff --name-only 31e08e2 main` trả hai tệp Markdown. Chưa có bản triển khai và hash cấu hình của staging đích. [Receipt bước 2](../target-staging-step02/closeout.md)
- Truy vấn GitHub trả danh sách environment, tên repository variable và tên repository secret trống. Khảo sát tên biến phiên PowerShell cũng không tìm thấy cấu hình staging hoặc alert. Kết quả chỉ áp dụng cho các nguồn đã kiểm tra. Chưa có endpoint staging và SQL, quyền truy cập, collector/rule/router, route staging, kênh nhận, người ACK hoặc mục tiêu thời gian phát hiện/ACK.
- Đối chiếu hash log và bộ nhận của chặng 5 với biên bản đã chốt. Bộ nhận `laptop-operator-sink` ghi 10 sự kiện, gồm một `firing` và một `resolved` cho từng nhóm routing/SQL, auth/revocation, provisioning, backup và audit. Đây là bằng chứng lịch sử của bộ nhận thử trên laptop. Warehouse fence pending không có trong năm rule đó. [Bằng chứng chặng 5](../production-stage5/closeout.md#cảnh-báo-và-thao-tác-vận-hành) · [Runbook hàng rào](../../multitenancy/warehouse-write-fence.md)

## Các kiểm chứng còn BLOCKED

| Hạng mục | Điều kiện để chạy trên staging đích | Receipt cần thu |
| --- | --- | --- |
| Kênh cảnh báo thật | Staging A/B có quyền vận hành fixture. Cấu hình collector, rule, router và route có nhãn staging. Chủ dự án chọn kênh/người nhận, nơi ghi ACK, mục tiêu phát hiện/ACK và đầu mối escalation. | Với từng rule routing/SQL, backlog auth/revocation, provisioning, backup, audit và Warehouse fence pending, nối mã sự kiện UTC qua rule/router đến mã delivery trên kênh thật. Ghi ACK của operator, thời điểm phục hồi, trạng thái resolved và so thời gian với mục tiêu. Với fence, đối soát số lượng/tuổi hàng rào và audit theo runbook. |
| Đóng và mở lại ingress staging | Có ingress staging, quyền đổi trạng thái route và probe độc lập. | Sau khi đóng, probe xác nhận request bị chặn và bộ đếm cho thấy 0 request được forward trong cửa sổ đo. Sau xử lý, ghi private readiness, đối soát dữ liệu/quyền A/B, rồi xác nhận mở lại staging. |
| Tải đại diện | Có dữ liệu đại diện A/B, profile request, mức peak/soak và ngân sách đã chốt tại bước 0. | Báo cáo tải tăng dần, peak và soak, gồm p50/p95/p99, throughput, lỗi/timeout, pool, deadlock, backlog revoke/fence và tài nguyên SQL/host. Tách pha chèn lỗi và đối soát ghi thành công, audit và marker A/B. |

Chưa kích hoạt sự cố hoặc gửi cảnh báo qua kênh thật. Chưa có event/delivery ID, ACK hay resolved từ staging đích. Chủ dự án cần chỉ định route thử và người nhận, cấp quyền staging/SQL, rồi chốt mục tiêu và dữ liệu thử để solo operator chạy tuần tự. [Kế hoạch bước 3](../../superpowers/plans/2026-12-06-target-staging-verification.md#3-cảnh-báo-thật-và-tải-đại-diện) · [Runbook vận hành](../../operations/deployment-and-upgrades.md)

## Receipt tiền kiểm

Receipt đã lọc nằm dưới `artifacts/production-readiness/target-staging-step03-6accc74/preflight.json` trên laptop, SHA-256 `148DED0FC8436E97F5BF8B4E22F5A883A63CE395E784530BB44FE9D985B9C764`. Bản [receipt tiền kiểm](preflight.json) dùng UTF-8/LF, SHA-256 `ECFF85B5BAC889EA10E094CC6E988672573830CD0B052C0D6CAABD1C908E6C86`. Chỉ ghi metadata, hash, nhóm và trạng thái sự kiện. Không đọc giá trị secret.

```powershell
git rev-parse main origin/main HEAD
git diff --name-only 31e08e2 main
gh api repos/chung6a8m/serenity-api-multi-tenant/environments --jq '.environments | map(.name)'
gh variable list --json name --jq '.[].name'
gh secret list --json name --jq '.[].name'
Get-ChildItem Env: |
    Where-Object Name -Match 'STAGING|ALERT|GRAFANA|PROMETHEUS|WEBHOOK|PAGERDUTY|SMTP|TEAMS|SLACK|OTEL' |
    Select-Object -ExpandProperty Name
```

Dùng `Get-FileHash` so từng tệp publish với manifest và hai receipt chặng 5 với hash đã công bố. Dùng `ConvertFrom-Json` và `Group-Object rule` để đếm trạng thái trong `receiver-attempt1.jsonl`. [Chính sách evidence](../../verification/evidence-policy.md) · [Điều kiện mở production](../../multitenancy/production-readiness.md)
