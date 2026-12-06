# MT-01A — Control Plane schema candidate

## Scope

- Add `platform.Systems` (singleton), `platform.Organizations`, `platform.Tenants` in the existing Control Plane `Default` SQL database.
- Hierarchy FKs, case-insensitive organization/tenant code uniqueness and canonical no-padding CHECKs; unique, nonblank, canonical server-owned `ConnectionKey`; uppercase case-sensitive no-padding state value/ACTIVE mapping CHECKs; SQL rowversion and positive security revision initial state. Lifecycle transitions and revision increments are **not yet enforced** and belong to MT-01B.
- Keep `ConnectionKey` as an **opaque server configuration lookup key**, never a connection string; credentials remain outside registry.
- Expand-only FluentMigrator. Down migration intentionally prohibited to avoid deleting tenant registry data.
- Add SQL Server integration tests for singleton/FK/unique/state-value/ACTIVE mapping/rowversion, canonical codes and connection keys, and re-application. Each test uses its own synthetic SQL database; no ordering dependence.
- Update baseline expected VersionInfo. **No** request resolution, token binding, routing or data-plane exposure.

## Evidence state

`SOURCE_REVIEWED / CI_PENDING` until workflow run on final PR HEAD. These tests use `SAPI_SQL_TEST_CONNECTION` synthetic SQL and do not establish full tenant isolation.

Acceptance focus: MT-CP-01 (partial), MT-CP-02 (schema constraints only); no acceptance IDs are marked PASS yet. Next MT-01B implements idempotent provisioning lifecycle, operator API and audit, and can only activate tenant after independent DB verification.

## Independent review remediation (2026-12-06)

- P1: CI run `47618080705` failed 1/311 (`ControlPlaneHasSingletonSystemAndIndependentOrgTenantKeys` expected zero Organizations, found one); another test had inserted data into the shared class fixture. Replaced shared `IClassFixture` with per-test `ApiFixture` and deterministic disposal.
- P1: SQL Server string equality can ignore trailing U+0020 spaces. Replaced ineffective `Code = TRIM(Code)` checks with `DATALENGTH` canonicality guards; reject blank/padded `ConnectionKey` even before activation. Added negative SQL regressions.
- Remains `CI_PENDING` until full real-SQL workflow passes at remediation HEAD; do not infer tenant security or claim MT-01B provisioning/auth/routing is implemented.
- P2: `State` previously inherited the database collation, so case-insensitive catalogs could accept lowercase lifecycle values; string comparison also ignored trailing spaces. Pinned `State` to `Latin1_General_100_BIN2`, rejected padded values with `DATALENGTH`, and added SQL negative tests for organization and tenant state updates.
