# serenity-api-multi-tenant

Web API nhiều tenant trên **ASP.NET Core 10, Serenity 10.12.0, SQL Server và OpenIddict**, phát triển từ baseline `chung6a8m/serenity-api`. Repo này là **dự án độc lập**; repo nguồn không bị sửa.

## Tình trạng dự án

- **MT-00 / Baseline:** đã nhập chính xác 412 tệp từ `serenity-api@288a1c714e9f9d206705ef6227654c017e6a33fd`; cây Git khớp SHA `49b9f37384669197bf5bc5b3861ba60f23ef8cb7`.
- **Nghiệm thu MT-00–MT-08:** đã chốt phạm vi local. MT-08 có bằng chứng **LOCAL_VERIFIED** trên hai tenant SQL Server, gồm web/native và hồi quy baseline. Production ở trạng thái **NO-GO**. Xem [biên bản nghiệm thu và điều kiện mở production](docs/multitenancy/production-readiness.md).
- **Kiến trúc đích:** một host, một **Control Plane database** quản lý System → Organizations → Tenants, **mỗi tenant một SQL Server database** riêng cho nghiệp vụ. Tenant resolution, membership, permissions và database routing phải do server xác nhận.
- **Định hướng tái sử dụng:** giữ Serenity/Serene Rows, CRUD, quyền, OpenIddict, contract và SDK; ưu tiên **0 patch Serenity core**.

## Tài liệu điều khiển dự án

| Tài liệu | Mục đích |
| --- | --- |
| [ADR-007 — Tenant-per-database](docs/decisions/ADR-007-tenant-per-database.md) | Topology, security invariants, quyết định và điểm còn phải chứng minh |
| [Kiến trúc và flow](docs/multitenancy/architecture.md) | Phân chia Control Plane/Tenant DB, đăng nhập, request, revoke, migration |
| [Roadmap MT-00–MT-08](docs/multitenancy/roadmap.md) | Increment, dependency, ranh giới PR, điều kiện nghiệm thu |
| [Bàn giao kiểm chứng MT-08](docs/multitenancy/verification-handoff.md) | Lệnh tái lập, provenance và gate web/native/SQL |
| [Acceptance matrix](docs/multitenancy/acceptance.md) | Test âm tính A/B, SQL thực, auth/roles/CRUD/lookup/cache/SDK/ops |
| [Chốt nghiệm thu và điều kiện mở production](docs/multitenancy/production-readiness.md) | Bằng chứng MT-00–MT-08, ca còn thiếu và quyết định phát hành |
| [Impact inventory](docs/multitenancy/impact-inventory.md) | Các điểm tích hợp đang đơn tenant phải cập nhật |
| [Provenance](docs/multitenancy/baseline-provenance.md) | Snapshot nguồn, hash, license và phương án đối chiếu |

## Sử dụng baseline

Tại MT-00, ứng dụng tiếp tục chạy theo hợp đồng của repo nguồn: xem [hướng dẫn bootstrap](docs/operations/bootstrap.md), [authentication lifecycle](docs/security/authentication-lifecycle.md) và [API contract](docs/contracts/api-contract.md). Các tài liệu `docs/evidence/SAPI-*` và ADR-001–006 là **chứng cứ lịch sử của repo nguồn**, không phải kết quả kiểm chứng đa tenant.

Bật chế độ tenant bằng `MultiTenancy:Enabled=true` trên Control Plane đã migrate. Xem [cấu hình provisioning](docs/evidence/MT-03B/closeout.md), [cấp quyền tenant](docs/evidence/MT-04B/closeout.md), [upgrade catalog Warehouse](docs/evidence/MT-05B/closeout.md), [hợp đồng tenant](docs/contracts/tenant-v1.md) và [quy trình vòng đời tenant](docs/multitenancy/tenant-lifecycle.md). Việc chuyển dữ liệu legacy cần inventory, backup, diễn tập restore và cutover riêng.

Repo nguồn (snapshot): https://github.com/chung6a8m/serenity-api/tree/288a1c714e9f9d206705ef6227654c017e6a33fd

Phần source/notice của Serenity/Serene giữ nguyên giấy phép tương ứng; repo ứng dụng không mặc định có license riêng hoặc license của thành phần Pro.
