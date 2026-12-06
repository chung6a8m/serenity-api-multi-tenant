# MT-01A closeout — Control Plane schema

**Date:** 2026-12-06
**Repository:** [chung6a8m/serenity-api-multi-tenant](https://github.com/chung6a8m/serenity-api-multi-tenant)
**Status:** **CLOSED / MAIN_CI_VERIFIED**

## Delivery and provenance

- PR [#1 — MT-01A Control Plane SQL schema](https://github.com/chung6a8m/serenity-api-multi-tenant/pull/1) **MERGED** on 2026-12-06 at 07:50:41 UTC.
- Final implementation HEAD: `4f5925b9b7aac51a0f66194427a3e15c58f51380`; merge commit on `main`: `fffab2f8fccd2c34ef760589a53eac41733f1cc8`.
- The merge's tree SHA matches the final implementation PR HEAD tree (`9f65acd23d2b302ebd60b964f0967572d1aad7cc`); no post-review code changes were added by the merge.
- Scope: expand-only FluentMigrator `20261206140000` on existing Control Plane `Default` SQL connection, new `platform.Systems`, `platform.Organizations`, `platform.Tenants`; singleton/FKs, org-scoped tenant codes, case- and padding-aware canonical checks, nonblank unique server-owned opaque `ConnectionKey`, ACTIVE-with-key SQL constraint, SQL `rowversion`, security revision initial state, repeat-migration and real-SQL negative tests.
- Down migration remains non-destructive/intentionally prohibited. No real tenant database migrations were executed as part of this increment.

## Verification

| Gate | Receipt | Result |
| --- | --- | --- |
| Independent findings | PR #1 review and fixes `f7edbc7` / `4f5925b` | **ADDRESSED** |
| Final PR HEAD full CI | [Run #47623348943](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47623348943) at `4f5925b9` | **SUCCESS / PR_CI_VERIFIED** |
| SDK regression | Same workflow | .NET 35/35; TypeScript 30/30 |
| SQL integration | Same workflow | 310 PASS / 1 explicit SKIP / 0 FAIL (311 total) |
| Workflow artifacts | Same workflow | `sapi-bootstrap`, `sapi-host` |
| Main after merge | [Run #47624847217](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47624847217) at `fffab2f8` | **SUCCESS / MAIN_CI_VERIFIED** |

The explicitly filtered skip is `RefreshLifecycleTests.RestoredSnapshotRequiresOfflineInvalidationBeforeReopeningTraffic`. It is **not** counted as PASS. CI success is a claim about the tested Control Plane schema and preexisting baseline, **not** a claim of end-to-end multi-tenant security. Post-merge main run was verified as SUCCESS on the exact merge SHA, with SQL 310 passed / 1 explicitly skipped / 0 failed and both artifacts (`sapi-bootstrap`, `sapi-host`) present.

## Findings closed

1. **P1:** Eliminated order-dependent SQL test pollution with independent, disposable per-test SQL databases.
2. **P1:** Rejected empty, blank and padded `ConnectionKey`, including invalid ACTIVE mappings.
3. **P2:** Replaced SQL Server space-insensitive code equality with byte-length checks for Organization/Tenant codes.
4. **P2:** Enforced uppercase, unpadded lifecycle states using binary collation and byte-length SQL checks, including on case-insensitive catalogs.
5. **Evidence correctness:** Removed any claim that lifecycle transitions/revision invalidation, tenant auth or tenant routing were already implemented.

## Acceptance boundary

- **MT-CP-01 — SCHEMA_CI_VERIFIED / OVERALL_PARTIAL:** SQL creates two organizations and isolated keys/FKs; not yet backed by idempotent registry API.
- **MT-CP-02 — NOT_VERIFIED:** uniqueness is validated, but provisioning retry/idempotency and database mapping are not.
- **MT-CP-03 — NOT_VERIFIED:** lifecycle data constraints exist; authentication cannot yet enforce status.
- **MT-CP-04 — NOT_VERIFIED:** ConnectionKey is a server-side config lookup key, not a client-exposed connection secret; no client-facing leak oracle has been executed.
- All **MT-AUTH/MT-DB/MT-ACL/MT-DATA/MT-SDK/MT-OPS** cases remain **NOT_VERIFIED**. Multi-tenant-safe cannot be claimed.

## Handoff

**Next: MT-01B** from the latest verified `main` on an independent PR. Implement server-owned registry operations with idempotent create/suspend, deterministic state transitions, security revision invalidation, audit and fault-safe retries, without exposing connection strings/secrets or enabling tenant data API. Then MT-02 authentication and MT-03 database routing. Carry forward negative SQL cases and final-HEAD evidence requirements.

Related: [ADR-007](../../decisions/ADR-007-tenant-per-database.md) · [Roadmap](../../multitenancy/roadmap.md) · [Acceptance](../../multitenancy/acceptance.md) · [Implementation evidence](implementation.md).
