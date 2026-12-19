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
| `0006_universal_device_registry.sql` | `20261218052731_UniversalDeviceRegistry` | 21 tables: projects and their devices, device categories, types and manufacturers, relationships (gateway, part of), capabilities with origin and time, protocols, adapter configurations and connections, gateways and their synchronisation, readings in the canonical envelope, health history, device and adapter errors, ONNX metadata with inputs, outputs and validation results, model-to-device compatibility; registry columns on `devices` (type, manufacturer, model number, serial number, firmware, integration mode, connection type). Existing devices keep their rows and get the mode `NativeEdgeAgent` |
| `0007_device_input_mappings.sql` | `20261218055330_DeviceInputMappings` | Table `device_input_mappings`: which metric of a device fills which element of a model input, with scaling, unit and limits |
| `0008_device_lifecycle.sql` | `20261218114314_DeviceLifecycle` | Device lifecycle: statuses `Registered`, `Provisioning`, `Decommissioned`; columns `devices.hostname`, `devices.project` (indexed), `devices.decommissioned_at`. Developed in parallel as 0005 on the local branch; renumbered to 0008 when merged after 0005 to 0007 |
| `0009_automatic_training.sql` | `20261219070045_AutomaticTraining` | 3 tables: `training_datasets` (one per device and set of readings), `training_readings` (a reading every 10 seconds, BRIN index on time), `training_runs` (every automatic training on a device or on the platform: inputs, test result, model version, rollout, status); `model_versions.anomaly_threshold` (the threshold a trained model was tested with, sent in its signed manifest) |

`baseline/mark_migrations_applied.sql` belongs to a new database built from the numbered folders (`02_tables` to
`06_views`): it records all of the above as applied.

## Checks

| Check | Where | Last result |
|-------|-------|-------------|
| Migrations apply to an empty database, nothing pending, 61 tables and 1 view | `SchemaIntegrityTests` | passed, PostgreSQL 17.5, 2026-12-19 |
| Every script runs twice without error or change | `SchemaIntegrityTests`, `StructuredScriptsTests` | passed |
| Numbered folders give the same columns, defaults, constraints, indexes, views and comments as the migrations | `StructuredScriptsTests` | passed |
| Validation scripts pass on a complete schema and name a missing view, index and foreign key | `StructuredScriptsTests` | passed |
| No comparison with a bare `NULL`, no `$n` placeholder in any `.sql` file | `ModelSnapshotTests` | passed |

Not run: PostgreSQL 18. It is not installed on the development machine; the container images use it.
