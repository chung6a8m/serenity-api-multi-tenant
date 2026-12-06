# MT-01B closeout — Control Plane tenant registry operations

**Date:** 2026-12-06  
**Repository:** [chung6a8m/serenity-api-multi-tenant](https://github.com/chung6a8m/serenity-api-multi-tenant)  
**Status:** **MERGED / PR_CI_VERIFIED / MAIN_CI_PENDING** (do not mark MAIN_CI_VERIFIED until exact post-merge run succeeds)

## Delivery / provenance

- [PR #3 — MT-01B](https://github.com/chung6a8m/serenity-api-multi-tenant/pull/3) merged 2026-12-06 08:47:43 UTC. Final implementation HEAD `3ef42dcc061091b33eb570491b9883255b19ae74`; main merge commit `abe3a063b0e5a6e1c6a20d7091ba011e953b3108`.
- [Compare implementation HEAD to merge commit](https://github.com/chung6a8m/serenity-api-multi-tenant/compare/3ef42dcc061091b33eb570491b9883255b19ae74...abe3a063b0e5a6e1c6a20d7091ba011e953b3108): **0 changed files**, ahead by one merge commit. Thus no post-review source delta was introduced by the merge.
- Source: SQL migration `20261206150000` on Control Plane (not tenant DB): `platform.TenantRegistryAudit`, SQL function/check constraint `platform.AreTenantLabelsValid` + `CK_PlatformTenants_RegistryLabels`, `platform.ApplyTenantRegistryCommand` and `TenantRegistryOperator` role. CLI `--tenant-registry` uses a **dedicated** `TenantRegistryOperator` connection; ordinary HTTP host does not receive the role.
- **Create**: active Organization only, creates tenant `PENDING`, security revision `1`, no DB mapping or tenant API. **Suspend**: `ACTIVE → SUSPENDED`, revision +1 exactly once. Re-suspend already suspended returns `Changed=false` without raising revision. Wrong Organization/lifecycle fails closed.
- Durable idempotency: `(OrganizationId, OperationId)` and request hash; same-payload replay returns original receipt even after state drift; changed payload/command returns conflict. Registry state mutation and audit commit atomically, rollback together on failure. Operator output exposes command metadata, not connection string, ConnectionKey or secrets.
- Label validation enforced at SQL boundary (procedure and table), including invalid ASCII code grammar, leading/trailing hyphens, controls/whitespace-only display names; Unicode display names accepted. Upgrade from MT-01A with invalid data rejects migration without rewrite. `Down` intentionally non-destructive/prohibited.

## Verification / receipts

| Gate | Evidence | Result |
| --- | --- | --- |
| Independent review | [Finding P2](https://github.com/chung6a8m/serenity-api-multi-tenant/pull/3#discussion_r4815898958) on registry label input, [round-2 reply](https://github.com/chung6a8m/serenity-api-multi-tenant/pull/3#discussion_r4815944070) and resolved thread | **FIXED / REVIEWED** |
| Local SQL Server Developer 2017 | Windows 11, SQL Server 14.0.2150.2; `dotnet test --project tests/SerenityApi.IntegrationTests/SerenityApi.IntegrationTests.csproj -- --filter-class 'SerenityApi.IntegrationTests.Tenant*'` | **10 PASS**, from PR evidence; additionally targeted bootstrap XML 11 PASS |
| Local full SQL tests | `dotnet test --project tests/SerenityApi.IntegrationTests/SerenityApi.IntegrationTests.csproj --no-build` | **318 PASS / 1 explicit SKIP / 0 FAIL** per PR evidence |
| Final-HEAD PR CI | [Run #47628786129](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47628786129), head `3ef42dcc`, bootstrap job success | **PR_CI_VERIFIED**; SQL **318 PASS / 1 SKIP / 0 FAIL** |
| CI artifacts | [`sapi-bootstrap`](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47628786129/artifacts/15979380390), [`sapi-host`](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47628786129/artifacts/15978657417) | **PRESENT**, raw contents **NOT_INDEPENDENTLY_INSPECTED**; 14-day PR retention |
| Post-merge main CI | [Run #47629716783](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47629716783), expected commit `abe3a063` | **IN_PROGRESS at documentation snapshot / MAIN_CI_PENDING** |

Explicit skip: `RefreshLifecycleTests.RestoredSnapshotRequiresOfflineInvalidationBeforeReopeningTraffic` — **not** PASS. Synthetic two-tenant SQL catalog test confirms catalogs remain unchanged, but it does **not** prove active tenant routing, tenant authorization or data-plane isolation. No unmanaged production tenant DB migration/rollout is certified by this increment.

## Acceptance boundary

- **MT-CP-01**: Control Plane registry create verified, **OVERALL_PARTIAL**.
- **MT-CP-02**: registry idempotency + rollback verified, **OVERALL_PARTIAL** until MT-03B DB provisioning/mapping/recovery.
- **MT-CP-03**: lifecycle mutation and revision verified, **END_TO_END_NOT_VERIFIED** for auth/worker/API denial (MT-02/03).
- **MT-CP-04**: operator-role isolation and CLI metadata verified, **CLIENT_SURFACE_NOT_VERIFIED** for future endpoints/SDKs.
- **MT-OPS-01**: registry suspend/audit sub-scope verified, **OVERALL_NOT_VERIFIED** until live API/worker immediately reject tenant.
- **MT-AUTH / MT-DB / MT-ACL / MT-DATA / MT-SDK / MT-OPS-02..04**: **NOT_VERIFIED**. No claim of multi-tenant-safe product state.

## Handoff / closure gate

- **Next code PR: MT-02A**, base from updated `main`: select active tenant using authenticated subject + **active** membership; study existing Serenity `UserRow`/role coupling, fail-closed tenant context on missing/forged/inactive membership, and avoid tenant data-plane routing until MT-03. Preserve operator/system vs tenant admin privilege boundary.
- **Outstanding evidence:** verify [post-merge main CI #47629716783](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47629716783) SUCCESS at exact merge commit; only then update this closeout and roadmap to **CLOSED / MAIN_CI_VERIFIED**. If failed, keep closeout gated and remediate on separate PR.
- Later MT-02B enforces tenant-bound token family/revision and `/me`; MT-03A/B establish no-fallback DB routing/provisioning. Do not relabel Control Plane lifecycle tests as end-to-end authorization tests.

Related: [Registry operations](../../multitenancy/registry-operations.md) · [Roadmap](../../multitenancy/roadmap.md) · [Acceptance](../../multitenancy/acceptance.md) · [MT-01A closeout](../MT-01A/closeout.md).
