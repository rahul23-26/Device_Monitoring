# 05 - Development Timeline and Phase Breakdown

Effort is expressed in working days for one delivery stream per branch. Backend and frontend proceed in
parallel from Phase 3 onwards, joined by the OpenAPI contract. Phases are the ones mandated in spec
section 13; every phase ends with: objective, files created, implementation, code explanation, execution
commands, test steps, completed/pending list.

| Phase | Branch | Scope | Key deliverables | Est. days | Exit criteria |
|-------|--------|-------|------------------|-----------|---------------|
| 1. Requirement analysis and architecture | both | This package | `documentation/architecture/*`, ER diagram, API catalog, traceability, demo strategy | 1 | Approved by product owner |
| 2. Database design and migrations | backend | Column-level schema, EF Core model, migrations, SQL export, seed data | `src/EdgeAI.Domain`, `src/EdgeAI.Infrastructure/Persistence`, `database/08_migrations`, `database/07_seed_data`, `documentation/database/schema.md` | 2 | Migrations apply on PG 17 and 18 from clean; database tests pass |
| 3. Backend solution setup and authentication | backend | Solution, layering, DI, Serilog, ProblemDetails, OpenAPI, JWT login/refresh, RBAC permissions, users/roles APIs, audit writer, rate limiting, Vault secret provider | `src/EdgeAI.API`, `src/EdgeAI.Application/Auth`, tests | 3 | API tests: login, refresh rotation, permission denied (403), lockout, rate limit (429) |
| 4. Model packaging and signature verification | backend | Upload validation, MinIO storage, versioning, manifest, ECDSA signing (Vault Transit / local dev key), verification, lifecycle, cosign interop test | `Application/Models`, `Infrastructure/Storage`, `Infrastructure/Security`, `EdgeAI.Shared/Manifest` | 3 | Tampered/unsigned packages rejected; `cosign verify-blob` passes in CI |
| 5. Edge agent implementation | backend | AOT worker, enrolment, mTLS, MQTT, download/verify/install/activate, ONNX in-process + HTTP runtime, simulated and MQTT sensor sources, SQLite buffer, uploader, resource sampler, fault-injection switches; Python model-inference runtime; anomaly model training/export | `src/EdgeAI.EdgeAgent`, `ai-services/*` | 5 | Agent runs on two classes in Docker; buffer survives restart; AOT publish succeeds for x64 and arm64 |
| 6. Device fleet management | backend | Enrollment tokens, registration, CA (Vault PKI / local dev CA), cert lifecycle, inventory with filters/pagination, groups, classes, status/presence, health, configuration push, compatibility query | `Application/Devices`, `Infrastructure/Security/*CertificateAuthority` | 3 | Device registers with token + CSR, appears Online, LWT makes it Offline within presence timeout |
| 7. OTA rollout and rollback | backend | Campaign CRUD, compatibility validation, target snapshot, canary planning, orchestrator, health evaluator, promotion, failure detection, auto rollback, manual rollback, history, audit, SSE stream | `Application/Deployments`, `BackgroundServices/Rollout`, `BackgroundServices/Health` | 4 | 10% -> 100% demo; faulty version rolls back < 2 min in integration test; incompatible campaign rejected |
| 8. Telemetry and drift monitoring | backend | Telemetry ingestion (queue, consumer, COPY), aggregation queries, dashboard KPIs, device/model views, PSI drift, alerts/notifications, retention, Prometheus metrics | `Application/Telemetry`, `BackgroundServices/Telemetry`, `BackgroundServices/Drift` | 3 | Ingestion perf test meets target; drift Warning/Critical raised on shifted generator |
| 9. Angular dashboard | frontend | All 17 screens, layout, auth, generated client, charts, filters, pagination, confirmations, empty/loading/error states, SSE live views | `frontend/edge-ai-dashboard` | 7 (parallel from Phase 3) | Every screen bound to real APIs; unit tests pass; lint clean |
| 10. Integration testing | both | End-to-end scenario tests over Compose; security tests; performance tests (k6); test execution report | `tests/EdgeAI.Integration.Tests`, `tests/performance`, `documentation/testing/test-execution-report.md` | 3 | All demo steps automated and green |
| 11. Docker and server deployment | backend | Dockerfiles, compose profiles, Helm chart, Kong config, Mosquitto ACLs, Vault bootstrap, Prometheus/Grafana, CI with Sonar/Trivy/cosign | `infrastructure/*` | 3 | `docker compose --profile dev up` brings the whole demo up; `helm install` succeeds on a kind cluster |
| 12. Documentation and final demonstration | both | Remaining documents (deployment guide, setup guide, security architecture, user manual, demo guide, SDLC, limitations), traceability final | `documentation/*` | 2 | 17 documents complete; demo executed from the guide |

**Total: about 39 working days of effort, roughly 24 calendar days with backend and frontend in parallel.**

Phase gate: at the end of each phase the "completed / pending requirements" list is updated in
`documentation/architecture/07-traceability-matrix.md` (status column), and nothing is marked complete
until its tests pass (development rule 16).
