# Phase 8 - Telemetry, Device Health and Drift Monitoring

## Objective

Deliver DOM-05 (FR-005): store what devices report, show latency, errors and resource use for every device and model,
grade device health, detect input drift against the training data, and prove the data-transfer saving.

## Files created / changed

| Path | Purpose |
|------|---------|
| `src/EdgeAI.Application/Telemetry/TelemetryIngestService.cs` | Validates and stores uploads, acknowledges stored items, rejects invalid ones |
| `src/EdgeAI.Application/Telemetry/MonitoringService.cs` | Device health grading, drift evaluation, retention, alerts |
| `src/EdgeAI.Application/Telemetry/PlatformMetrics.cs` | Fleet and inference figures for Prometheus |
| `src/EdgeAI.Application/Telemetry/TelemetryDtos.cs`, `TelemetryContracts.cs` | Contracts and time-range rules |
| `src/EdgeAI.Infrastructure/Telemetry/TelemetryStore.cs` | One idempotent insert per upload |
| `src/EdgeAI.Infrastructure/Telemetry/TelemetryQueryService.cs` | Dashboard, device, model, version, error, savings and drift queries |
| `src/EdgeAI.Domain/Rules/DeviceHealthRule.cs` | Health limits |
| `src/EdgeAI.API/Controllers/TelemetryController.cs` | `/api/telemetry/*`, `/api/drift/*`, `/api/system/ca` |
| `src/EdgeAI.API/Workers/MonitoringWorker.cs` | Runs the evaluations: health every 20 s, drift every 60 s (configurable), retention hourly |
| `src/EdgeAI.EdgeAgent/Telemetry/TelemetryUploader.cs` | Drops items the platform rejects permanently |
| `database/08_migrations/0002_telemetry_ingestion.sql` | Unique key for device samples, arrival-time indexes |
| `tests/EdgeAI.API.Tests/TelemetryApiTests.cs`, `tests/EdgeAI.Domain.Tests/DeviceHealthRuleTests.cs` | Tests |

## Implementation summary

- **Acknowledgement.** The agent deletes an item from its offline buffer only when the platform confirms it, so the
  platform confirms only after the database commit. A repeated upload is confirmed again and stored once.
- **Invalid items** (unknown model version, impossible counts) are returned as rejected and the agent drops them.
  Otherwise one bad item would be retried forever and eventually block the buffer.
- **Device clocks.** Data from a clock running ahead is moved to the server time. Canary health and device health
  select data by arrival time. Before this phase canary health used the device's own time, so a gateway with a slow
  clock could have failed a good model.
- **Device health.** Degraded from 85 % CPU, memory or disk, 80 C, or 5 % failed inferences; Unhealthy from 95 %, 90 C,
  or 20 %. CPU is averaged over three samples. An unhealthy online device has status `Error` until its readings recover.
- **Drift.** Population Stability Index per input, for the fleet and per device, over the last 10 minutes. Warning from
  0.10, Critical from 0.25, at least 200 samples; all configurable.
- **Alerts** are raised when something gets worse or recovers, not on every evaluation. Devices that go offline in the
  same sweep share one alert.
- **Transfer saving** = raw sensor bytes compared with uploaded inference-window bytes; target 80 %.
- **Rate limiting** now counts per user and per device certificate, so a fleet behind one address does not share one limit.

## Decision: direct database writes instead of Kafka

The architecture (B-11) placed a queue between the API and the database. Uploads are now written directly, because the
acknowledgement must mean "stored": with an in-memory queue a restart would lose data the agent had already deleted.
Kafka remains the option for distributing events to other systems and is not implemented in this phase.

## Commands

```bash
export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"
export EDGEAI_TEST_DB="Host=localhost;Port=5433;Username=postgres;Database=postgres"
dotnet test EdgeAI.slnx

# Existing databases: apply the new migration, then the seed file for the two new drift settings
psql "$EDGEAI_DB_CONNECTION" -v ON_ERROR_STOP=1 -f database/08_migrations/0002_telemetry_ingestion.sql
psql "$EDGEAI_DB_CONNECTION" -v ON_ERROR_STOP=1 -f database/07_seed_data/003_system_configurations.sql
```

SQL check: no comparison against a bare `NULL` and no `$1`-style placeholder in any file under `database/`. An automated
test now repeats this check for every SQL file.

## Tests (194 total, all passing: Domain 73, Application 28, Infrastructure 29, EdgeAgent 22, API 42)

| Test | What it proves |
|------|----------------|
| `Batches_are_stored_once_and_invalid_windows_are_rejected_without_blocking_the_rest` | Repeat uploads, rejection, future timestamps, weighted latency |
| `Upload_needs_a_device_certificate_and_views_need_the_permission` | Access control, input limits |
| `Buffered_samples_arrive_later_and_the_delay_is_visible` | Ten minutes of buffered data stored once, with the delay shown |
| `Dashboard_reports_the_twelve_kpis_savings_errors_and_streams_updates` | KPIs compared with the database, savings, error analysis, live stream, Prometheus, CA view |
| `Shifted_input_raises_drift_once_and_clears_when_the_input_returns_to_normal` | Drift level, one alert, recovery, series |
| `Device_health_follows_telemetry_and_alerts_on_change_only` | Error, recovery, offline |
| `Retention_removes_only_old_telemetry` | Retention |
| `Windows_the_platform_can_never_store_are_dropped_and_do_not_block_the_queue` (agent) | Agent side of rejection |
| `DeviceHealthRuleTests` | Limits, unknown when there is no telemetry |

The rollout tests now send telemetry through the real endpoint, from a device whose clock is one hour slow.

## Completed vs pending

Completed: API catalog sections 7 and 8, `/api/system/ca`, `/metrics`; M5-01 to M5-12 and the 12 KPIs on the server side.

Pending:

- **Console screens** (M5-13) are Phase 9.
- **Throughput has not been measured.** The load test is Phase 10.
- **p95 latency is an approximation**: the request-weighted mean of the p95 of each window, because devices do not send
  single measurements.
- **Transfer saving excludes** the small resource samples and HTTP overhead.
- **Several API instances** would each run the evaluations and could raise duplicate alerts; run one instance until
  a shared lock exists.
- **Prometheus and Grafana** themselves are Phase 11.
