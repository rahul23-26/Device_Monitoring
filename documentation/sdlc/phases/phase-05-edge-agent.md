# Phase 5 - Edge Agent and AI Services

## Objective

Deliver DOM-02: a .NET 10 worker (Native AOT publish profile) that enrols with the platform, receives commands
over MQTT, downloads and verifies signed packages with pinned keys, installs them with an atomic pointer swap
(local rollback), runs inference (ONNX in-process, TFLite through a loopback Python runtime), aggregates
telemetry into windows, buffers it durably while offline and syncs without duplicates. Plus the Python services:
local inference runtime, training/export pipeline with a faulty variant, and the synthetic sensor publisher.

## Files created / changed

| Path | Purpose |
|------|---------|
| `src/EdgeAI.Shared/Agent/AgentContracts.cs` | Platform <-> agent contracts (register, me, commands, progress, presence, heartbeat, telemetry batches, local inference) with source-generated JSON (`AgentJsonContext`) |
| `src/EdgeAI.EdgeAgent/EdgeAI.EdgeAgent.csproj` | Worker SDK, `PublishAot`, reflection-free JSON, configuration binding generator |
| `Configuration/AgentOptions.cs`, `agent.json` | Static settings (`EDGEAGENT_*` env override); runtime behaviour comes from the platform (`AgentConfiguration`) |
| `AgentState.cs` | Thread-safe device id, active manifest, configuration, pinned signing keys; `ActiveModelChanged` event |
| `Identity/CertificateStore.cs`, `EnrollmentService.cs` | ECDSA P-256 device key, PKCS#10 CSR (CN = device code, clientAuth EKU), owner-only PEM files, one-time token registration with backoff, token file deleted after use |
| `Platform/PlatformApiClient.cs` | mTLS HTTP client; custom CA trust; register/me/heartbeat/ping/progress/telemetry; streamed package download; `Idempotency-Key` on uploads |
| `Commands/MqttConnection.cs` | MQTTnet 5 session with client certificate, retained presence + Last-Will, command subscription, progress publish, deliberate disconnect under the fault switch |
| `Commands/CommandDispatcher.cs`, `IProgressReporter.cs` | Envelope parsing, duplicate suppression, routing; progress via MQTT -> HTTP -> durable buffer |
| `Deployment/PackageDownloader.cs` | Retries with exponential backoff, resumable reuse of an intact download, SHA-256/size check |
| `Deployment/ModelStore.cs` | `models/<versionId>/` immutable installs, zip-slip protection, `current`/`previous` pointer swap (+ symlinks on Linux), prune keeps the rollback target |
| `Deployment/HealthChecker.cs` | Fresh runtime, sample input from the package, output shape / finite values / latency budget |
| `Deployment/DeploymentExecutor.cs` | Download -> Verify (signature, hashes, ids, device class, runtime support) -> Install -> Health check -> Activate; local Rollback; restore after restart |
| `Inference/IInferenceRuntime.cs`, `OnnxInProcessRuntime.cs`, `HttpInferenceRuntime.cs` | Runtime abstraction (B-08): ONNX Runtime in-process; loopback HTTP to the Python service for TFLite |
| `Inference/WindowAggregator.cs`, `InferencePipeline.cs` | Per-window counts, latency p50/p95/max, per-feature stats with baseline-edge histograms (PSI), anomalies, error samples, raw-vs-uploaded bytes; runtime reload on model change |
| `Sensors/SimulatedSensorSource.cs`, `MqttSensorSource.cs` | 16-feature deterministic simulator with drift/anomaly injection; MQTT `sensors/{deviceId}/stream` subscriber |
| `Telemetry/SqliteBuffer.cs`, `TelemetryUploader.cs`, `ResourceSampler.cs` | WAL-mode SQLite queue bounded by size (samples evicted before windows, progress never), paged idempotent uploads with backoff, /proc and /sys resource sampling |
| `Simulation/FaultInjection.cs` | Disconnect, CPU spike, inference error rate, drift, anomaly rate (demo switches via ConfigCommand) |
| `AgentWorker.cs`, `Program.cs` | Composition and supervision of the concurrent loops |
| `tools/EdgeAI.ModelForge/*` | Hand-encoded ONNX auto-encoder builder (no Python needed) + CLI writing the three demo models |
| `ai-services/model-inference/*` | FastAPI loopback runtime: `/load`, `/infer`, `/health` (LiteRT/tflite-runtime/ONNX Runtime), path confinement, tests, Dockerfile |
| `ai-services/anomaly-detection/*` | `data.py` (synthetic), `train.py` (Keras AE -> reconstruction error), `export_onnx.py`, `export_tflite.py`, `make_faulty.py`, `inspect_model.py` (M1-03 spec extraction), README |
| `ai-services/synthetic-data-generator/*` | FastAPI control API + paho-mqtt publisher with per-device drift/anomaly scenarios, Dockerfile |
| `infrastructure/docker/edge-agent.Dockerfile` | Native AOT publish for linux-x64 / linux-arm64 into a distroless-style Debian image |
| `tests/EdgeAI.EdgeAgent.Tests/*` | 20 tests (see below) |

