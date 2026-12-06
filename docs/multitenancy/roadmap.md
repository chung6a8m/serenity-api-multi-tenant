# Roadmap — Serenity API Multi-Tenant

**Ngày:** 2026-12-06. **Topo:** System → Organizations → Tenants, **database-per-tenant** (ADR-007). Mỗi increment triển khai trên PR độc lập từ main mới, giữ 0 patch Serenity core khi khả thi và cập nhật acceptance/evidence. Không auto-merge khi chưa có review/gate.

**Chốt MT-00–MT-08:** đã nghiệm thu phạm vi local tại main merge PR #15. Xem [biên bản nghiệm thu và điều kiện mở production](production-readiness.md).

| ID | Mục tiêu & phạm vi chính | Phụ thuộc | Trạng thái |
| --- | --- | --- | --- |
| **MT-00** | Import **412/412 tệp** byte-identical; provenance, ADR, roadmap và acceptance | Không | **BASELINE_IMPORTED**; thiết kế kiểm chứng qua source |
| **MT-01A** | Control Plane schema: System/Organizations/Tenants/DB key, state+revision, migrations, uniqueness/FKs, synthetic seed | MT-00 | **CLOSED / MAIN_CI_VERIFIED** · [closeout](../evidence/MT-01A/closeout.md) |
| **MT-01B** | Registry service/operations: idempotent create, suspend, audit; không expose secret; không mở tenant data API | 01A | **MERGED / PR_CI_VERIFIED / MAIN_CI_PENDING** · [closeout](../evidence/MT-01B/closeout.md) · [Vận hành registry](registry-operations.md) |
| **MT-02A** | Tenant identity selection + active membership; spike ánh xạ global `UserRow`/Serene roles; fail-closed principal/context | 01B | **LOCAL_VERIFIED** · [receipt](../evidence/MT-02A/closeout.md) |
| **MT-02B** | OIDC code/PKCE, token family tenant binding, refresh/revoke/revision, `/me`, managed-client scope | 02A | **LOCAL_VERIFIED** · [receipt](../evidence/MT-02B/closeout.md) |
| **MT-03A** | `TenantConnectionResolver`, SQL connection lifetime, no-fallback; split control/tenant migrations | 02A | **LOCAL_VERIFIED** · [receipt](../evidence/MT-03A/closeout.md) |
| **MT-03B** | Idempotent provisioning+recovery cho ít nhất hai tenant DB, receipts/checkpoints, deploy safe | 03A, 01B | **LOCAL_VERIFIED** · [receipt](../evidence/MT-03B/closeout.md) |
| **MT-04A** | Tenant-aware roles/user roles/permissions và quản trị theo scope; global operator ≠ tenant admin | 02B, 03A | **LOCAL_VERIFIED** · [receipt](../evidence/MT-04A/closeout.md) |
| **MT-04B** | Permission cache, Role Lookup/Reference/Tree, grants/revoke/audit; negative tests trên SQL thật | 04A | **LOCAL_VERIFIED** · [receipt](../evidence/MT-04B/closeout.md) |
| **MT-05A** | Warehouse List/Retrieve/Lookup: kết nối DB đúng tenant, không lộ record với ID cross-tenant | 03B, 04A | **LOCAL_VERIFIED** · [receipt](../evidence/MT-05A/closeout.md) |
| **MT-05B** | Warehouse Create/Update/Delete: transaction, optimistic version, audit, permission và fault recovery | 05A | **LOCAL_VERIFIED** · [receipt](../evidence/MT-05B/closeout.md) |
| **MT-06** | OpenAPI + SDK .NET/TS + web/native probes: tenant-bound profile, switch/relogin, cache clearing, no credentials leaking | 02B, 04B, 05B | **LOCAL_VERIFIED** · [receipt](../evidence/MT-06/closeout.md) |
| **MT-07** | Lifecycle ops: suspend, retire, restore, decommission, schema drift, key rotation, audit+metrics | 03B, 06 | **LOCAL_VERIFIED** · [receipt](../evidence/MT-07/closeout.md) |
| **MT-08** | End-to-end A/B oracle, real SQL, concurrency/races, CI, provenance + docs closeout/handoff | 07 | **LOCAL_VERIFIED** · [receipt](../evidence/MT-08/closeout.md) |

