# Phase 7 - Staged Rollout and Automatic Rollback

## Objective

Deliver DOM-04: campaigns that send a released, signed version to 10 % of the selected groups, judge the canary
from device reports and telemetry, continue to 100 % when it is healthy, and otherwise roll the affected devices
back automatically within two minutes (FR-003, FR-004).

## Files created / changed

| Path | Purpose |
|------|---------|
| `src/EdgeAI.Application/Deployments/CampaignService.cs` | Campaign CRUD, validation report, actions, targets, history; rollback queries |
| `src/EdgeAI.Application/Deployments/RolloutOrchestrator.cs` | Target snapshot, waves, command dispatch and re-send, health evaluation, promotion, failure, rollback, completion |
| `src/EdgeAI.Application/Deployments/CampaignEventBus.cs` | In-process events feeding the live stream |
| `src/EdgeAI.Application/Deployments/DeploymentDtos.cs` | Contracts and validation rules |
| `src/EdgeAI.Application/Deployments/DeploymentProgressService.cs` | Device reports use server timestamps and trigger an immediate evaluation |
| `src/EdgeAI.API/Controllers/DeploymentsController.cs` | `/api/deployments/*`, server-sent events on `/stream`, `/api/rollbacks` |
| `src/EdgeAI.API/Workers/RolloutWorker.cs` | Periodic tick for time-based decisions (health window, grace periods, schedules) |
| `src/EdgeAI.EdgeAgent/Deployment/DeploymentExecutor.cs`, `ModelStore.cs` | A device with no earlier version deactivates the faulty model on rollback |
| `src/EdgeAI.Infrastructure/Persistence/EdgeAiDbContext.cs` | `ClearTracking`; column defaults no longer override explicit values |
| `tests/EdgeAI.API.Tests/RolloutApiTests.cs` | 7 end-to-end tests with a simulated fleet |

## Implementation summary

- **Start** re-checks that the version is released and compatible with every device, refuses devices that are in
  another active campaign, snapshots the targets and commands the canary wave (10 % by default, at least one device).
- **Health** is judged after every canary device reports healthy and the health window has elapsed: failed devices,
  error rate, p95 latency and a minimum number of inferences. The window starts when the last canary device is
  healthy, so a slow download does not fail a good model.
- **Failure** stops the rollout. With `autoRollback` on, every device that received the version gets a rollback
  command, including devices still downloading. The previous version is kept on the device, so nothing is downloaded.
- **Delivery.** Commands and alerts are published only after the state is saved. A command without an answer is
  re-sent after 20 s; deploy commands only once the device has been seen again, rollback commands always.
- **Unreachable devices** are skipped after the offline grace period. An install that never finishes counts as
  failed. A rollback nobody confirms closes as `Failed`, never as a success.
- **Clock safety.** All decisions use server time; device clocks are not trusted.

## Defect found and fixed

EF Core treated `0` as "not set" for columns with a database default, so a campaign created with
`maxErrorRate = 0` was stored with 0.05, and `minInferenceSamples = 0` with 20. An operator asking for a stricter
limit would silently have received a looser one. Explicit values are now always stored, a test covers it, and the
database schema is unchanged.

## Commands

```bash
export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"
export EDGEAI_TEST_DB="Host=localhost;Port=5433;Username=postgres;Database=postgres"
dotnet build EdgeAI.slnx
dotnet test EdgeAI.slnx
dotnet test tests/EdgeAI.API.Tests --filter RolloutApiTests
```

## Tests (177 total, all passing: Domain 64, Application 28, Infrastructure 29, EdgeAgent 21, API 35)

| Test | What it proves |
|------|----------------|
| `Rollout_goes_to_ten_percent_then_to_the_whole_fleet` | Canary first, promotion after health passes, all devices on the version, full history and audit |
| `Faulty_version_fails_the_canary_and_rolls_back_within_two_minutes` | One failed canary device rolls back both canary devices; the other 8 never receive the faulty version; duration recorded under 120 s |
| `High_error_rate_in_telemetry_rolls_back_devices_that_reported_healthy` | 40 % errors trigger a rollback; a device with no earlier version ends with no active model |
| `Lost_commands_are_sent_again_and_unacknowledged_rollbacks_are_counted_as_failed` | Re-send rules; an unconfirmed rollback is recorded as `Failed` |
| `Slow_install_does_not_consume_the_health_window_but_a_stuck_one_fails` | Health window start; stuck installs |
| `Guards_reject_incompatible_unreleased_overlapping_and_illegal_actions` | Access control, state rules, overlap, compatibility, unreleased version; zero limits stored as given |
| `Stream_sends_a_snapshot_and_live_changes` | Live updates for the console |
| `Rollback_without_previous_version_deactivates_the_faulty_model` (agent) | Agent side of the first-version rollback |

## Completed vs pending

Completed: all endpoints of API catalog section 6, M4-01 to M4-14, M3-08 and the `DeploymentInProgress` part of M3-13.

Pending:

- **Two-minute limit on real devices.** The tests use simulated devices that answer at once and an in-memory command
  channel. The limit must be measured again with the real agent and broker (Phases 10 and 11).
- **Health metrics in these tests are inserted directly into the database.** Ingestion from devices is Phase 8.
- **Live stream with several API instances.** Events are in-process; with more than one instance a shared channel is needed.
- **Approval by a second person** (Release Approver) before a rollout starts is not implemented yet.
