# Phase 13: real database and real device

Date: 18 Dec 2026. Branches: `feature/real-environment` (backend, from `developement-backend`) and
`devlopment-frontend` (console).

The task was to make sure the platform runs on a real PostgreSQL database and with real edge devices, without
rebuilding the console, and that nobody can mistake generated values for measurements. This report says what was
found, what was changed, and where the brief was not followed and why. Results of the checks:
[real-environment test report](../../testing/real-environment-test-report.md).

## 1. What was found (verified in the code before any change)

| Question | Finding |
|----------|---------|
| Architecture | .NET 10 solution in layers: `EdgeAI.Domain`, `.Application`, `.Infrastructure`, `.API`, `.EdgeAgent`, `.Shared`; Angular 21 console; tools `ModelForge` (builds and trains models) and `DemoRunner` (drives a demonstration fleet) |
| Database | Already PostgreSQL through EF Core and Npgsql, 36 tables, four migrations, reference data as SQL. No in-memory or file database anywhere. 243 tests passed before the first change |
| Data that is not real | **None in the console**: it has no mock, sample or fallback data; every figure comes from the API (`core/api-client.ts` is the only place that calls it). **None in the API.** The only generated data was on the device: the agent's default sensor source was `simulated`, an unknown source name silently became `simulated`, and the demo "fault switches" change results on purpose. The platform could not tell such devices from real ones |
| Console and API | HTTPS/JSON with a bearer token; live figures through server-sent events (`/api/telemetry/stream`). On a database outage the API answered 500 and the console showed a general error |
| Device and platform | Enrolment token, certificate from the platform's device authority, then mutual TLS. Commands over MQTT (`edgeai/devices/{code}/commands`) or HTTPS; heartbeat and telemetry over HTTPS only |
| Packaging, signing, rollback | Already real: packages with manifest and SHA-256, ECDSA P-256 signature checked on the platform and again on the device, automatic rollback by the health rule, duration stored in `rollback_history` |

So the upgrade was not "replace a mock database". It was: label the origin of all data, make real the default, move
heartbeat and telemetry onto the broker with a confirmation, show the truth about database and broker, and prove the
whole chain with a real device.

## 2. Module by module

