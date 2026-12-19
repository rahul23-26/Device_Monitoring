# 02 - Solution Architecture

## 1. High-level architecture

```mermaid
flowchart TB
    subgraph Users["Operators / ML Engineers / Admins"]
        UI["Angular 21 Dashboard<br/>edge-ai-dashboard"]
    end

    subgraph Gateway["API Gateway - Kong (full profile)"]
        KONG["TLS termination<br/>mTLS client-cert verification<br/>rate limiting"]
    end

    subgraph Core["Central Platform (.NET 10)"]
        API["EdgeAI.API<br/>ASP.NET Core Web API<br/>JWT + RBAC | Device mTLS | OpenAPI"]
        BG["EdgeAI.BackgroundServices<br/>RolloutOrchestrator | HealthEvaluator<br/>TelemetryIngestion | DriftAnalysis<br/>DevicePresence | AlertDispatcher"]
        APP["EdgeAI.Application<br/>use-case services, validators, DTOs"]
        DOM["EdgeAI.Domain<br/>entities, enums, state machines, domain rules"]
        INF["EdgeAI.Infrastructure<br/>EF Core/PostgreSQL | MinIO | MQTT | Kafka<br/>Valkey | Vault | Signing | Certificates"]
        API --> APP --> DOM
        BG --> APP
        APP --> INF
    end

    subgraph Data["Data and Messaging"]
        PG[("PostgreSQL 18")]
        MINIO[("MinIO<br/>model-packages bucket")]
        MQTT["Mosquitto MQTT<br/>mTLS"]
        KAFKA["Kafka<br/>telemetry.* topics"]
        VALKEY[("Valkey<br/>presence, locks, cache, rate limits")]
        VAULT["HashiCorp Vault<br/>PKI | Transit | KV"]
        KC["Keycloak (optional OIDC)"]
    end

    subgraph Edge["Edge Devices (Linux, 2 classes)"]
        AG1["Edge Agent (.NET 10 Native AOT)<br/>GATEWAY_X64<br/>ONNX in-process + TFLite via local runtime"]
        AG2["Edge Agent (.NET 10 Native AOT)<br/>GATEWAY_ARM64<br/>ONNX in-process"]
        PYRT["model-inference<br/>Python 3.13 FastAPI<br/>ONNX Runtime + TFLite (loopback)"]
        SQL[("SQLite offline buffer")]
        AG1 --- PYRT
        AG1 --- SQL
        AG2 --- SQL
    end

    subgraph AI["AI Tooling (Python 3.13)"]
        GEN["synthetic-data-generator<br/>FastAPI + MQTT publisher"]
        TRAIN["anomaly-detection<br/>train + export ONNX/TFLite<br/>+ faulty variant"]
    end

    subgraph Obs["Monitoring"]
        PROM["Prometheus"]
        GRAF["Grafana"]
    end

    UI -- "HTTPS / REST + JWT" --> KONG --> API
    AG1 -- "HTTPS mTLS: register, download, telemetry" --> KONG
    AG2 -- "HTTPS mTLS" --> KONG
    AG1 -- "MQTT mTLS: commands/status" --> MQTT
    AG2 -- "MQTT mTLS" --> MQTT
    GEN -- "sensors/{device}/stream" --> MQTT
    INF --> PG
    INF --> MINIO
    INF --> MQTT
    INF --> KAFKA
    INF --> VALKEY
    INF --> VAULT
    API -. "OIDC token validation" .-> KC
    KAFKA --> BG
    API -- "/metrics" --> PROM
    BG -- "/metrics" --> PROM
    PROM --> GRAF
    TRAIN -- "sample models (demo input)" --> UI
```

## 2. Module interaction

```mermaid
flowchart LR
    M1["DOM-01<br/>Model Packaging"]
    M2["DOM-02<br/>Edge Agent"]
    M3["DOM-03<br/>Device Fleet Manager"]
    M4["DOM-04<br/>Rollout Manager"]
    M5["DOM-05<br/>Telemetry and Drift"]
    AUTH["Auth and RBAC"]
    AUD["Audit"]
    CON["Admin Console (Angular)"]

    CON --> AUTH
    CON --> M1
    CON --> M3
    CON --> M4
    CON --> M5
    M1 -- "verified package + manifest + compatibility" --> M4
    M3 -- "devices, groups, classes, status, certs" --> M4
    M4 -- "deploy / rollback commands (MQTT)" --> M2
    M2 -- "registration, cert enrolment, heartbeat" --> M3
    M2 -- "package download (REST, mTLS)" --> M1
    M2 -- "deployment status (MQTT)" --> M4
    M2 -- "inference + device telemetry (REST batches)" --> M5
    M5 -- "canary health (error rate, p95, install status)" --> M4
    M5 -- "baseline stats from manifest" --> M1
    M1 --> AUD
    M3 --> AUD
    M4 --> AUD
    AUTH --> AUD
```

