# Module catalogue

The brief lists 34 modules: five of the use case and 29 common ones. This page says what each one does, where its code is and
what proves that it works. Paths are relative to `src/` unless they start with another folder. `console` stands for
`frontend/edge-ai-dashboard/src/app/` on the branch `devlopment-frontend`.

State: **Works** = implemented and covered by a passing test. **Partly** = the gap is named in the row.

## Modules of the use case

| # | Module | What it does | Code | Proof | State |
|---|--------|--------------|------|-------|-------|
| DOM-01 | Model packaging | Checks an ONNX or TFLite file, builds a reproducible package with manifest and checksums, signs it with ECDSA P-256 and verifies it again | `EdgeAI.Application/Models`, `EdgeAI.Shared/Packaging`, `EdgeAI.Infrastructure/Signing` | `PackageSecurityTests`, `ModelsApiTests`, demo step 1 | Works |
| DOM-02 | Edge agent | Native program without .NET on the device. Registers, downloads, verifies, installs, runs the model, stores results while offline | `EdgeAI.EdgeAgent`, `ai-services/model-inference` (TFLite) | `EdgeAI.EdgeAgent.Tests`; CI builds and starts it on x64 and ARM64 machines | Works. TFLite is tested in the inference service, not yet inside the demo fleet |
| DOM-03 | Device fleet manager | One-time enrolment tokens, own certificate per device, inventory, groups, classes, configuration, online state | `EdgeAI.Application/Devices` | `DevicesApiTests`, `CommandChannelTests` | Works |
| DOM-04 | Rollout manager | 10% of the devices first, health check, then all; automatic rollback | `EdgeAI.Application/Deployments` | `RolloutApiTests`, `CampaignStateMachineTests`, demo steps 2 and 3 | Works |
| DOM-05 | Telemetry and drift | Latency, errors, resources; drift of sensor data against the training data (PSI); alerts | `EdgeAI.Application/Telemetry`, `EdgeAI.Infrastructure/Telemetry` | `TelemetryApiTests`, demo steps 4 and 5 | Works |

## Common modules

