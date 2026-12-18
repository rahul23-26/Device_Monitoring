# Test report: real database and real device

Date: 18 Dec 2026. Times are UTC. Every figure below was measured on this day; where something was not run, the
last section says so.

## Summary

| Question | Result |
|----------|--------|
| Does the platform run on a real PostgreSQL database, installed from the scripts in `database/`? | Yes. PostgreSQL 17.5, schema from the numbered scripts, API started with migrations switched off |
| Does a real device connect, authenticate and send measured data? | Yes. The agent on the development PC registered with a one-time token, received its certificate, and has sent only measured data (`System`) since: 133 inference windows, 103 resource samples, none simulated |
| Do heartbeat and telemetry travel over MQTT, and is nothing lost? | Yes. Uploads are confirmed after they are stored; when the platform was restarted the agent got no confirmation within 15 s and sent the same data over HTTPS |
| Is a model really packaged, signed, verified and installed? | Yes. Four versions; each package has a SHA-256 and an ECDSA P-256 signature, verified on the platform (every check passed) and again on the device before installation |
| Does automatic rollback work on the real device, and how fast? | Yes, three times. The previous version was active again 0.03 s, 0.12 s and 0.24 s after the fault was found; the faulty version had been active for 37 to 41 s. Target: 2 minutes |
| Does the console say the truth when the database is away? | Yes. Indicator DATABASE DISCONNECTED after 12.9 s, pages say that they cannot load and show no figures, every data call answers 503 |
| Automated tests | 295 backend tests passed, 0 failed, 0 skipped (243 before this phase); 79 console tests passed (72 before) |

## Where it ran

| | |
|---|---|
| Machine | One Windows 11 PC (the development machine). It is platform server and real device at once |
| Database | PostgreSQL 17.5, a private server on port 5433; database `edgeai_realenv`, role `edgeai_realenv` |
| Platform | `EdgeAI.API` published from branch `feature/real-environment`, HTTPS on port 9443, environment name not `Development` |
| Broker | Development broker `tools/EdgeAI.DevBroker`: devices on 9883 (TLS, device certificate), platform on 127.0.0.1:9884 |
| Device | Edge agent 0.1.0 as device `ws-realenv-01`, class `GATEWAY_X64`, sensor source `system`: 10 metrics of the PC, 5 times a second |
| Console | Build of branch `devlopment-frontend`, served by the API; driven in Chrome by scripts |

A second, fresh installation (`ws-localcheck-01`, ports 9453/9893/9894, database `edgeai_localcheck`) was made with the
scripts in `scripts/local/` only, to check the setup guide; it was removed afterwards.

## 1. Automated tests

Run on 18 Dec 2026 on the final code of the branch, against PostgreSQL 17.5 (`EDGEAI_TEST_DB`); the solution was
built first with warnings treated as errors: 0 warnings, 0 errors.

| Suite | Passed | Failed | Skipped | Duration |
|-------|-------:|-------:|--------:|---------:|
| `EdgeAI.Domain.Tests` | 74 | 0 | 0 | 0.3 s |
| `EdgeAI.Application.Tests` | 28 | 0 | 0 | 5 s |
| `EdgeAI.EdgeAgent.Tests` | 37 | 0 | 0 | 31 s |
| `EdgeAI.Infrastructure.Tests` | 37 | 0 | 0 | 28 s |
| `EdgeAI.API.Tests` | 119 | 0 | 0 | 2 min 50 s |
| **Backend total** | **295** | **0** | **0** | |
| Console (`ng test`, 9 files) | 79 | 0 | 0 | |

Before this phase the backend had 243 tests and the console 72.

New in this phase:

| Test class | Cases | What it proves |
|------------|------:|----------------|
| `RealEnvironmentTests` | 7 | The agent's own classes against the API and PostgreSQL over a broker: confirmed uploads, fall-back to HTTPS, messages of unknown, revoked or foreign senders ignored, the environment answer in each mode, 503 during a database outage, dashboard with measured data only, real operating mode refuses simulation |
| `DevBrokerTests` | 36 | Certificates (none, another authority, self-signed, expired, wildcard name: refused), password of the platform listener, every topic rule in both directions with real TLS connections, and the Mosquitto access files list the same topics as the code |
| `StructuredScriptsTests` | 3 | The numbered SQL scripts and the EF Core migrations give the same schema; the scripts can be run twice; the validation scripts find a missing index |
| `DataSourceTests` | 6 | Each sensor source reports its name; an unknown or failing source produces nothing instead of generated data |

Console: 79 unit tests passed (`npx ng test --watch=false`), 7 of them new (labels of the environment indicator in
every state, a Hindi text for every label, the health indicator during a database outage).