## 3. Backend layering (clean architecture)

| Layer | Project | Contains | Depends on |
|-------|---------|----------|------------|
| Presentation | `EdgeAI.API` | Controllers (thin), auth schemes, filters, middleware, OpenAPI, Program.cs composition root | Application, Infrastructure (DI only) |
| Application | `EdgeAI.Application` | Use-case services (`IModelService`, `IDeploymentService`...), DTOs, validators, mapping, abstractions for infrastructure (`IObjectStorage`, `IPackageSigner`, `IDeviceCommandPublisher`, `ITelemetryQueue`, `ICertificateAuthority`) | Domain, Shared |
| Domain | `EdgeAI.Domain` | Entities, value objects, enums, state machines (`CampaignState`, `TargetState`, `ModelVersionLifecycle`), domain exceptions | nothing |
| Infrastructure | `EdgeAI.Infrastructure` | EF Core DbContext + configurations + migrations, repositories, MinIO, MQTTnet, Confluent.Kafka, Valkey (StackExchange.Redis), VaultSharp, ECDSA signer, X.509 CA | Application, Domain |
| Workers | `EdgeAI.BackgroundServices` | Hosted services (orchestrator, health evaluator, ingestion consumer, drift, presence, alerts, retention) | Application, Infrastructure |
| Shared | `EdgeAI.Shared` | Contracts shared with the agent: manifest schema, command/telemetry message records, constants, hashing/signature verification helpers (AOT-safe, no EF) | nothing |
| Edge | `EdgeAI.EdgeAgent` | Worker service: registration, MQTT client, downloader, verifier, installer, `IInferenceRuntime` (ONNX in-process / HTTP), sensor sources, SQLite buffer, telemetry uploader, resource sampler | Shared |

Rules: controllers call one application service and return; no EF `DbContext` outside Infrastructure;
no business rules outside Application/Domain; all cross-service contracts live in `EdgeAI.Shared`.

## 4. Communication matrix

| From | To | Protocol | Security | Payload |
|------|----|----------|----------|---------|
| Dashboard | API | HTTPS REST (JSON), SSE for live rollout/telemetry streams | JWT bearer, RBAC, rate limit | DTOs per API catalog |
| Agent | API | HTTPS REST | mTLS client cert mapped to device; enrolment token for first registration | register, heartbeat fallback, package download, telemetry batches, sync |
| API / Orchestrator | Agent | MQTT 5 (QoS 1), topic `edge/{deviceCode}/deployment/command`; answers to uploads on `edge/{deviceCode}/sync` | mTLS; broker ACL restricts each device to its own topics | `DeployCommand`, `RollbackCommand`, `ConfigCommand`, `PingCommand` |
| Agent | Orchestrator | MQTT 5 (QoS 1), `edge/{deviceCode}/deployment/status`, `.../status` (retained, LWT), `.../heartbeat`, `.../telemetry`, `.../inference` (see `documentation/api/mqtt-topics.md`) | mTLS | `DeploymentProgress`, `Presence`, `Heartbeat`, telemetry batches |
| Synthetic generator | Agent | MQTT `sensors/{deviceId}/stream` (QoS 0) | mTLS | sensor samples (JSON) |
| API | Kafka | `telemetry.inference`, `telemetry.device`, `deployment.events` | SASL/SCRAM in full profile | ingestion records |
| Workers | PostgreSQL | Npgsql, batched `COPY`/multi-row insert | TLS, least-privilege role | telemetry rows |
| API/Workers | MinIO | S3 API | access key from Vault; presigned GET for downloads (5 min TTL) | package zips |
| API | Vault | HTTPS | AppRole | PKI issue/revoke, Transit sign, KV read |
| Agent (x64) | model-inference | HTTP on 127.0.0.1 | loopback only, token header | tensors in / scores out |

