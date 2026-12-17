# 00 - Architecture Decisions and Assumptions

Project: Universal Edge AI Deployment Framework (SARJAN 2.0 - Use Case 31)
Phase: 1 - Requirement analysis and architecture design
Status: approved on 2026-12-17. Where the result differs from a decision (no Kafka, Valkey, Keycloak; own components instead of
Angular Material), [limitations](../limitations.md) and the phase reports say so.

Every decision below is stated before implementation, as required by Development Rule 15.
Each one can be changed during the approval review; the rest of the architecture documents
assume these decisions as written.

---

## A. Scope and boundaries

| ID | Decision / assumption | Rationale |
|----|-----------------------|-----------|
| A-01 | The system is fully standalone. No Amnex product source, database, API or live data is referenced, mocked or assumed. Integration points are exposed as versioned REST APIs and MQTT/Kafka topics only. | Spec section 1 (IMPORTANT block). |
| A-02 | All sensor data is synthetic. A Python generator and an in-agent simulated sensor source produce multivariate sensor streams (temperature, vibration, pressure, current). | Spec section 1; no client data. |
| A-03 | The sample AI model is an unsupervised anomaly detector (autoencoder-style reconstruction error, trained on synthetic "normal" data), exported to both ONNX and TFLite. A deliberately faulty version (wrong input shape) is also produced to drive the rollback demo. | Spec sections 1, 10 (steps 1, 8). |
| A-04 | Two device classes are supported from the start: `GATEWAY_X64` (industrial PC class gateway, both inference runtimes) and `GATEWAY_ARM64` (Raspberry-Pi class gateway, in-process ONNX only). | Spec modules 2 and 3; gives a real compatibility rule (TFLite is incompatible with ARM64 class). |

## B. Technology decisions

