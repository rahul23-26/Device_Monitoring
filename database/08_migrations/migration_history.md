# Migration history

One script per EF Core migration (`src/EdgeAI.Infrastructure/Persistence/Migrations`). Each script is idempotent: it
looks in `__ef_migrations_history` and does nothing when its migration is recorded there. No script drops a table,
a column or data.

| Script | Migration id | What it changes |
|--------|--------------|-----------------|
| `0001_initial_schema.sql` | `20261217064642_InitialSchema` | 28 tables: users, roles and permissions, model registry with versions, packages and signatures, device registry with classes, groups, certificates and enrolment tokens, rollouts with targets, history and rollbacks, inference and device telemetry, drift metrics, notifications, audit log, settings |
| `0002_telemetry_ingestion.sql` | `20261217090910_TelemetryIngestion` | Unique key `(device_id, collected_at)` on device samples so a repeated upload is stored once; indexes on arrival time |
| `0003_common_modules.sql` | `20261217104156_CommonModules` | 7 tables: organisations, approval requests, anomaly reviews, model evaluations, webhook connectors and deliveries, documents; `organisation_id` on users, devices, groups, models, rollouts |
| `0004_assistant_requests.sql` | `20261217132846_AssistantRequests` | Table `assistant_requests`: use and cost of the AI assistant |
| `0005_device_data_source.sql` | `20261217160134_DeviceDataSource` | `devices.data_source`, `devices.last_heartbeat_at`, `devices.test_faults`, `inference_telemetry.data_source` (existing rows: `Unknown`, they are never counted as real); view `device_latest_telemetry` |

`baseline/mark_migrations_applied.sql` belongs to a new database built from the numbered folders (`02_tables` to
`06_views`): it records all of the above as applied.

## Checks

| Check | Where | Last result |
|-------|-------|-------------|
| Migrations apply to an empty database, nothing pending, 36 tables and 1 view | `SchemaIntegrityTests` | passed, PostgreSQL 17.5, 2026-12-17 |
| Every script runs twice without error or change | `SchemaIntegrityTests`, `StructuredScriptsTests` | passed |
| Numbered folders give the same columns, defaults, constraints, indexes, views and comments as the migrations | `StructuredScriptsTests` | passed |
| Validation scripts pass on a complete schema and name a missing view, index and foreign key | `StructuredScriptsTests` | passed |
| No comparison with a bare `NULL`, no `$n` placeholder in any `.sql` file | `ModelSnapshotTests` | passed |

Not run: PostgreSQL 18. It is not installed on the development machine; the container images use it.
