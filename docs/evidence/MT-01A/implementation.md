# MT-01A — Control Plane schema implementation evidence

## Scope

- Add `platform.Systems` (singleton), `platform.Organizations`, `platform.Tenants` in the existing Control Plane `Default` SQL database.
- Hierarchy FKs, case-insensitive organization/tenant code uniqueness and canonical no-padding CHECKs; unique, nonblank, canonical server-owned `ConnectionKey`; uppercase case-sensitive no-padding state value/ACTIVE mapping CHECKs; SQL rowversion and positive security revision initial state. Lifecycle transitions and revision increments are **not yet enforced** and belong to MT-01B.
- Keep `ConnectionKey` as an **opaque server configuration lookup key**, never a connection string; credentials remain outside registry.
- Expand-only FluentMigrator. Down migration intentionally prohibited to avoid deleting tenant registry data.
- Add SQL Server integration tests for singleton/FK/unique/state-value/ACTIVE mapping/rowversion, canonical codes and connection keys, and re-application. Each test uses its own synthetic SQL database; no ordering dependence.
- Update baseline expected VersionInfo. **No** request resolution, token binding, routing or data-plane exposure.

## Evidence state

**CLOSED / MAIN_CI_VERIFIED** (2026-12-06).

- PR [#1](https://github.com/chung6a8m/serenity-api-multi-tenant/pull/1), final PR HEAD `4f5925b9b7aac51a0f66194427a3e15c58f51380`; merged into main as `fffab2f8fccd2c34ef760589a53eac41733f1cc8`.
- Final-PR-HEAD [CI #47623348943](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47623348943): SUCCESS; .NET SDK 35/35, TypeScript SDK 30/30, SQL integration 310 PASS, 1 explicitly filtered SKIP, 0 FAIL (311 cases). Artifacts: `sapi-bootstrap`, `sapi-host`.
- Main post-merge [CI #47624847217](https://github.com/chung6a8m/serenity-api-multi-tenant/actions/runs/47624847217) at `fffab2f8`: **SUCCESS / MAIN_CI_VERIFIED**; SQL 310 PASS / 1 explicit SKIP / 0 FAIL, SDK .NET 35/35 và TypeScript 30/30; artifacts `sapi-bootstrap`, `sapi-host`.
- Acceptance: MT-CP-01 schema slice verified; end-to-end CP-01 remains partial; MT-CP-02 through CP-04 and all tenant auth/DB/ACL/data/SDK/ops cases remain NOT_VERIFIED as applicable.
- This uses disposable synthetic SQL catalogs; does not establish tenant-bound authentication, provisioning or isolation across tenant DBs. See [closeout](closeout.md).

## Independent review remediation (2026-12-06)

- P1: CI run `47618080705` failed 1/311 (`ControlPlaneHasSingletonSystemAndIndependentOrgTenantKeys` expected zero Organizations, found one); another test had inserted data into the shared class fixture. Replaced shared `IClassFixture` with per-test `ApiFixture` and deterministic disposal.
- P1: SQL Server string equality can ignore trailing U+0020 spaces. Replaced ineffective `Code = TRIM(Code)` checks with `DATALENGTH` canonicality guards; reject blank/padded `ConnectionKey` even before activation. Added negative SQL regressions.
- Final-HEAD real-SQL workflow #47623348943 passed after remediation; main post-merge run state is tracked above. Do not infer tenant security or claim MT-01B provisioning/auth/routing is implemented.
- P2: `State` previously inherited the database collation, so case-insensitive catalogs could accept lowercase lifecycle values; string comparison also ignored trailing spaces. Pinned `State` to `Latin1_General_100_BIN2`, rejected padded values with `DATALENGTH`, and added SQL negative tests for organization and tenant state updates.