| Module | Before | Change |
|--------|--------|--------|
| Database access | `ConnectionStrings:EdgeAi` | Also `ConnectionStrings:DefaultConnection`, the name the brief asks for. Retries shortened so that an outage is reported in seconds |
| Database scripts | `database/migrations`, `database/seed-data` | Numbered folders `01_database_setup` … `09_validation`, generated from the catalog of a migrated database, see section 4 |
| Device registry | Status, health, last contact | Plus `last_heartbeat_at`, `data_source` (`System`, `Mqtt`, `Simulated`, `Unknown`), `test_faults`; device list returns model name, IP address, last heartbeat and processor, memory and disk use |
| Telemetry | Windows and samples over HTTPS | Also over MQTT with a stored-confirmation (section 5). Every inference window carries the data source it was computed from |
| Dashboard | All devices together | `?source=real` shows measured data only; every answer says how many windows are real, simulated or unlabelled |
| Environment | Not available | `GET /api/system/environment`: database probed at the moment of the question, broker session, devices by data source, and one word: `Real`, `Simulation`, `Mixed`, `NoDevices`, `Unknown` |
| Database outage | HTTP 500 | HTTP 503 with `code: database_unavailable` and `Retry-After`; the console says so and shows no figures |
| Simulation | Always possible | Setting `simulation.allowed`. `false` is real operating mode: the platform refuses fault switches and the sensor source `simulated` |
| Edge agent | Default source `simulated`; unknown names became `simulated` | Default source `system` (the machine's own processor, memory, disk, network). An unknown or unavailable source reports an error and produces nothing; there is no fall-back to generated data |
| MQTT | Commands and presence | Topics `edge/{code}/heartbeat`, `telemetry`, `inference`, `status`, `deployment/command`, `deployment/status`, `sync`; access rules per device; development broker for a machine without Docker |
| Console | No indication of the data's origin | Indicator in the top bar (REAL ENVIRONMENT, SIMULATION MODE, REAL AND SIMULATED DATA, NO DEVICE CONNECTED, DATABASE DISCONNECTED, PLATFORM NOT REACHABLE), a "Data" badge per device, a "Connection" tab on the device page, "measured data only" on the overview. Existing pages, layout, colours and typography are unchanged; all new texts exist in Hindi |
| Model packaging and signing | Real | Unchanged. Checked again on the real device |
| Rollout and rollback | Real | Unchanged. Measured on the real device |

## 3. Schema changes

Migration `20261217160134_DeviceDataSource` (SQL: `database/08_migrations/0005_device_data_source.sql`). It only adds;
no table, column or row is dropped or rewritten.

| Object | Change |
|--------|--------|
| `devices` | `last_heartbeat_at timestamptz null`, `data_source varchar(32) not null default 'Unknown'`, `test_faults boolean not null default false` |
| `inference_telemetry` | `data_source varchar(32) not null default 'Unknown'` |
| `device_latest_telemetry` | New view: the newest resource sample of each device (for the fleet list) |
| `system_configurations` | New row `simulation.allowed = true` |

Existing rows get `Unknown`: the platform does not claim to know where old data came from.

## 4. The `database/` folder

```
database/
  01_database_setup/   001_create_role_and_database.sql, 002_session_defaults.sql        written by hand
  02_tables/           22 files, 36 tables                                               generated
  03_indexes/          create_indexes.sql, 105 indexes                                   generated
  04_constraints/      create_constraints.sql, 65 foreign keys, 3 check rules            generated
  06_views/            dashboard_views.sql                                               generated
  07_seed_data/        001-003 reference data, 100 demo groups                           written by hand
  08_migrations/       0001-0005 as SQL, baseline/, migration_history.md                 generated
  09_validation/       verify_tables.sql, verify_indexes.sql, verify_relationships.sql   generated
  README.md
```

- There is no `05_functions`: the schema has no functions, procedures or triggers, and inventing one to fill a folder
  would add code nobody calls.
- "Generated" means written by `scripts/export-database-scripts.mjs` from a migrated database. EF Core migrations stay
  the single source; the test `StructuredScriptsTests` installs both ways into empty databases and fails on any
  difference.
- Every script can be run again without harm and none drops anything.

## 5. Device integration

```
 edge agent (.NET, on the gateway)                      platform
 ---------------------------------                      --------
 sensor source: system | mqtt | simulated
        | samples (5 Hz)
 inference (ONNX Runtime) -> windows (10 s) -> buffer on disk (SQLite)
        |                                                  
        |  MQTT over TLS, device certificate             broker (Mosquitto; development broker locally)
        |    edge/{code}/heartbeat, telemetry,   ----->    rules: a device only below edge/{own code}/
        |    inference, status, deployment/status           |
        |                                                   v
        |                                            MqttDeviceBridge (in the API)
        |                                                   |  writes
        |                                                   v
        |    edge/{code}/sync  (stored: ids)     <-----   PostgreSQL        <----- API <----- console
        |    edge/{code}/deployment/command      <-----   rollout service
        |
        +--  HTTPS with the same certificate: registration, package download, and everything above when
             the broker is not reachable or does not confirm in time
```

- A device never connects to PostgreSQL. Only the API does.
- The agent deletes a window from its buffer only after the platform has confirmed that it is stored.
- Topics, messages, delivery rules and access rules: [MQTT topics](../../api/mqtt-topics.md).

## 6. Where the brief was not followed, and why

| Brief | Done instead | Reason |
|-------|--------------|--------|
| SignalR for live updates | Server-sent events, which the console already used | The brief allows "SignalR or an equivalent mechanism". One direction is enough (server to browser); replacing a working mechanism would have changed tested code for no gain |
| PostgreSQL 18 locally | Checked on PostgreSQL 17.5 | Version 18 is not installed on the development machine. The containers use `postgres:18`; the scripts use nothing version-specific. Not run on 18 by the project team, see limitations |
| Mosquitto or EMQX | Mosquitto configuration for the server; a development broker in .NET for the local run | Neither Docker nor Mosquitto is installed on the development machine. The Mosquitto access files are compared with the rules in code by a test, but Mosquitto itself was not started |
| `05_functions` | Not created | The schema has none |
| Hindi/English console, Inter typography | Kept | Existing design system untouched; only additions |
| Device hardware details | Read from the device, nothing typed in | The real device of the check is the development PC; a Linux gateway was not available |

## 7. Files

Backend (`git diff 1935c68..HEAD`): 122 files changed, 47 of them new.

| Area | Files |
|------|-------|
| Contracts | `src/EdgeAI.Shared/Agent/EdgeTopics.cs` (new), `AgentContracts.cs`, `Constants/PermissionCodes.cs` |
| Domain, application | `DeviceDataSource`, `Device`, `InferenceTelemetry`, `DeviceLatestTelemetry` (new), `SystemConfig/EnvironmentService.cs` (new), device, telemetry and dashboard services and DTOs |
| Infrastructure | Migration `DeviceDataSource`, `Messaging/MqttDeviceBridge.cs` (rewritten), `CommandPublishers.cs`, `DatabaseProbe`, `BrokerStatus`, `EdgeAiDbContextOptions.cs` |
| API | `Middleware/ApiExceptionHandler.cs`, `Controllers/PlatformControllers.cs`, `Controllers/TelemetryController.cs` |
| Edge agent | `Commands/MqttConnection.cs`, `Telemetry/TelemetryUploader.cs`, `Inference/InferencePipeline.cs`, `Sensors/UnavailableSensorSource.cs` (new), `MqttSensorSource.cs`, `Configuration/AgentOptions.cs` |
| Tools | `tools/EdgeAI.DevBroker/` (new) |
| Database | `database/01_database_setup` … `09_validation`, `README.md`, `scripts/export-database-scripts.mjs` (new) |
| Broker rules | `infrastructure/docker/mosquitto/acl-devices`, `acl-platform`; the same in `infrastructure/helm/edgeai/files/` |
| Templates, scripts | `.env.example`, `docker-compose.yml`, `src/EdgeAI.API/appsettings.Development.json.example`, `infrastructure/edge-agent/` (systemd unit, settings), `scripts/local/` (nine scripts) |
| Tests | `RealEnvironmentTests.cs`, `DevBrokerTests.cs`, `StructuredScriptsTests.cs`, `DataSourceTests.cs` (all new), changes in six others |
| Documents | This report, `documentation/api/mqtt-topics.md`, `documentation/deployment/local-real-environment.md`, `documentation/testing/real-environment-test-report.md` (new); API catalogue, schema, ER diagram, architecture, limitations, README updated |

Console (`git diff ce3400d..HEAD`): 14 files, 3 of them new (`layout/environment.ts`, `layout/environment.spec.ts`,
`shared/source.ts`); changed: `core/api.models.ts`, `core/api-client.ts`, `core/system-health.service.ts`,
`core/texts.hi.ts`, `layout/shell.ts`, `layout/topbar.ts`, `features/devices/device-list.ts`, `device-detail.ts`,
`features/dashboard/dashboard.ts`, `features/demo/demo.ts`, `features/rules.spec.ts`.
