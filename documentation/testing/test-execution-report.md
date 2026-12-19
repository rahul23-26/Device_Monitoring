# Test execution report

Date: 2026-12-17. Every figure was measured on this day, except in the sections that name their own date. Times are UTC.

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

## Complete installation in the pipeline (19 Dec 2026)

Since 19 Dec 2026 the pipeline runs on Jenkins (`Jenkinsfile`, [infrastructure/jenkins](../../infrastructure/jenkins/README.md)).
GitHub Actions is switched off in both repositories. Its last run is listed here as well, because only that workflow
covers ARM64 machines and the installation on Kubernetes.

### Jenkins, job `edgeai`, run 1

Commit 539a685, 11:11 to 12:29, result SUCCESS. Jenkins ran in Docker on a developer PC with its own Docker engine.
The run took 77 min 30 s because no image and no package was cached; most of the time went into downloads and image builds.

| Stage | What ran | Result | Time |
|-------|----------|--------|-----:|
| Backend | Build with 0 warnings; 402 tests in six test projects, on PostgreSQL 18; no package with a known vulnerability | Passed | 16 min 48 s |
| Agent | Image of the native agent for linux-x64 built and started; the agent names its version, 0.3.1 | Passed | 6 min 8 s |
| AI services | Training, ONNX and TFLite export, 6 tests of the inference service | Passed | 14 min 53 s |
| Console | 80 tests, production build, no package with a known vulnerability | Passed | 5 min 55 s |
| Platform | The installation as documented, see the next table | Passed | 32 min 32 s |
| Deploy | Not run. It runs only when a run is started with the parameter `DEPLOY` | - | - |

Steps of the stage Platform:

| Step | Measured | Result |
|------|----------|--------|
| Install | Three images built, every service healthy | Passed |
| Browser and device entry | Six checks: redirect to HTTPS, console, readiness, and three refusals without sign-in or certificate | Passed |
| Demonstration | Five of five steps. 10 of 10 gateways in 37 s; faulty version found after 18 s and rolled back in 0.1 s; 0.19 ms mean latency over 26,485 requests; drift found after 55 s; 91.9% less data than the raw sensor data | Passed |
| Devices used the broker | 11 device sessions | Passed |
| Backup and monitoring | Backup written; Prometheus reads the API and the gateway | Passed |
| Restore | 10 devices, 3 rollouts and 30 rollout targets back after the rows were deleted | Passed |
| Scan images and repository | No critical vulnerability with a fix in the images `api`, `console` and `fleet`; no secret in the repository | Passed |
| Start again from the demo snapshot | 12 devices, 39 model versions, 27 rollouts loaded; 10 gateways online in 2 classes, nine of them enrolled again under the code the snapshot knows | Passed |

### Jenkins, job `edgeai`, runs 2 to 9

All on 19 Dec 2026, on the same developer PC. The images and packages were cached from run 1 on, so a run takes 18 to 32 minutes.

| Run | Commit | Start | Result | Time | Note |
|----:|--------|-------|--------|-----:|------|
| 2 | e0cbe61 | 17:59 | Passed | 18 min 13 s | 402 tests |
| 3 | f70aad2 | 18:17 | Failed in Backend | 8 min 28 s | One test failed, see below |
| 4 | f70aad2 | 18:25 | Passed | 31 min 36 s | The same commit as run 3; 402 tests |
| 5 | ad95449 | 18:57 | Passed | 27 min 53 s | 403 tests; the agent names its version, 0.3.2 |
| 6 | ad95449 | 19:25 | Passed, with the stage Deploy | 24 min 7 s | Started with the parameter `DEPLOY`, see below |
| 7 | 329ed1f | 19:49 | Passed | 21 min 45 s | 408 tests |
| 8 | be0c9a9 | 20:11 | Failed in Backend | 11 min 43 s | One test of 408 failed, see below |
| 9 | c223699 | 20:27 | Passed, with the stage Deploy | 21 min 20 s | 408 tests; started with the parameter `DEPLOY` |

The two failed runs. In both, the product was not at fault: a test looked at a value a moment too early, and this showed only while the PC was busy.

| Run | Test | What happened | Correction |
|----:|------|---------------|------------|
| 3 | `AdapterRunnerTests`, a device that disappears and returns | The test read its list of received readings while the runner added to it: "Collection was modified" | The test hands out a copy of the list (commit ad95449). Run 4 passed on the unchanged product code |
| 8 | `UniversalRegistryApiTests`, an adapter reads a device | The runner stores a read first and counts it afterwards. The test asked for the count right after the readings were stored and got a count below 3 | The test waits for the count, up to 10 s (commit c223699). Run 9 passed |

The stage Deploy in run 6 was a rehearsal: no deployment server was configured, so the stage installed `docker-compose.prod.yml` in the Docker engine of Jenkins itself.
It took 40 s and ended with "Platform ready: http://docker:8080/health/ready answers with 200".
After that run the deploy script was changed (commit be0c9a9): a deployment has its own Compose project, `edgeai-prod`, and a rehearsal removes itself after the check.
Run 9 ran that version: the stage took 39 s, the platform answered with 200, and afterwards no container and no volume of `edgeai-prod` was left in the engine.

### GitHub Actions, last run before it was switched off

Run [50478603810](https://github.com/rahul23-26/Device_Monitoring/actions/runs/50478603810), commit 0bfc3fc, 10:53 to 11:05: all seven jobs passed.

| Job | Result |
|-----|--------|
| backend (unit, database and API tests) | Passed |
| python (training, export, inference service) | Passed |
| agent, linux-x64 and linux-arm64 (Native AOT build, agent tests) | Passed |
| console (unit tests, build, browser checks) | Passed |
| platform, x64 (Docker Compose installation, demo, backup, restore, scans, start from the demo snapshot, Helm on Kubernetes) | Passed |
| platform, arm64 (the same steps without Helm; the workflow runs the Helm step only on x64) | Passed |

The step "Install with Helm on Kubernetes" failed in run [50041206170](https://github.com/rahul23-26/Device_Monitoring/actions/runs/50041206170) of 17 Dec 2026. It passed in this run.
Four runs before it failed at the step "Demonstration": a fresh installation loads the demo snapshot, whose ten gateways
already held certificates, so the simulated fleet could not register. Since commit 233b184 the fleet enrols such gateways again,
and the step "Start again from the demo snapshot" tests this in both pipelines.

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
- The stage Deploy of the Jenkins pipeline against a deployment server, and Jenkins on that server: every run of 19 Dec 2026 was on a developer PC,
  and the stage ran only as a rehearsal in the Docker engine of Jenkins (runs 6 and 9).
- ARM64 and Kubernetes in Jenkins: its pipeline builds for x64 and installs with Docker Compose only.
- Vault, MinIO and the cosign tool; the GitLab pipeline.
- TFLite on an agent in the fleet. The inference service that runs it has its own tests.
- Real sensors in the runs of 17 Dec 2026: all data there is generated. The run of 18 Dec 2026 used one real device
  (a Windows PC that measures itself); PostgreSQL 18, Mosquitto, Docker Compose, a Linux gateway and a device on
  another machine were not run. See the last section of the real-environment report.