## 2. Database

| Check | Result |
|-------|--------|
| `01_database_setup` scripts, run twice | Role and database created the first time, nothing changed the second time; time zone UTC and lock timeout set |
| Scripts `02_tables` to `06_views`, baseline, reference data, run twice into an empty database | No error in either pass. 36 tables and the migration history, 1 view, 105 indexes, 65 foreign keys, 16 permissions, 51 settings, 5 migrations recorded |
| `09_validation` | `OK: all 37 tables and views exist`, `OK: all 105 indexes exist`, `OK: all 65 foreign keys exist`. With one index dropped on purpose: `ERROR: Missing indexes: ix_audit_logs_action`, exit code 3 |
| Migration scripts `0001` to `0005` on a database built from the numbered scripts | No error, nothing to do |
| API on that database with `Database:MigrateOnStartup=false` and `ConnectionStrings:DefaultConnection` | Started, `/health/ready` 200, sign-in works |
| API on an empty database with migrations on (second installation, password authentication string) | 5 migrations applied, reference data loaded, `/health/ready` 200 |
| All 40 SQL files scanned for comparisons with a bare `NULL` and for `$1`-style placeholders (a SQL editor can silently replace those) | None found. The schema has no functions, so there is no function text that could have been altered |
| Statements that drop or delete | None in any script |

## 3. The real device, step by step

Read from the database of the installation (`deployment_history`, `rollback_history`, `inference_telemetry`,
`device_telemetry`, `audit_logs`).

| Time (UTC) | What happened | Evidence |
|-----------|---------------|----------|
| 05:15:59 | Device registered with a one-time token; certificate issued, valid until 18 Mar 2027 | `devices.registered_at`, `device_certificates`: Active |
| 05:16:00 | First resource sample; data source reported as `System` | `device_telemetry`, `devices.data_source` |
| 05:16:02 | Agent connected to the broker with its certificate | agent log |
| 05:26:16 | Platform restarted on purpose. No confirmation of an upload within 15 s: the agent sent it over HTTPS and stayed there for 5 minutes | agent log |
| 05:50:07.358 | Rollout of `workstation-health 1.0.0` started (trained on 6,259 samples the agent had recorded on this PC; approved by a second user) | `campaign.started` |
| 05:50:07.645 - 05:50:08.045 | Device: downloading, verifying the signature, installing, health check passed, active. 0.69 s from start to active | 5 `target.progress` rows written by the device |
| 05:51:12 | Health window closed: 190 inferences, 0 failed, p95 latency 0.23 ms. Rollout **Successful** | `health.evaluated` Pass |
| 05:52:15.837 | Deliberately wrong version 1.0.1 active (trained on the same samples scaled to a tenth; it passed the platform's own test, because that test uses the model's own reference data) | `target.progress` Healthy |
| 05:52:52.798 | Platform: `Anomaly rate 100 % exceeds limit 50 %` after 82 inferences. Rollout failed, rollback command sent | `health.evaluated` Fail, `target.rollback_sent` |
| 05:52:52.903 | Device reports version 1.0.0 active again | `target.progress` RolledBack |
| 05:52:52.918 | Rollback completed: **120 ms** after the fault was found, 37.1 s after the wrong version became active | `rollback_history.duration_ms` = 120 |
| 06:09:47 - 06:10:55 | Version 1.1.0 (10,774 samples, disk column left out, see section 6): 202 inferences, 0 failed. **Successful** | `campaign.succeeded` |
| 06:11:45.051 | Deliberately wrong version 1.1.1 active | `target.progress` Healthy |
| 06:12:25.939 - 06:12:25.970 | Fault found after 110 inferences; rollback to 1.1.0 completed **30 ms** later, 40.9 s after the wrong version became active | `rollback_history.duration_ms` = 30 |

Totals of the installation at 06:13: 4 rollouts (2 successful, 2 rolled back), 133 inference windows with 5,145
inferences, all with data source `System`, 0 failed inferences; 103 resource samples; 82 audit entries, all with
outcome success (sign-ins, token, registration, uploads, packaging, signing, verification, tests, releases, approvals
by a second user, rollouts).

## 4. Rollback time

Target of the brief: a failed update is recovered within 2 minutes.

