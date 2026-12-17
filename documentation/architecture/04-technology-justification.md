# 04 - Technology Justification

| Area | Choice | Why this, and how it is used here |
|------|--------|-----------------------------------|
| Business backend | .NET 10 LTS, ASP.NET Core Web API, C# | Mandated. Long-term support, first-class Native AOT (shared contracts with the agent), built-in rate limiting, output caching, `ProblemDetails`, OpenAPI generation, strong async model for the orchestrator and ingestion workers. |
| ORM | Entity Framework Core 10 + Npgsql | Migrations as code, LINQ for admin queries. Bulk telemetry writes bypass the change tracker (`COPY` via Npgsql binary import) because EF row-by-row inserts are the wrong tool for ingestion. |
| Background work | `IHostedService` / `BackgroundService` in a separate host | Rollout orchestration, health evaluation, ingestion, drift, presence and retention must run independently of web request lifetimes and scale separately. No Hangfire/Quartz: the jobs are continuous loops with Valkey locks, not cron-style jobs. |
| Validation | FluentValidation | Declarative DTO validation with testable rules; integrates with ProblemDetails. |
| Logging | Serilog (JSON) + OpenTelemetry metrics -> Prometheus | Structured logs with correlation id, device id, campaign id; metrics for ingestion rate, rollout durations, rollback latency. |
| Frontend | Angular 21 + Angular Material | Mandated. Standalone components, signals for local state, RxJS for streams (SSE live rollout), Reactive Forms for the packaging wizard and campaign form, Material data table/paginator/dialog for enterprise UX. CLI 21.2.3 is already installed. |
| Charts | ECharts (ngx-echarts) | Handles time-series with thousands of points, brush/zoom, responsive; needed for latency trends, resource utilisation and drift heat-maps. |
| API client | OpenAPI generated TypeScript (openapi-typescript + fetch wrapper) | The backend's OpenAPI document is the contract between the two branches; regeneration catches breaking changes at compile time. |
| Database | PostgreSQL 18 | Mandated. `jsonb` for manifests/specs/stats, BRIN for time-series, partial unique indexes, `ON CONFLICT` for idempotent ingestion, native partitioning when needed, `inet` type for audit. |
| Edge agent | .NET 10 Worker Service, Native AOT, `linux-x64`/`linux-arm64` | Single static binary per class, ~15-25 MB, fast start, low memory - suitable for gateways. Shares manifest/message types with the server through `EdgeAI.Shared`, eliminating contract drift. |
| ONNX inference | Microsoft.ML.OnnxRuntime (in-process) | Official runtime, native libraries for both target architectures, AOT-compatible P/Invoke; lowest latency path. |
| TFLite inference | Python 3.13 FastAPI runtime on the device (loopback) | No supported .NET TFLite binding. The Python runtime is the "standardised runtime" that also fronts ONNX Runtime, so both formats are served through one HTTP contract. Python is used only for AI execution, which the spec allows. |
| Offline buffer | SQLite (Microsoft.Data.Sqlite, WAL) | Durable across restarts, transactional delete-after-ack, bounded size with compaction; AOT friendly. |
| Device messaging | MQTT 5 via Mosquitto (MQTTnet client) | Low-overhead push to devices behind NAT, QoS 1 for commands, retained presence + Last-Will for instant Offline detection, per-device ACLs, mTLS. |
| Ingestion bus | Kafka | Absorbs telemetry bursts from large fleets, partitions by device for ordered batches, replayable. Abstracted so the dev profile uses an in-process channel. |
| Cache / coordination | Valkey | Presence cache, rate-limit counters, dashboard KPI cache, distributed locks for orchestrator instances. Redis-compatible client (StackExchange.Redis). |
| Object storage | MinIO (S3 API) | Model files and packages; presigned, short-lived download URLs so the API never streams large files; versioned bucket for immutability. |
| Identity | Local JWT + optional Keycloak (OIDC) | The spec mandates `/api/auth/login` and user/role tables and lists Keycloak. Local issuance keeps the demo self-contained; Keycloak is wired as a second bearer authority for enterprise SSO. |
| Secrets | HashiCorp Vault (KV, Transit, PKI) | Mandated. Transit signs manifests so the private signing key never leaves Vault; PKI issues device client certificates; KV holds connection strings and keys. AppRole for services. |
| Gateway | Kong (declarative) | Mandated option. TLS termination, mTLS verification for the `/api/agent/*` and device routes, rate limiting, request size limits. |
| Signing | ECDSA P-256 / SHA-256, Cosign-compatible | Sigstore/Cosign mandated. Signatures verify with `cosign verify-blob --key`; CI runs that verification. Keyless (Fulcio/Rekor) is not used because edge fleets are frequently air-gapped. |
| Containers | Docker, Kubernetes, Helm | Mandated. Compose profiles for the demo; Helm chart with values per environment; agent simulator as a scalable Deployment. |
| Monitoring | Prometheus + Grafana | Mandated. Dashboards for API/worker health, ingestion lag, campaign durations, rollback latency. |
| Quality gates | SonarQube, Trivy | Mandated. Sonar for .NET, TypeScript and Python; Trivy scans images and the repo (secrets, vulnerabilities) in CI. |
| AI tooling | Python 3.13, NumPy, ONNX, onnxruntime, TensorFlow/LiteRT converter | Trains a small autoencoder on synthetic normal data, exports ONNX and TFLite, computes baseline feature statistics for the manifest, and emits a faulty variant for the rollback demo. |