## 5. Package format (produced by DOM-01, consumed by DOM-02)

```
<model-name>-<version>.edgepkg (zip)
├── manifest.json          # see schema below
├── manifest.sig           # base64 DER ECDSA-P256-SHA256 signature of manifest.json bytes
├── model/model.onnx | model.tflite
└── samples/health-input.json   # input used for post-install health check
```

`manifest.json` (authoritative fields):

| Field | Description |
|-------|-------------|
| `packageId`, `modelId`, `modelName`, `version` | identity |
| `format` | `ONNX` or `TFLITE` |
| `files[]` | `{path, sha256, sizeBytes}` for every file in the package |
| `inputs[]`, `outputs[]` | `{name, dtype, shape[]}` |
| `targetDeviceClasses[]` | codes, for example `["GATEWAY_X64","GATEWAY_ARM64"]` |
| `runtime` | `{minOnnxRuntime, minTfliteRuntime, threads}` |
| `healthCheck` | `{inputFile, expectedOutputShape[], maxLatencyMs}` |
| `baselineStats` | per input feature `{mean, std, min, max, histogramEdges[], histogramCounts[]}` |
| `createdAt`, `createdBy`, `signingKeyId` | provenance |

The signature is over the exact manifest bytes; the manifest in turn hashes every file. Verification
= verify signature with pinned public key -> verify every file hash -> only then install.

## 6. Sequence diagrams

### 6.1 Model packaging, signing and verification (DOM-01)

```mermaid
sequenceDiagram
    actor ML as ML Engineer
    participant UI as Dashboard
    participant API as EdgeAI.API
    participant S3 as MinIO
    participant V as Vault (Transit)
    participant DB as PostgreSQL

    ML->>UI: Upload model file + metadata
    UI->>API: POST /api/models/{id}/versions (multipart)
    API->>API: validate size, extension, magic bytes, input/output spec
    API->>S3: put model object (server-generated key)
    API->>DB: insert model_versions (status=Uploaded, checksum)
    API-->>UI: 201 version
    ML->>UI: Package
    UI->>API: POST /api/models/{id}/versions/{v}/package
    API->>API: build manifest (file hashes, specs, baseline stats, health sample)
    API->>S3: put .edgepkg
    API->>DB: insert model_packages (status Packaged)
    ML->>UI: Sign
    UI->>API: POST /api/models/{id}/sign {versionId}
    API->>V: transit/sign (ECDSA P-256, SHA-256 of manifest)
    V-->>API: signature
    API->>S3: add manifest.sig to package
    API->>DB: insert model_signatures, version status=Signed
    ML->>UI: Verify
    UI->>API: POST /api/models/{id}/verify {versionId}
    API->>S3: get package
    API->>API: verify signature with public key, re-hash all files
    API->>DB: signatures.verification_status=Verified, version status=Verified
    API-->>UI: 200 {verified:true, keyId, checks[]}
```

### 6.2 Device registration with mTLS enrolment (DOM-03 / DOM-02)

```mermaid
sequenceDiagram
    participant OP as Fleet Operator
    participant API as EdgeAI.API
    participant CA as Vault PKI
    participant AG as Edge Agent
    participant MQ as Mosquitto

    OP->>API: POST /api/devices/enrollment-tokens {deviceClass, group, expiresIn}
    API-->>OP: one-time token (shown once, stored hashed)
    Note over AG: token provisioned to device out of band (env/config)
    AG->>AG: generate key pair + CSR (CN=deviceCode)
    AG->>API: POST /api/devices/register {token, deviceCode, class, csr, hwInfo}
    API->>API: validate token hash, expiry, class match
    API->>CA: sign CSR (TTL 90d)
    CA-->>API: client certificate chain
    API->>API: insert devices, device_certificates, group mapping; audit
    API-->>AG: 201 {deviceId, certificate, caChain, mqtt endpoint, pinned signing public key}
    AG->>MQ: CONNECT (mTLS client cert, LWT on .../status = offline)
    AG->>MQ: PUBLISH .../status online (retained)
    AG->>API: GET /api/agent/me (mTLS) - verify identity mapping
```

### 6.3 Staged rollout 10% -> 100% (DOM-04)