| Run | Device had a previous version | Wrong version active until fault found | Fault found until previous version active | Stored duration | Within 120 s |
|-----|------------------------------|----------------------------------------:|-------------------------------------------:|----------------:|--------------|
| 1.0.1 on `ws-realenv-01` | yes, 1.0.0 | 37.0 s | 0.12 s | 120 ms | yes |
| 1.1.1 on `ws-realenv-01` | yes, 1.1.0 | 40.9 s | 0.03 s | 30 ms | yes |
| 1.0.0 on `ws-localcheck-01` (section 6) | no: the version was switched off | about 30 s | 0.24 s | 237 ms | yes |

The first column is the time the health rule needs to see enough inferences (at least 50); the second is the command
reaching the device over MQTT and the device switching. One device, one PC, broker and platform on the same machine:
a network between them will add its delay to the second column.

## 5. Console during a database outage

Connections to the installation's database were closed on the PostgreSQL server (`ALLOW_CONNECTIONS false`, existing
sessions ended) while a user was signed in, and opened again afterwards. Run three times with the same result.

| Observation | Result |
|-------------|--------|
| Indicator in the top bar | `REAL ENVIRONMENT` before; `DATABASE DISCONNECTED` 11.9 to 12.9 s after the database went away |
| Panel of the indicator | "Nothing can be read or saved until the database is back. No stored or made-up figures are shown in its place." Database: not reachable. Broker: still connected. No statement about the simulation setting, which cannot be read then |
| Health indicator | "Action required" |
| Device list | "This information could not be loaded. The database is not reachable. Nothing was read or changed." with a button to try again; 0 rows shown |
| API calls during the outage | `/api/devices`, `/api/deployments`, `/api/device-classes`, `/api/device-groups`, `/api/approvals`, `/api/notifications/unread-count`, `/api/telemetry/stream`: all 503. `/api/system/environment`: 200 with `database.connected = false` |
| Sign-in during the outage | Refused, with a message that the database is not reachable and nothing was read or changed |
| After the database was opened again | Sign-in works, indicator `REAL ENVIRONMENT` at once, device list shows the device |

Two defects were found by this check and corrected: the panel had said "Simulation: not allowed" during the outage,
and the health indicator had kept showing "All systems healthy".

## 6. An unplanned result: a good model was rolled back

On the second installation the first rollout of version 1.0.0 ended `RolledBack` with `Anomaly rate 100 %`, although
the same training file had passed on the first installation about twelve minutes earlier.

The cause is in the data, and the platform behaved as designed. The recording covered 20 minutes in which the disk was
between 16.25 and 17.14 % full. Building the programs for the second installation filled it to 18.4 %. For the model
that value is far outside anything it had seen. The first installation shows the same from the other side: version
1.0.0 flagged 0 of 517 inferences from 05:50 to 05:52, then more every minute, and all of them from 05:58.

A version trained on the longer recording (48 minutes, 9,561 samples) without the disk column passed on the second
installation (184 inferences, 0 failed) and, trained again, on the first (202 inferences, 0 failed, 1 anomaly in 557
inferences afterwards). The setup guide and the list of limitations now say this.

## 7. The setup guide was followed from nothing

`scripts/local/setup.sh` (twice), `build.sh`, `start-platform.sh`, `start-broker.sh`, `enrol-device.sh`,
`start-agent.sh`, `check.sh` and `publish-model.sh` were run for a new folder and a new database. Result:
`"mode":"Real"`, database connected, broker connected, one device with data source `System`.

One defect was found and corrected on the way: the device certificate authority was created only when the first
device registered, so the broker could not be started directly after the platform. The platform now creates it at
start when the broker is enabled.

## 8. Not tested, and mistakes made

| Item | State |
|------|-------|
| PostgreSQL 18 | Not installed on the development machine. Everything ran on 17.5 |
| Mosquitto, Docker Compose, `docker-compose.yml` in the root | Not run: no Docker and no Mosquitto on the development machine. The broker rules were tested with the development broker; the Mosquitto files are only compared with those rules |
| A Linux gateway, the systemd unit | Not run. The real device was a Windows PC |
| A device on another machine, over a network | Not run in this phase. Both installations had platform, broker and device on one machine |
| Sensor source `mqtt` with real industrial sensors | Unit tests only |
| More than one real device; load | Not run in this phase. The load test of the earlier report used generated data |
| Vault, MinIO, cosign | Not run, as before |
| Process logs of the first installation, 05:15 to 06:07 | Lost: a clean-up command of the test run copied the second installation's log files over them. The figures of this report come from the database and from test runs, not from those files; the log lines quoted in section 3 (broker connection, HTTPS fall-back) were read before the loss and cannot be shown again |
| Console tests on Windows | `npx ng test` fails with "Vitest failed to find the runner" when started from a path with a lower-case drive letter; from `D:\...` all 79 pass. Not a defect of the tests, but easy to run into |
