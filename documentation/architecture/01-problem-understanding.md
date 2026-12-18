# 01 - Problem Understanding

## 1. Problem statement (SARJAN 2.0 - Use Case 31)

Organisations that run AI models on fleets of Linux edge gateways have no uniform way to package a model,
prove it has not been tampered with, push it to heterogeneous devices, watch whether it behaves, and undo
the push when it does not. Today this is manual, per-site and unsafe: a bad model can be copied to every
device at once, a failed update needs a field visit, and raw sensor streams are shipped to the cloud just to
know whether the model is still healthy.

The Universal Edge AI Deployment Framework is a standalone, centrally administered platform that closes
this gap end to end:

1. **Package** - an ONNX or TFLite model is uploaded, described (inputs, outputs, compatible device
   classes), hashed, manifested and digitally signed. Nothing unsigned can be deployed.
2. **Deploy** - a campaign selects a model version and device groups, validates compatibility, and rolls
   out over the air in stages (10% canary, then 100%).
3. **Protect** - the canary is health-checked; failure stops the rollout and automatically restores the
   previous stable version on every affected device within two minutes.
4. **Observe** - every device reports inference latency, counts, errors, CPU/memory/disk, connectivity,
   model version and input-distribution statistics; the console shows fleet, device and model views, trends,
   alerts and drift.
5. **Survive disconnection** - the agent keeps inferring while offline, buffers results durably, and
   synchronises when the link returns, sending scores instead of raw streams.

## 2. Actors

| Actor | Description | Authentication |
|-------|-------------|----------------|
| Platform Administrator | Manages users, roles, system configuration, certificates. | JWT (user) |
| ML Engineer | Uploads, packages, signs and verifies models; manages versions. | JWT (user) |
| Fleet Operator | Registers devices, manages groups, creates and monitors campaigns, triggers manual rollback. | JWT (user) |
| Viewer | Read-only access to dashboards and telemetry. | JWT (user) |
| Edge Agent | Software on each gateway. Registers, receives commands, downloads/verifies/installs models, runs inference, reports telemetry. | mTLS client certificate |
| AI Services | Python FastAPI services: inference runtime (edge-side), model training/export tooling, synthetic data generator. | Internal network only / loopback |

## 3. Mandatory modules and what "done" means

| Module | Done when |
|--------|-----------|
| DOM-01 Model Packaging | A model can be uploaded, versioned, packaged with a manifest, signed, verified; an unverified package is refused by the deployment API and by the agent. |
| DOM-02 Edge Agent | A Native-AOT agent registers over mTLS, receives an MQTT deploy command, downloads, verifies, installs, runs inference, reports telemetry, buffers offline and syncs on reconnect; two device classes run it. |
| DOM-03 Device Fleet Manager | Devices are registered, classified, grouped, filtered, monitored (status, last seen, health), configured, and have managed certificates. |
| DOM-04 Rollout Manager | A campaign goes Draft -> Scheduled -> In Progress -> Canary -> Successful; a faulty version goes Canary -> Failed -> Rolling Back -> Rolled Back automatically within 2 min; incompatible selections are rejected; every transition is audited. |
| DOM-05 Telemetry and Drift | Inference and device telemetry are ingested in batches, aggregated, trended and alerted on; PSI drift per feature is computed and shown. |

## 4. Non-functional requirements extracted from the spec

| Category | Requirement |
|----------|-------------|
| Security | JWT + RBAC with server-side permission checks; mTLS for devices; signed packages; SHA-256 integrity; secrets in Vault; upload validation; rate limiting; audit logging; input validation; HTTPS; no hardcoded credentials; no unauthorised model execution. |
| Performance | Async processing, background jobs, message queues, batched telemetry ingestion, indexes, pagination, retry policies, idempotent APIs, connection resilience, horizontal scalability. |
| Reliability | 100% automatic recovery of failed updates; durable offline buffer; at-least-once telemetry with idempotent dedup. |
| Operability | Docker, Kubernetes/Helm, Prometheus metrics, Grafana dashboards, structured logs, health endpoints. |
| Quality | Unit, integration, API, database, agent, signature, workflow, rollback, offline-sync, security and performance tests; SonarQube and Trivy in the pipeline; traceability matrix. |
| Documentation | 17 mandated documents (see `documentation/` index in README). |

## 5. Explicit exclusions

- No integration with any existing Amnex product (reserved for a post-approval phase through the public REST/MQTT contracts).
- No live client data, no real device hardware required for the demo (real hardware is supported by the same agent binaries).
- No cloud-provider-specific services; everything runs on Docker/Kubernetes with open-source components.