```mermaid
sequenceDiagram
    actor OP as Fleet Operator
    participant API as EdgeAI.API
    participant ORC as RolloutOrchestrator
    participant HE as HealthEvaluator
    participant MQ as Mosquitto
    participant AG as Edge Agents
    participant DB as PostgreSQL

    OP->>API: POST /api/deployments {modelVersionId, deviceGroupIds, canaryPercent=10, healthWindow}
    API->>API: model version must be Verified; compatibility check (class in target classes, runtime availability)
    API->>DB: insert campaign (Draft) + campaign groups; audit
    OP->>API: POST /api/deployments/{id}/start
    API->>DB: snapshot targets (previous_version_id per device), wave = Canary for ceil(10%), rest Full; status InProgress->Canary
    ORC->>MQ: DeployCommand to each Canary target (packageUrl presigned, sha256, manifest)
    AG->>API: GET package (mTLS) ; verify signature + hashes
    AG->>AG: install, run health-check sample, record latency
    AG->>MQ: DeploymentProgress {Installed/Healthy | Failed}
    ORC->>DB: update deployment_targets, deployment_history
    loop every 10 s during health window
        HE->>DB: canary targets status + inference_telemetry for new version
        HE->>HE: pass if all Healthy and errorRate<=max and p95<=max
    end
    HE->>DB: history event HealthEvaluated(pass)
    ORC->>MQ: DeployCommand to all Full-wave targets
    AG->>MQ: DeploymentProgress ...
    ORC->>DB: campaign Successful when all targets Healthy; devices.current_model_version_id updated
```

### 6.4 Automatic rollback within 2 minutes (DOM-04)

```mermaid
sequenceDiagram
    participant HE as HealthEvaluator
    participant ORC as RolloutOrchestrator
    participant MQ as Mosquitto
    participant AG as Edge Agents
    participant DB as PostgreSQL
    participant N as AlertDispatcher

    HE->>DB: canary metrics for faulty version: failures > 0 / Failed targets
    HE->>DB: campaign status = Failed, history HealthEvaluated(fail, reason), rollback_history.detected_at = now
    HE->>ORC: trigger rollback (campaignId)
    ORC->>DB: campaign status = RollingBack
    ORC->>MQ: RollbackCommand {toVersionId = previous_version_id} to every target that was Notified/Installed/Healthy/Failed
    AG->>AG: activate cached previous package (no download), health-check it
    AG->>MQ: DeploymentProgress RolledBack
    ORC->>DB: targets RolledBack, devices.current_model_version_id restored
    ORC->>DB: campaign RolledBack, rollback_history.completed_at, duration_ms
    ORC->>N: notification "Campaign X rolled back automatically in NN s"
    Note over HE,DB: Acceptance: completed_at - detected_at <= 120 000 ms (asserted by the rollback integration test)
```

### 6.5 Offline buffering and synchronisation (DOM-02)

```mermaid
sequenceDiagram
    participant SRC as Sensor source
    participant AG as Edge Agent
    participant BUF as SQLite buffer
    participant API as EdgeAI.API
    participant K as Kafka / channel
    participant ING as TelemetryIngestion

    loop every sample
        SRC->>AG: sensor vector
        AG->>AG: inference (score, latency)
        AG->>AG: aggregate into 10 s window (counts, latency quantiles, feature stats, anomalies)
    end
    AG->>BUF: append window (batchId = uuid v7)
    alt online
        AG->>API: POST /api/telemetry/inference [batch of windows] (mTLS, Idempotency-Key)
        API->>K: produce records
        API-->>AG: 202 {acceptedBatchIds[]}
        AG->>BUF: delete acked
        ING->>ING: batch insert, ON CONFLICT (device_id, batch_id) DO NOTHING
    else offline (connection error / 5xx)
        AG->>BUF: keep (bounded by size; oldest low-priority windows compacted)
        AG->>AG: exponential backoff with jitter, probe /api/agent/ping
    end
    Note over AG,API: on reconnect: upload oldest-first in pages of 200 windows until buffer empty
```

### 6.6 Telemetry ingestion and dashboard

```mermaid
sequenceDiagram
    participant AG as Agents
    participant API as EdgeAI.API
    participant K as Kafka
    participant ING as TelemetryIngestion
    participant DR as DriftAnalysis
    participant DB as PostgreSQL
    participant VK as Valkey
    participant UI as Dashboard

    AG->>API: telemetry batches
    API->>K: produce (key = deviceId)
    ING->>DB: COPY into inference_telemetry / device_telemetry
    ING->>VK: update device last_seen, rolling KPIs
    DR->>DB: read windows since last run, baseline from manifest
    DR->>DB: insert model_drift_metrics, raise Notification when Critical
    UI->>API: GET /api/telemetry/dashboard (cached 5 s in Valkey)
    UI->>API: GET /api/telemetry/stream (SSE) for live cards
```

