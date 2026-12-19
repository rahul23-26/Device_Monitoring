# Universal Edge AI Deployment Framework

SARJAN 2.0 - Use Case 31. A standalone, production-grade platform to package, sign, deploy, monitor and
roll back AI models (ONNX / TFLite) on heterogeneous Linux edge gateways, with staged OTA rollouts,
automatic rollback, offline buffering and a central Angular console.

## Status

| Phase | State |
|-------|-------|
| 1 Architecture | Approved 2026-12-17 |
| 2 Database design and migrations | Delivered (`documentation/sdlc/phases/phase-02-database.md`) |
| 3 Backend setup and authentication | Delivered, 100 tests green (`documentation/sdlc/phases/phase-03-backend-auth.md`) |
| 4 Model packaging and signature verification | Delivered, 136 tests green (`documentation/sdlc/phases/phase-04-model-packaging.md`) |
| 5 Edge agent and AI services | Delivered, 156 tests green (`documentation/sdlc/phases/phase-05-edge-agent.md`) |
| 6 Device fleet management | Delivered, 169 tests green (`documentation/sdlc/phases/phase-06-device-fleet.md`) |
| 7 Staged rollout and automatic rollback | Delivered, 177 tests green (`documentation/sdlc/phases/phase-07-rollout-rollback.md`) |
| 8 Telemetry, device health and drift | Delivered, 194 tests green (`documentation/sdlc/phases/phase-08-telemetry-drift.md`) |
| Demo rehearsal: five jury steps with 10 agent processes | Passed, 206 tests green (`documentation/testing/demo-rehearsal-report.md`) |
| 9 Console | Delivered, 25 unit tests and browser checks green (`documentation/sdlc/phases/phase-09-console.md`) |
| 10 Common modules, integration and load tests | Delivered, 232 backend and 33 console tests green (`documentation/sdlc/phases/phase-10-common-modules-and-tests.md`) |
| 11 Containers, server installation, CI/CD | Delivered; installation on the target server open (`documentation/sdlc/phases/phase-11-deployment.md`) |
| 12 Documentation | Delivered |
| 13 Real database and real device | Delivered; run with a real device on PostgreSQL 17.5, see `documentation/testing/real-environment-test-report.md` (`documentation/sdlc/phases/phase-13-real-database-and-device.md`) |

Build: `dotnet build EdgeAI.slnx` (requires the .NET 10 SDK, see `documentation/deployment/environment-prerequisites.md`).
Install on a server: `documentation/deployment/deployment-guide.md`. All 34 modules: `documentation/modules/module-catalogue.md`.

## Run it with Docker, demo data included

Needs Docker (Docker Desktop on Windows, with Git Bash for these commands). From a fresh clone of `main`:

```bash
cd infrastructure/docker
./setup.sh 192.168.1.20               # once, with the IP address of this machine: random secrets, certificates, .env
docker compose up -d --build --wait   # first time about 20 minutes
```