| ID | Decision | Rationale |
|----|----------|-----------|
| B-01 | Backend targets **net10.0** (LTS). Local machine currently has only the .NET 9.0.318 SDK; the .NET 10 SDK must be installed before Phase 3. All code is written for .NET 10 and will not be downgraded. | Spec section 2. Flagged in risks (R-01). |
| B-02 | PostgreSQL **18** is the target (Docker image `postgres:18`). Local machine has PostgreSQL 17. SQL and EF Core migrations will avoid 18-only features (for example `uuidv7()` is generated in the application via `Guid.CreateVersion7()`), so the same migrations run on 17 for local development and on 18 in containers. | Spec section 5; portability. |
| B-03 | Database naming: PostgreSQL `snake_case` for tables and columns (via `EFCore.NamingConventions`), mapped 1:1 to the PascalCase table names in the spec (for example `DeviceRegistry` -> `devices`, `ModelRegistry` -> `models`). The mapping is documented in the database design. | Avoids quoted identifiers everywhere in SQL; PostgreSQL convention. |
| B-04 | Primary keys are `uuid` (UUIDv7, time-ordered) for all entity tables; `bigint identity` for high-volume append-only tables (`inference_telemetry`, `device_telemetry`, `audit_logs`). | Index locality for time-series; opaque ids for API entities. |
| B-05 | Users authenticate with **locally issued JWT** (`POST /api/auth/login`, `/refresh`) backed by the `users` table (Argon2id password hashing, refresh-token rotation). **Keycloak** is integrated as an optional second JWT bearer authority (OIDC) with role claim mapping, enabled in the "full" infrastructure profile. | Spec requires both the login API and Keycloak; this satisfies both without duplicating the user model. |
| B-06 | Devices authenticate with **mTLS client certificates** issued by the framework's own CA (Vault PKI secrets engine in the full profile; a bootstrap CA generated at first run and stored in Vault KV in the dev profile). Enrollment uses a one-time enrollment token plus a CSR. No device JWTs. | Spec sections 3 (DOM-03) and 8. |
| B-07 | Model package signing uses **ECDSA P-256 over SHA-256** of the package manifest. This is the default algorithm of Sigstore Cosign, so the produced signature is verifiable with `cosign verify-blob --key`. The signing key lives in Vault (Transit engine in full profile; KV-held PEM in dev). Public keys are pinned on agents and rotatable. | Spec section 2 (Sigstore/Cosign), module 1. Interoperability is asserted only after the test in Phase 4 passes. |
| B-08 | Edge Agent is a **.NET 10 Worker Service published with Native AOT** for `linux-x64` and `linux-arm64`. ONNX inference runs **in-process** with `Microsoft.ML.OnnxRuntime`. TFLite inference runs through the **local Python inference runtime** (`ai-services/model-inference`, FastAPI, same host, loopback only), selected through an `IInferenceRuntime` abstraction. | Spec module 2 ("Native AOT or another approved implementation"); no production-grade TFLite binding exists for .NET. |
| B-09 | Offline buffering uses **SQLite** (`Microsoft.Data.Sqlite`, AOT-compatible) as a durable local queue with write-ahead logging. Sync uses batched uploads with client-generated batch ids for idempotency. | Spec module 2 (11, 12); survives agent restart, not just disconnection. |
| B-10 | **MQTT (Mosquitto, mTLS)** carries server -> device commands and device presence (Last-Will for instant Offline). **REST** carries device registration, package download and telemetry upload (batched, idempotent). **Kafka** decouples the telemetry API from database writes (API produces; a background consumer batch-inserts). **Valkey** holds presence cache, rate-limit counters, rollout locks and dashboard KPI cache. | Spec sections 2, 6 (REST telemetry endpoints are mandated), 9. |
| B-11 | Two infrastructure profiles: **`dev`** (PostgreSQL, Mosquitto, MinIO, Valkey, Vault-dev, API, workers, dashboard, AI services, simulated agents) and **`full`** (adds Kafka, Keycloak, Kong, Prometheus, Grafana, SonarQube, Trivy scan stage). The telemetry queue is abstracted (`ITelemetryQueue`): Kafka implementation in `full`, in-process bounded channel in `dev` and tests. | Keeps the demo runnable on one laptop while every stack element is still delivered.  **Revised in Phase 8:** telemetry is written directly to the database so an acknowledgement means the data is stored; see the Phase 8 report. |
| B-12 | API Gateway: **Kong** (declarative config) in the full profile for TLS termination, client-cert verification and rate limiting; in dev the API is called directly and ASP.NET Core performs client-cert auth and rate limiting itself. The API never trusts a forwarded cert header unless the gateway's shared secret header is present. | Spec section 2; security section 8. |
| B-13 | Drift: agents compute per-window input feature statistics (count, mean, std, min, max, 10-bin histogram) and send them with telemetry. The server computes **Population Stability Index (PSI)** and mean-shift z-score per feature against the baseline statistics recorded in the model manifest at packaging time. Drift levels: PSI < 0.1 none, 0.1-0.25 warning, > 0.25 critical. | Spec module 5; cheap arithmetic, no raw data transfer (supports the 80% reduction metric). |
| B-14 | "Previous stable model version" for rollback is recorded **per device per campaign** (`deployment_targets.previous_version_id`) at campaign start, and the agent keeps the previous package on disk, so rollback is a local re-activation without a download. | Makes the 2-minute rollback SLA achievable and measurable. |
| B-15 | No MediatR/CQRS framework. Application services with interfaces, EF Core repositories only where a query abstraction adds value, FluentValidation for DTO validation, Serilog structured logging, ProblemDetails for errors. | Development rule 8 (avoid over-engineering). |
| B-16 | Frontend: **Angular 21** (installed CLI 21.2.3) standalone components, Angular Material, signals + RxJS, Reactive Forms, ngx-charts/ECharts for charts, OpenAPI-generated TypeScript client from the backend's OpenAPI document. | Spec section 2, 4. |
| B-17 | Branch strategy: `developement-backend` holds backend, edge agent, AI services, database, infrastructure and documentation; `devlopment-frontend` holds `frontend/edge-ai-dashboard`. Both are merged to `main` through pull requests. The architecture documents and the OpenAPI contract are the shared baseline on both branches. (Branch names are kept exactly as they already exist on origin.) | User instruction. |

## C. Security assumptions

| ID | Assumption |
|----|------------|
| C-01 | No secret is ever committed. All secrets are read from environment variables that are populated from HashiCorp Vault (Vault Agent / `vault kv get` in scripts). `appsettings*.json` contain empty placeholders only. |
| C-02 | Model execution on a device is allowed only for packages whose signature verified against a pinned public key **and** whose SHA-256 matches the manifest **and** which the server assigned to that device through a deployment. The agent refuses anything else. |
| C-03 | Uploads are validated by size, extension, magic bytes (ONNX protobuf / TFLite `TFL3` identifier), and are stored in MinIO under server-generated object keys; the original filename is metadata only. |

## D. Performance targets (to be measured, not assumed)

| Metric | Target | How it will be measured |
|--------|--------|-------------------------|
| Fleet deployment time | <= 30 min for the simulated fleet | `deployment_campaigns.started_at` -> `completed_at`, shown on the rollout screen. |
| Failed-update recovery | 100% automatic | Rollback test: every target that received the faulty version ends in `RolledBack` with the previous version active. |
| Cloud transfer reduction | >= 80% | Agent counters `bytes_raw_input` vs `bytes_uploaded` per window; dashboard KPI. |
| Auto-rollback latency | <= 2 min from detection | `rollback_history.detected_at` -> `completed_at`. |
| Device classes | >= 2 | `GATEWAY_X64`, `GATEWAY_ARM64` in the simulated fleet. |
