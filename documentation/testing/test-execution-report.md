# Test execution report

Date: 2026-12-17. Every figure was measured on this day. Times are UTC.

## Summary

| Target of the brief | Target | Measured | Result |
|---------------------|--------|----------|--------|
| Deploy to the simulated fleet | 30 min | 10 devices in 39 s, including the check of the first device | Met |
| Recovery of failed updates | 100%, within 2 min | Six of six faulty rollouts restored, each in 0.3 s or less after the fault was found | Met |
| Less data sent to the centre | 80% | 91.6% | Met |
| Device classes | 2 | Two classes in every run; native agent built and started on x64 and ARM64 machines | Met |

## Automatic tests

| Suite | Tests | Result |
|-------|------:|--------|
| Domain rules | 74 | Passed |
| Packages and files | 28 | Passed |
| Database and security services | 30 | Passed |
| API | 72 | Passed |
| Edge agent | 28 | Passed |
| Console | 33 | Passed |
| **Total** | **265** | **Passed, none skipped** |

## Demonstration with ten agents

Local run on one Windows PC, 11:12, approvals by a second user switched on.

| Step | Expected | Measured |
|------|----------|----------|
| 1 Package and sign | Signature verified, version released, model tested | 3 versions; false alarms in the model test: 0% for the good version, 100% for the faulty one |
| 2 Rollout 10%, then 100% | 10 devices within 30 min | 1 device first, then 10 of 10 after 40 s |
| 3 Faulty version | Rollback within 120 s | Found after 19 s, rollback took 0.1 s. Only 1 device ever received it |
| 4 Lost connection | Nothing lost | Every interval has data; the oldest result waited 121 s on the device |
| 5 Latency and drift | Visible | Mean latency 0.16 ms over 234,527 requests; 7 inputs reported as drifting |
| Data transfer | At least 80% less | 91.6% less |

## Browser

| Check | Result |
|-------|--------|
| All 29 pages in English, light, 1440 px | No page error, no failed call, nothing wider than the window |
| The same in Hindi, dark, 390 px | Same |
| Main work with two users (`e2e/flows.mjs`) | Passed in 72 s: upload to release in 2 s, approved rollout on 10 devices, faulty version rolled back, document, anomaly verdict, report, organisation, setting, user with one role |

## Load

`scripts/load-test.mjs`, 50 devices and 10 console users for 60 s. API, PostgreSQL 17 and the load generator shared one PC with 4
processor cores. Every device sent without a pause, which a real one never does.

| Call | Calls | Per second | Median | 95% below | 99% below |
|------|------:|-----------:|-------:|----------:|----------:|
| Inference results, 6 windows | 8,069 | 134.5 | 175 ms | 267 ms | 332 ms |
| Device measurements, 6 samples | 8,069 | 134.5 | 174 ms | 261 ms | 318 ms |
| Dashboard | 200 | 3.3 | 180 ms | 335 ms | 445 ms |
| Device list | 202 | 3.4 | 187 ms | 269 ms | 383 ms |
| Campaign list | 201 | 3.4 | 252 ms | 361 ms | 387 ms |
| Model performance | 203 | 3.4 | 297 ms | 481 ms | 532 ms |

No call was refused or failed. The platform stored 807 result windows per second. One device sends one window every ten seconds, so
this equals the traffic of about 8,000 devices. It does not prove that 8,000 connections work at the same time.

## Complete installation in CI

GitHub Actions run [50041206170](https://github.com/rahul23-26/Device_Monitoring/actions/runs/50041206170), 17 Dec 2026:

| Job | Result |
|-----|--------|
| backend (unit, database and API tests) | Passed |
| python (training, export, inference service) | Passed |
| agent, linux-x64 and linux-arm64 (Native AOT build, agent tests) | Passed |
| console (unit tests, build, browser checks) | Passed |
| platform, arm64 (Docker Compose installation, demo, backup and restore) | Passed |
| platform, x64 | Failed at the step "Install with Helm on Kubernetes"; every step before it (Compose installation, demo, backup, restore) passed |

Open: the Helm step on the x64 runner. The chart installs on the arm64 runner, so the chart itself is not the cause; the step log must be read on the next run.

## Real database and real device (18 Dec 2026)

The runs above used generated data. On 18 Dec 2026 the platform was run on a PostgreSQL database built from the
scripts in `database/`, with a real device that sends measured data over MQTT. The results are in
[real-environment-test-report.md](real-environment-test-report.md). In short:

| Check | Result |
|-------|--------|
| Automatic tests on the final code | 295 backend and 79 console tests passed, none failed, none skipped |
| Real device, measured data only | 133 inference windows and 103 resource samples stored, none simulated |
| Rollout to the real device | Two versions installed after signature and checksum were verified on the device |
| Automatic rollback on the real device | Three of three; previous version active 0.03 s, 0.12 s and 0.24 s after the fault was found |
| Console during a database outage | `DATABASE DISCONNECTED` after 12 to 13 s; no figures shown; data calls answer 503 |

The figures of the table "Automatic tests" above are those of 17 Dec 2026.

## SQL files

All migrations and seed files were searched for comparisons with a bare `NULL` and for `$1`-style placeholders: none found.

## Not tested

- Installation on the target server.
- Vault, MinIO and the cosign tool; the GitLab pipeline.
- TFLite on an agent in the fleet. The inference service that runs it has its own tests.
- Real sensors in the runs of 17 Dec 2026: all data there is generated. The run of 18 Dec 2026 used one real device
  (a Windows PC that measures itself); PostgreSQL 18, Mosquitto, Docker Compose, a Linux gateway and a device on
  another machine were not run. See the last section of the real-environment report.