## Implementation summary

- **Enrolment (M2-01/02).** First start: generate key, build CSR, `POST /api/devices/register` with the one-time
  token; store certificate, CA chain, device id, pinned signing keys and configuration; delete the token file.
  Later starts: load identity, refresh configuration from `GET /api/agent/me`.
- **Commands (M2-03).** `edge/{code}/deployment/command` (until phase 13: `edgeai/devices/{code}/commands`) carries one envelope type with `type` =
  Deploy/Rollback/Config/Ping (no polymorphic JSON, AOT-safe). Presence is retained on
  `edge/{code}/status` with a Last-Will `online=false`, so an unplanned drop is visible immediately.
- **Deploy (M2-04/05/06).** The agent only trusts keys pinned at enrolment (refreshed via `/me`); it rejects
  unsigned packages, untrusted keys, hash mismatches, extra files, manifests whose package/version ids differ from
  the command, packages that do not target its device class, and TFLite packages when no local runtime is
  configured. Install is a staging-directory extract followed by a directory move; activation is a pointer swap;
  the previous version stays on disk so a rollback never needs the network.
- **Inference (M2-07/08/09/10).** The pipeline builds the feature vector in the manifest's baseline order, scores
  each sample (reconstruction error), flags anomalies above the configured threshold, measures latency per call,
  and emits one window per `WindowSeconds` with p50/p95/max, counts, error samples and per-feature histograms
  on the baseline edges. Raw bytes (sensor JSON) versus uploaded bytes (the window) feed the transfer-reduction KPI.
- **Offline (M2-11/12).** Windows, samples and undelivered progress reports go to SQLite first; the uploader drains
  oldest-first in pages of 200 with a client batch id per window and an `Idempotency-Key` per request, deleting
  locally only what the platform acknowledged. Duplicate acknowledgements are counted, not re-stored.
- **Native AOT (M2-13).** The project is `PublishAot` + `IsAotCompatible`; JSON is source-generated; the only
  reflection-free-unfriendly dependency is ONNX Runtime's managed wrapper, which is P/Invoke based. Publishing is
  done in `edge-agent.Dockerfile` (clang + Linux SDK); it was not executed on this Windows PC (no Docker, no
  Linux cross toolchain). See "Completed / pending".
- **Model forge.** `OnnxModelBuilder` writes a real dense auto-encoder as raw protobuf (opset 13): the agent
  tests run genuine ONNX Runtime inference on it, and the demo can use `vibration-anomaly-ae-1.0.0/1.1.0/
  1.2.0-faulty.onnx` without a Python toolchain. The faulty variant (decoder bias 3, gain 25) is a valid model
  that passes the local health check but scores every sample as anomalous, which is what the canary policy must
  catch in Phase 7.

