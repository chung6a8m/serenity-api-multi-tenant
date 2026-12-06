# MT-01A — Control Plane schema candidate

## Scope

- Add `platform.Systems` (singleton), `platform.Organizations`, `platform.Tenants` in the existing Control Plane `Default` SQL database.
- Hierarchy FKs, unique organization/tenant keys, unique server-owned `ConnectionKey`, lifecycle CHECKs, SQL rowversion and monotonic revision columns (not yet incremented by any production authorization service).
- Keep `ConnectionKey` as an **opaque server configuration lookup key**, never a connection string; credentials remain outside registry.
- Expand-only FluentMigrator. Down migration intentionally prohibited to avoid deleting tenant registry data.
- Add SQL Server integration tests for singleton/FK/unique/lifecycle/rowversion and re-application.
- Update baseline expected VersionInfo. **No** request resolution, token binding, routing or data-plane exposure.

## Evidence state

`SOURCE_REVIEWED / CI_PENDING` until workflow run on final PR HEAD. These tests use `SAPI_SQL_TEST_CONNECTION` synthetic SQL and do not establish full tenant isolation.

Acceptance focus: MT-CP-01 (partial), MT-CP-02 (schema constraints only); no acceptance IDs are marked PASS yet. Next MT-01B implements idempotent provisioning lifecycle, operator API and audit, and can only activate tenant after independent DB verification.