## Thứ tự triển khai và giới hạn

**Tuyến control plane:** MT-01A → 01B → 02A → 02B → 04A → 04B.

**Tuyến data plane:** MT-02A → 03A → 03B → 05A → 05B.

**Chốt sản phẩm:** MT-06 → MT-07 → MT-08. Chỉ mở đa tenant khi cả hai tuyến đã đạt các gate tích hợp. Một phần status `Implemented` không được diễn giải `Secure`.

### Gate bắt buộc sau từng giai đoạn

- **01:** hai tenant trong registry có lifecycle độc lập, key do server quản lý; không kết nối data DB khi status không Active; create retry không sinh bản ghi trùng.
- **02:** user A không đổi sang tenant B bằng token/header; refresh/token family không chuyển tenant; revoke/suspend không lệ thuộc expiry; `/me` trả tenant active và đúng permissions.
- **03:** control/tenant migrations không chồng lẫn; mất tenant B DB không fallback A; service worker/host restart idempotent; không tạo FK xuyên DB.
- **04:** tenant admin không xem/sửa user, roles, grants tenant khác; super-admin global không tự có quyền data-plane; cache invalidated khi revoke.
- **05:** toàn bộ CRUD/lookup/filter/sort/exports nếu có không vượt tenant, kể cả ID trùng hoặc forged; retries/rollback và rowversion/version không bị suy yếu.
- **06:** TS/.NET/web/native login/refresh/switch và khi offline/reopen không dùng lại cache/token tenant trước. OpenAPI contract ổn định.
- **07–08:** tenant suspend, restore, decommission, migration failure và backup có raw SQL/HTTP receipts; CI proof trên **>=2 tenant databases** và final HEAD.

## Quy tắc triển khai

1. Mỗi PR ghi source HEAD, changed surfaces, acceptance ID, SQL setup, lệnh chạy, CI URL, raw receipts, giới hạn; dùng `SOURCE_REVIEWED`, `LOCAL_VERIFIED`, `CI_VERIFIED`, `NOT_VERIFIED` chính xác.
2. Không chạy migration đa tenant trên database có dữ liệu thật trước khi có inventory, backup, rehearsal restore và cutover/rollback.
3. Không thêm ngoại lệ allow-all, bypass permissions, `TenantId=0`, fallback default database hoặc automatic retry mutation khi mất ACK.
4. Khi MT-02 nghiên cứu identity, nếu lựa chọn khác hẳn Serene/registry đã định, mở ADR và giữ scope PR hẹp; tránh viết lại Identity/OpenIddict không cần thiết.
5. **Bàn giao MT-08:** dùng [lệnh kiểm chứng tích hợp](verification-handoff.md) để tái lập receipt trên source mới. Trạng thái CI và các gate triển khai thực tế theo evidence của từng môi trường.


### Closeout MT-01B — evidence boundary (2026-12-06)

PR [#3](https://github.com/chung6a8m/serenity-api-multi-tenant/pull/3) merged at `abe3a063` (implementation HEAD `3ef42dcc`). [Final-PR-HEAD CI #47628786129](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47628786129) succeeded: SQL **318 pass / 1 explicit skip / 0 fail**; finding P2 on invalid registry labels fixed and review thread resolved. [Main push CI #47629716783](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47629716783) is **PENDING** as of this closeout snapshot; do not infer MAIN_CI_VERIFIED from PR CI. MT-01B proves registry create/suspend/audit on Control Plane only. The stage-01 end-to-end gate requiring token/API deny or tenant-DB nonconnection when inactive remains **NOT_VERIFIED** (MT-02/03). See [closeout](../evidence/MT-01B/closeout.md) and [acceptance matrix](acceptance.md).