## Execution commands

```
dotnet build EdgeAI.slnx
dotnet test tests/EdgeAI.EdgeAgent.Tests
dotnet run --project tools/EdgeAI.ModelForge -- demo-models/

# Run the agent locally (Windows dev: file pointers instead of symlinks, loopback API)
set EDGEAGENT_Agent__ApiBaseUrl=https://localhost:5001
set EDGEAGENT_Agent__MqttHost=localhost
set EDGEAGENT_Agent__DeviceCode=DEV-LAB-001
set EDGEAGENT_Agent__DataDirectory=%LOCALAPPDATA%\edgeai-agent
set EDGEAGENT_Agent__EnrollmentToken=<token from POST /api/devices/enrollment-tokens, Phase 6>
set EDGEAGENT_Agent__DangerousAcceptAnyServerCertificate=true     # dev certificate only
dotnet run --project src/EdgeAI.EdgeAgent

# Native AOT image (Linux, Docker)
docker build -f infrastructure/docker/edge-agent.Dockerfile --build-arg RID=linux-x64 -t edgeai/agent:x64 .

# Python services
pip install -r ai-services/model-inference/requirements.txt && pytest ai-services/model-inference
python ai-services/anomaly-detection/train.py --version 1.0.0 && python ai-services/anomaly-detection/export_onnx.py --version 1.0.0
```

## Testing steps and results (2026-12-17)

| Suite | Tests | Result |
|-------|-------|--------|
| EdgeAI.EdgeAgent.Tests (new) | 20 | passed |
| All other suites (Domain 64, Infrastructure 23, Application 28, API 21) | 136 | passed |
| **Total** | **156** | **all passed** |

Agent tests: ONNX Runtime loads the forged model, scores zero input low and outliers high, batches through the
dynamic dimension; faulty variant scores everything anomalous; health checker passes a good model and fails
wrong output shape / tensor-name mismatch; window aggregator counts, quantiles (p50 3.5, p95 5.75), feature
stats and edge-bin histograms, uploaded < raw bytes; simulator determinism and drift/anomaly switches; full
deploy flow reports Downloading -> Verifying -> Installing -> Installed -> Healthy and activates; transient 503s
are retried; tampered package fails verification and the current model stays; unsigned package and empty key
set rejected; announced checksum mismatch fails after retries; wrong device class refused; manifest/command id
mismatch refused; rollback re-activates the previous version offline in well under 5 s and refuses an
uninstalled target; active model restored after restart and prune keeps current + previous; command envelope
parsing rejects garbage; SQLite buffer survives reopen, ignores duplicate ids, pages oldest-first; bound evicts
samples before windows and never progress; uploader fails cleanly offline, then drains 450 windows in three
pages with no duplicates.

## Completed / pending

| Item | Status |
|------|--------|
| M2-03..M2-12 agent logic, M2-14 class handling, SEC-04/SEC-12 on the agent side | Implemented and verified by the tests above (transport stubs for HTTP) |
| M2-01/M2-02 enrolment and mTLS client | Implemented; **not exercised end-to-end** (server side is Phase 6) |
| MQTT session (commands, presence, LWT) | Implemented; **not executed** (no broker on this PC; exercised in Phase 11 compose) |
| M2-13 Native AOT publish | Project configured and builds with AOT analyzers clean; the `linux-x64`/`linux-arm64` publish runs in `edge-agent.Dockerfile` and **has not been executed here** (no Docker / Linux toolchain) |
| TFLite path (`HttpInferenceRuntime` + `model-inference` service) | Implemented; **not executed** (no Python on this PC). ONNX path is verified in-process |
| Python training/export/faulty/inspect scripts, synthetic generator | Written against pinned library versions; **not executed** here. The .NET ModelForge covers the demo's ONNX models; TFLite demo files require the Python toolchain |
| M1-03 metadata extraction | `inspect_model.py` written; wiring into the upload UI as a helper is Phase 9 |