| # | Module | What it does | Code | Proof | State |
|---|--------|--------------|------|-------|-------|
| 1 | Identity and access | Sign-in with Argon2id, short access token, refresh token that changes on every use, lockout | `EdgeAI.Application/Auth`, `EdgeAI.Infrastructure/Security` | `AuthApiTests`, `PasswordAndTokenTests` | Works. Single sign-on through Keycloak is not connected |
| 2 | Users, organisations, tenants | Users of an organisation see only its devices, groups, rollouts and figures | `EdgeAI.Application/Users`, `Organisations`; filters in `EdgeAiDbContext` | `PlatformApiTests` (organisation tests) | Works. The model registry is shared by all organisations |
| 3 | Roles and permissions | 16 permissions, 5 built-in roles, own roles. Checked by the server on every call | `EdgeAI.API/Authentication`, `database/07_seed_data/001_*` | `AuthApiTests`, `ModelsApiTests` | Works |
| 4 | Master and reference data | Device classes, permissions, roles and settings from repeatable seed files | `database/07_seed_data` | `SchemaIntegrityTests` | Works |
| 5 | Configuration and feature flags | Settings with type check and audit; optional functions can be switched off at run time | `EdgeAI.Application/SystemConfig` | `PlatformApiTests` (flags) | Works |
| 6 | Audit trail | Who did what, when, from where, with which result. No change or delete function | `EdgeAI.Application/Audit` | `AuthApiTests`, `RolloutApiTests` | Works |
| 7 | Notifications | Alerts for rollouts, rollbacks, drift, health, offline devices and approvals | `EdgeAI.Application/Notifications` | `TelemetryApiTests`, `PlatformApiTests` | Works in the console and by webhook. No e-mail or SMS |
| 8 | Files and documents | Files attached to a model, a device or a rollout, with type check and checksum | `EdgeAI.Application/Documents` | `PlatformApiTests`, `e2e/flows.mjs` | Works. No virus scan |
| 9 | Workflow and approval | A rollout starts only after a second person agreed; changing it cancels the approval | `EdgeAI.Application/Approvals` | `PlatformApiTests`, demo steps 2 and 3 | Works |
| 10 | Localization | English and Hindi | console `core/texts.hi.ts` | `e2e/screens.mjs ... hi` | Partly: menus, titles, states and figures are translated, longer explanations are not |
| 11 | Reports and export | Seven reports as CSV files for a chosen period | `EdgeAI.Application/Reports` | `PlatformApiTests`, `e2e/flows.mjs` | Works |
| 12 | Dashboards | 12 live figures, charts for latency, errors, resources and drift | console `features/dashboard`, `features/monitoring`, `shared/charts.ts` | `e2e/screens.mjs` | Works |
| 13 | Administration console | 27 screens | console `features` | 33 unit tests, `e2e/*` | Works |
| 14 | Help and guidance | Steps for the tasks of the user's own roles, glossary | console `features/account/help.ts`, `documentation/user-manual` | `platform.spec.ts` | Works |
| 15 | API gateway | Kong: one public entry, TLS, limit per address, request numbers | `infrastructure/docker/kong` | CI job `platform` | Works |
| 16 | Connectors | Signed HTTPS messages to other systems, repeated after a failure, private addresses refused | `EdgeAI.Application/Connectors`, `EdgeAI.Infrastructure/Messaging/WebhookSender.cs` | `PlatformApiTests` | Works |
| 17 | Data ingestion | Batches from devices; a repeated batch is stored once; bad rows do not block good ones | `EdgeAI.Application/Telemetry/TelemetryIngestService.cs` | `TelemetryApiTests`, load test | Works |
| 18 | Event streaming | MQTT between platform and devices, server-sent events to the browser | `EdgeAI.Infrastructure/Messaging`, `infrastructure/docker/mosquitto` | `CommandChannelTests`; CI counts the broker sessions | Works. Kafka is not used, see [limitations](../limitations.md) |
| 19 | Scheduler and jobs | Rollouts, presence, health, drift, retention, reviews, webhooks; state visible in the console | `EdgeAI.API/Workers`, `SystemConfig/Platform.cs` | `PlatformApiTests`, `/jobs` screen | Works |
| 20 | Model registry and serving | Versions with a fixed life cycle; serving happens on the devices | `EdgeAI.Application/Models` | `ModelsApiTests` | Works |
| 21 | Evaluation and benchmarking | Runs a version on generated normal and abnormal samples: separation, false alarms, speed. Can be required before release | `EdgeAI.Application/Evaluations`, `EdgeAI.Infrastructure/Inference` | `PlatformApiTests`, demo step 1 | Works for ONNX |
| 22 | AI observability and cost | Requests, errors, latency, data volume and cost per version, compared with a cloud service | `EdgeAI.Application/Reports` | `PlatformApiTests`, `/reports` screen | Works. Prices are assumptions in the settings |
| 23 | Human review | People judge reported anomalies; the share of confirmed ones is shown per version | `EdgeAI.Application/Reviews` | `PlatformApiTests`, `e2e/flows.mjs` | Works |
| 24 | Observability | Structured logs, metrics for Prometheus, Grafana dashboard, four alert rules | `EdgeAI.API/Program.cs`, `infrastructure/docker/prometheus`, `grafana` | CI job `platform` | Works |
| 25 | Security services | Certificate authority for devices, signing keys with rotation, secrets from files or Vault | `EdgeAI.Infrastructure/Security`, `Signing`, `Secrets` | `LocalCertificateAuthorityTests`, `LocalSigningKeyTests` | Works with local keys. The Vault adapters have not been run against a Vault server |
| 26 | CI/CD and release | Build, test, vulnerability and secret scan, complete installation, demonstration; on request it starts the tested version with `docker-compose.prod.yml` | `Jenkinsfile`, `infrastructure/jenkins`; `.github/workflows/ci.yml`, `.gitlab-ci.yml` | Jenkins job `edgeai`, GitHub run; results in the [test execution report](../testing/test-execution-report.md) | Works: the GitHub workflow passed with all seven jobs on 19 Dec 2026 (run 50478603810). Since that day the pipeline runs on Jenkins, with the same stages on one machine with Docker and without paid minutes, and GitHub Actions is switched off. The second processor type and Kubernetes are covered by the GitHub workflow only. The GitLab file has not been run |
| 27 | Deployment and infrastructure | Docker Compose for one server, Helm chart for Kubernetes | `infrastructure` | CI job `platform` | Works |
| 28 | Backup, recovery, retention | Daily database and file backup, restore script, deletion of old telemetry | `infrastructure/docker/backup.sh`, `restore.sh`; `MonitoringWorker` | CI steps "Backup and monitoring" and "Restore" | Works. Copies to another machine must be set up |
| 29 | Test automation | Unit, database, API, agent, browser, load and complete installation tests | `tests`, `scripts/load-test.mjs`, console `e2e` | [Test report](../testing/test-execution-report.md) | Works |
| 30 | AI assistant | A language model (Claude API, or the OpenAI API when the key is an OpenAI key) explains a campaign or rollback, judges whether a version is ready for release and briefs on the fleet. A chat on every page answers free questions from a snapshot of the platform data the person may read (fleet, devices, deployments, models, drift, errors, and the record on the page); it can only read. It sees only the platform's own records, answers in a fixed JSON shape, and every answer is stored with its token use and cost. Off without a key or with the flag `feature.assistant` | `EdgeAI.Application/Assistant`, `EdgeAI.Infrastructure/Assistant`, console `features/assistant` | `AssistantApiTests` (fake model), `OpenAiAssistantClientTests` | Works with both providers. Needs `Assistant__ApiKey` and outbound access to api.anthropic.com or api.openai.com |
| 31 | Universal devices | Devices with and without the agent in one registry: categories and types as data, projects, gateways, capabilities with origin, adapters (Modbus, MQTT, HTTP), canonical readings, mapping to model inputs, compatibility in five results, one error form. Status per requirement: [universal devices](../integration/universal-devices.md) | `EdgeAI.Integration`, `EdgeAI.Application/Registry`, `EdgeAI.API/Workers/AdapterHost.cs`, console `features/registry` | `EdgeAI.Integration.Tests`, `UniversalRegistryApiTests`, `RuntimeSupportTests`, console `registry*.spec.ts` | Partly: running a model on a gateway for another device is not built |
| 32 | Automatic training | Every device trains a model of its own readings (a reading every 10 s, retrained daily), tests it against the model in use on its newest readings and sends a better one as ONNX; the platform signs, tests it on the device's real readings and rolls it out to that device with automatic rollback, without approval. Devices of one class with the same readings get a shared model trained on the platform, without inputs that describe the machine; a person distributes it. Every run is tied to device, class, category, input schema and model version. [Automatic training](automatic-training.md) | `EdgeAI.EdgeAgent/Training`, `EdgeAI.Shared/Training`, `EdgeAI.Application/Training`, `EdgeAI.API/Workers/TrainingWorker.cs`, console `features/training` | `TrainingTests`, `TrainingApiTests`, console `training.spec.ts` | Works for anomaly detection (auto-encoder). Other model types are not trained automatically |

## How a module is built

Each module has the same shape, so a new one can copy an existing one:

1. **Entity and rules** in `EdgeAI.Domain`, without any framework.
2. **Service** with its data types and input checks in `EdgeAI.Application/<Module>`. It works on `IEdgeAiDbContext` and writes
   the audit entry.
3. **Table mapping** in `EdgeAI.Infrastructure/Persistence/Configurations` and a migration, exported to `database/08_migrations`.
4. **Controller** in `EdgeAI.API/Controllers`: address, permission, nothing else.
5. **Screen** in the console, with types generated from the API contract.
6. **API test** against a real PostgreSQL database.