## 7. Edge Agent internal design

```mermaid
flowchart LR
    CFG["agent.json<br/>enrolment token path, device code, class, endpoints"] --> HOST
    HOST["Generic Host (Native AOT)"]
    HOST --> REG["RegistrationService<br/>CSR, cert store, renewal"]
    HOST --> MQTTC["MqttCommandListener<br/>subscribe commands, publish status (LWT)"]
    HOST --> DEP["DeploymentExecutor<br/>download -> verify -> stage -> health-check -> activate<br/>keeps previous package for rollback"]
    HOST --> INF["InferencePipeline<br/>ISensorSource -> IInferenceRuntime -> WindowAggregator"]
    HOST --> TEL["TelemetryUploader<br/>SQLite buffer, batching, idempotency, backoff"]
    HOST --> RES["ResourceSampler<br/>/proc cpu, mem, disk"]
    INF --> ORT["OnnxInProcessRuntime"]
    INF --> HTTPRT["HttpInferenceRuntime -> model-inference (127.0.0.1)"]
    INF --> SIM["SimulatedSensorSource"]
    INF --> MQS["MqttSensorSource (sensors/{id}/stream)"]
    TEL --> SQL[("buffer.db")]
```

Install layout on the device: `/var/lib/edgeai/models/<versionId>/` (immutable), `current -> symlink`,
`previous -> symlink`. Activation is a symlink swap plus runtime reload, which is what makes rollback local.

## 8. Rollout state machines

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Scheduled: schedule(at)
    Draft --> InProgress: start()
    Scheduled --> InProgress: scheduler fires
    InProgress --> Canary: canary targets notified
    Canary --> InProgress: health window passed (promote 100%)
    InProgress --> Successful: all targets Healthy
    Canary --> Failed: health window failed
    InProgress --> Failed: full-wave failure threshold exceeded
    Failed --> RollingBack: auto (if autoRollback) or POST /rollback
    Successful --> RollingBack: POST /rollback (manual)
    RollingBack --> RolledBack: all targets restored
    Draft --> Cancelled: cancel()
    Scheduled --> Cancelled: cancel()
```

Target states: `Pending -> Notified -> Downloading -> Verifying -> Installing -> Installed -> Healthy`,
with `Failed` reachable from any active state, `RolledBack` from any state after `Notified`, and
`Skipped` for devices that were offline when the wave started (they receive the command when they
reconnect, bounded by the campaign's `offlineGraceMinutes`).

Push and pull. Commands are pushed (MQTT, or the HTTPS long poll without a broker), and every agent also pulls its
desired state: `GET /api/agent/target` at start and every `Agent:TargetPollSeconds`. A device that was still offline
when the grace ran out is `Skipped`; once the campaign has succeeded and the device asks again, its target goes
`Skipped -> Notified` (history `target.catch_up`) and it installs the released version like any other target, unless the
version is no longer `Released`. Devices left out because they were in maintenance stay skipped. A device that asks with
`?running=none` (it was set up again, or its storage was replaced) gets back the version of its last successful rollout
(history `target.restore`). Packages are fetched in
HTTP Range pieces of 8 MiB, so a broken connection costs only the piece in flight.

## 9. Scalability notes

- API and workers are stateless; horizontal scaling behind Kong; rollout coordination uses Valkey
  distributed locks keyed by campaign id so only one orchestrator instance advances a campaign.
- Telemetry writes go through Kafka partitions keyed by device id; the consumer batches per partition.
- Hot tables use `bigint` identity, BRIN indexes on time columns, covering B-tree indexes on
  `(device_id, window_start desc)`; retention worker deletes beyond the configured horizon. The tables are
  designed partition-ready (monthly range on `window_start`) and partitioning is switched on in Phase 8 if
  the ingestion test shows it is needed.
- MQTT fan-out: commands are published per device; a campaign of N devices is N QoS-1 messages, paced by the
  orchestrator (`maxConcurrentNotifications`), so 30-minute fleet deployment is measurable and tunable.
