# Phase 2 - Database Design and Migrations

## Objective

Turn the Phase 1 ER design into a normalised PostgreSQL schema owned by EF Core migrations, with an
idempotent SQL export, seed data, and tests that prove the schema's integrity rules.

## Files created

| Path | Purpose |
|------|---------|
| `global.json`, `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig`, `.gitattributes`, `EdgeAI.slnx`, `dotnet-tools.json` | Solution-wide build settings: net10.0, nullable, warnings-as-errors, central package versions, `dotnet-ef` local tool |
| `src/EdgeAI.Domain/Entities/*.cs` | 28 entity classes (23 spec tables + 5 justified additions) |
| `src/EdgeAI.Domain/Enums/Enums.cs` | All status/type enums (stored as text) |
| `src/EdgeAI.Domain/StateMachines/*.cs` | `CampaignStateMachine`, `TargetStateMachine`, `ModelVersionLifecycle` |
| `src/EdgeAI.Domain/Rules/*.cs` | `CompatibilityRule`, `CanaryPlanRule`, `HealthPolicy`, `DriftRule` (PSI) |
| `src/EdgeAI.Domain/Exceptions/DomainExceptions.cs` | `InvalidStateTransitionException` (409), `BusinessRuleException` (422) |
| `src/EdgeAI.Infrastructure/Persistence/EdgeAiDbContext.cs` | DbContext with 28 sets |
| `src/EdgeAI.Infrastructure/Persistence/EdgeAiDbContextOptions.cs` | Single Npgsql configuration (snake_case, retry, history table) |
| `src/EdgeAI.Infrastructure/Persistence/DesignTimeDbContextFactory.cs` | `dotnet ef` support (`EDGEAI_DB_CONNECTION`) |
| `src/EdgeAI.Infrastructure/Persistence/Configurations/*.cs` | Fluent mappings: keys, FKs with delete behaviour, unique/partial/BRIN indexes, check constraints, jsonb, text[] |
| `src/EdgeAI.Infrastructure/Persistence/Migrations/*` | `InitialSchema` migration + model snapshot |
| `database/migrations/0001_initial_schema.sql` | Idempotent SQL export (psql-ready) |
| `database/seed-data/001..003_*.sql`, `100_demo_device_groups.sql` | Permissions, roles, grants, device classes, system configuration, demo groups |
| `documentation/database/schema.md` | Column-level documentation generated from the SQL |
| `tests/EdgeAI.Domain.Tests/*` | 64 unit tests for state machines and rules |
| `tests/EdgeAI.Infrastructure.Tests/*` | 3 model/snapshot tests + 9 live-database tests |

## Important design points

- **UUIDv7 keys generated in the application** (`Entity.Id = Guid.CreateVersion7()`): time-ordered for index
  locality, and independent of PostgreSQL 18's `uuidv7()` so the same migration runs on 17.
- **Enums as text** (`AsText()` helper): the status columns read as `Online`, `Canary`, `Verified` in SQL.
- **Idempotent telemetry**: `UNIQUE (device_id, batch_id)` on `inference_telemetry`; the ingestion path will use
  `ON CONFLICT DO NOTHING`, proven by `Telemetry_batches_are_idempotent_on_device_and_batch_id`.
- **One current package per version**: partial unique index `WHERE is_current`.
- **Campaign concurrency**: `xmin` mapped as `RowVersion` so two orchestrator instances cannot both advance a
  campaign (`Campaign_row_version_detects_concurrent_update`).
- **Rollback target per device**: `deployment_targets.previous_version_id` snapshot at campaign start.
- **Check constraints** on canary percent (1..100) and error rate (0..1).
- **Delete behaviour**: versions referenced by campaigns/rollbacks are RESTRICT; device decommission CASCADEs
  its mappings, certificates, targets and telemetry; audit rows SET NULL and survive.
- **Domain rules are pure and unit-tested** before any service uses them: canary = ceil(10%) ≥ 1 with
  class-balanced selection; health policy fails fast on any failed target or threshold breach and never passes
  on silence (minimum sample count); PSI thresholds 0.10 / 0.25.

## Execution commands

```
# SDK (installed side-by-side in the user profile)
set DOTNET_ROOT=%USERPROFILE%\.dotnet
set PATH=%USERPROFILE%\.dotnet;%PATH%

dotnet build EdgeAI.slnx
dotnet test EdgeAI.slnx

# Apply schema to a database
set EDGEAI_DB_CONNECTION=Host=localhost;Port=5432;Database=edgeai;Username=edgeai;Password=<from Vault>
dotnet ef database update -p src/EdgeAI.Infrastructure
# or with psql
psql "%EDGEAI_DB_CONNECTION%" -v ON_ERROR_STOP=1 -f database/migrations/0001_initial_schema.sql
for %f in (database\seed-data\0*.sql) do psql "%EDGEAI_DB_CONNECTION%" -v ON_ERROR_STOP=1 -f %f
```

## Testing steps

1. `dotnet test tests/EdgeAI.Domain.Tests` - 64 tests, no external dependencies.
2. `dotnet test tests/EdgeAI.Infrastructure.Tests` - 3 tests run always (model snapshot drift, table list,
   SQL script sanity); 9 database tests run when `EDGEAI_TEST_DB` points to a PostgreSQL server (a throw-away
   database is created and dropped per run) or when Docker is available (Testcontainers `postgres:18`).

## Test execution (this workstation, 2026-12-17)

| Suite | Result |
|-------|--------|
| EdgeAI.Domain.Tests | 64 passed |
| EdgeAI.Infrastructure.Tests | 3 passed, 9 skipped (no `EDGEAI_TEST_DB`, no Docker on this PC) |

The 9 database tests are therefore **not yet verified**. They will run in CI (postgres:18 service) and locally
once a connection string is provided.

## Completed / pending

| Requirement | Status |
|-------------|--------|
| Section 5: 23 tables with columns, types, PK, FK, unique, defaults, indexes | Implemented (`schema.md`); verified by snapshot tests; live constraints pending DB |
| Migration scripts | Implemented (`database/migrations/0001_initial_schema.sql`) |
| Seed data | Implemented (`database/seed-data`) |
| Database tests (section 11) | Written; 9 pending execution against PostgreSQL |
| Domain state machines and rules (M4-06, M4-07, M4-12, M3-08, M5-06 logic) | Implemented and unit-tested (not yet wired to services) |