Console: `https://localhost/`, user `admin`, password in `infrastructure/docker/secrets/Bootstrap__AdminPassword`.
The first start loads the demo snapshot (`infrastructure/docker/demo-data/`): devices, trained models, deployments, readings
and users of the demo platform. No secret is in the repository; `setup.sh` creates them for each installation.
Details, Windows notes and how to start empty: [deployment guide, section A](documentation/deployment/deployment-guide.md#a-docker-compose).

## Deploy it on a portal that publishes one port

`docker-compose.prod.yml` is for a deployment portal that clones the repository and starts it itself: profile `prod`, one
service publishes `${PORT}` over plain HTTP, and nothing is prepared by hand. The same command works on any machine with Docker:

```bash
PORT=8080 docker compose --env-file .env.prod -f docker-compose.prod.yml --profile prod up -d --build
```

Console: `http://localhost:8080/`, user `admin`. The first start creates the secrets of the installation, loads the demo
snapshot and starts ten simulated gateways. Sign-in and what differs from the full installation:
[deployment guide, section D](documentation/deployment/deployment-guide.md#d-deployment-portal-one-published-port).

## Run it locally with a real database and a real device

No Docker needed: your PostgreSQL server, the API with the console, an MQTT broker, and the edge agent on the same
machine as a real device that measures the machine itself. Nothing generates data. Each step with its expected
output and the problems you may meet: `documentation/deployment/local-real-environment.md`.

```bash
# 1  Settings (no secrets in this file). Needs .NET SDK 10, PostgreSQL 17 or 18 with psql, Node.js 22, OpenSSL, bash.
cp .env.example .env                 # edit EDGEAI_HOME, PGHOST, PGPORT, PG_ADMIN_USER, APP_DB, APP_ROLE, DEVICE_CODE
set -a; . ./.env; set +a             # repeat in every new terminal

# 2  Folders, TLS certificate, random secrets, login role and empty database (database/01_database_setup)
scripts/local/setup.sh

# 3  Schema: created by the API at its first start. With SQL scripts instead: database/README.md, then MIGRATE=false below.

# 4  Programs and console
scripts/local/build.sh
(cd frontend/edge-ai-dashboard && npm ci && npx ng build)

# 5  Platform, in a terminal of its own.  Console: https://localhost:9443  user admin
scripts/local/start-platform.sh
curl -k https://localhost:9443/health/ready                    # Healthy

# 6  MQTT broker, in a terminal of its own
scripts/local/start-broker.sh

# 7  One-time enrolment token for the device
scripts/local/enrol-device.sh

# 8  Edge agent as a real device, in a terminal of its own
scripts/local/start-agent.sh

# 9  What the platform measured: database, broker, device, data source
scripts/local/check.sh                                         # "mode":"Real" ... data System

# 10 After 30 minutes of recording: train a model on the device's own data and roll it out
IGNORE=disk_used_pct scripts/local/publish-model.sh "$EDGEAI_HOME/agent/samples.csv" workstation-health 1.0.0 "$DEVICE_CODE"

# 11 A deliberately wrong version is rolled back automatically; the duration is stored
node scripts/local/make-wrong-samples.mjs "$EDGEAI_HOME/agent/samples.csv" "$EDGEAI_HOME/models/samples-wrong.csv"
IGNORE=disk_used_pct scripts/local/publish-model.sh "$EDGEAI_HOME/models/samples-wrong.csv" workstation-health 1.0.1 "$DEVICE_CODE"
sleep 70; scripts/local/check.sh                               # 1.0.1 -> 1.0.0  Auto ... within limit: true
```

The first password of `admin` is in `$EDGEAI_HOME/run.env` (`ADMIN_PASSWORD`); change it after the first sign-in.
On a server use Docker Compose instead: `infrastructure/docker/setup.sh <host>`, then `docker compose up -d --build --wait`.

## Branches

| Branch | Content |
|--------|---------|
| `main` | Integrated releases (pull requests only) |
| `developement-backend` | `src/` (.NET 10 API, workers, edge agent), `ai-services/`, `database/`, `infrastructure/`, `documentation/` |
| `devlopment-frontend` | `frontend/edge-ai-dashboard` (Angular 21) |

The architecture documents and the OpenAPI contract are kept identical on both development branches.

## Documentation index

| # | Document | Location | Status |
|---|----------|----------|--------|
| 1 | Project overview | this README, `documentation/architecture/01-problem-understanding.md` | Done |
| 2 | Problem statement | `documentation/architecture/01-problem-understanding.md` | Done |
| 3 | Functional requirements | `documentation/architecture/07-traceability-matrix.md` | Done |
| 4 | Non-functional requirements | `documentation/architecture/01-problem-understanding.md` section 4 | Done |
| 5 | Software architecture | `documentation/architecture/02-solution-architecture.md` | Done |
| 6 | Database ER diagram | `documentation/database/er-diagram.md`, column level: `documentation/database/schema.md`, scripts: `database/README.md` | Done |
| 7 | API documentation | `documentation/api/api-catalog.md`; MQTT topics: `documentation/api/mqtt-topics.md` | Done |
| 8 | Module-wise technical documentation | `documentation/modules/module-catalogue.md` | Done |
| 9 | Deployment guide | `documentation/deployment/deployment-guide.md`; one machine with a real database and device: `documentation/deployment/local-real-environment.md`; pipeline and deployment with Jenkins: `infrastructure/jenkins/README.md` | Done |
| 10 | Environment setup guide | `documentation/deployment/environment-prerequisites.md` | Done |
| 11 | Security architecture | `documentation/security/security-architecture.md` | Done |
| 12 | Testing strategy | `documentation/testing/testing-strategy.md` | Done |
| 13 | Test execution report | `documentation/testing/test-execution-report.md`; with a real database and device: `documentation/testing/real-environment-test-report.md` | Done |
| 14 | User manual | `documentation/user-manual/user-manual.md` | Done |
| 15 | Demo execution guide | `documentation/testing/demo-execution-guide.md` | Done |
| 16 | SDLC documentation | `documentation/architecture/05-timeline-and-phases.md`, phase reports in `documentation/sdlc/phases/` | Done |
| 17 | Known limitations and future enhancements | `documentation/limitations.md` | Done |

Also: decisions and assumptions (`00-decisions-and-assumptions.md`), project structure (`03-`),
technology justification (`04-`), risks (`06-`), traceability (`07-`).
