# API Catalog (Phase 1 - complete endpoint list)

Base path `/api`, JSON, versioned by header `Api-Version: 1` (default). Full request/response DTOs,
validation rules, business logic, error handling and database operations per endpoint are delivered
with each implementing phase in `documentation/api/<module>.md`; this catalog fixes the surface.

Conventions
- `200` success with body, `201` created (Location header), `202` accepted (async), `204` no content.
- `400` validation (`ProblemDetails` + `errors`), `401` unauthenticated, `403` missing permission,
  `404` not found, `409` conflict (illegal state transition, duplicate, optimistic concurrency),
  `413` payload too large, `415` unsupported media type, `422` semantic rejection (for example incompatible
  model), `429` rate limited, `500` unexpected (correlation id in body).
- Lists: `?page=1&pageSize=25&sort=field:asc&search=` plus endpoint-specific filters; response
  `{items[], page, pageSize, totalCount}`.
- Mutating endpoints that an agent may retry accept `Idempotency-Key`.
- Authorisation column: `JWT:<permission>` (user token with permission), `mTLS:device` (device certificate
  mapped to a registered device), `anonymous`.

## 1. Authentication

| Method | Path | Auth | Purpose |
|--------|------|------|---------|
| POST | `/api/auth/login` | anonymous (rate limited 5/min/IP) | Username/password -> access token (15 min) + refresh token (8 h, rotated) |
| POST | `/api/auth/refresh` | anonymous (refresh token in body) | Rotate refresh token, issue new access token; reuse of a rotated token revokes the family |
| POST | `/api/auth/logout` | JWT | Revoke refresh token |
| GET | `/api/auth/me` | JWT | Current user, roles, permissions |
| POST | `/api/auth/change-password` | JWT | Self-service password change |

## 2. Users, roles, permissions

| Method | Path | Auth | Purpose |
|--------|------|------|---------|
| GET | `/api/users` | JWT:users.read | Paged, filter by role/active/search |
| POST | `/api/users` | JWT:users.manage | Create user (temporary password returned once) |
| GET | `/api/users/{id}` | JWT:users.read | |
| PUT | `/api/users/{id}` | JWT:users.manage | Update profile, active flag |
| PUT | `/api/users/{id}/roles` | JWT:users.manage | Replace role set |
| POST | `/api/users/{id}/reset-password` | JWT:users.manage | |
| GET | `/api/roles` | JWT:users.read | Roles with permissions |
| POST | `/api/roles` | JWT:roles.manage | |
| PUT | `/api/roles/{id}/permissions` | JWT:roles.manage | Replace permission set (system roles immutable) |
| GET | `/api/permissions` | JWT:users.read | Permission catalog |

## 3. Models (DOM-01)

| Method | Path | Auth | Purpose |
|--------|------|------|---------|
| POST | `/api/models` | JWT:models.manage | Create model registry entry |
| GET | `/api/models` | JWT:models.read | Paged, filter by status/format/search |
| GET | `/api/models/{id}` | JWT:models.read | Model with version summary |
| PUT | `/api/models/{id}` | JWT:models.manage | Update description/status (Active/Archived) |
| POST | `/api/models/{id}/versions` | JWT:models.manage | multipart: file + metadata (version, format, inputs, outputs, target classes, baseline stats optional) -> validated, stored, checksum |
| GET | `/api/models/{id}/versions` | JWT:models.read | Version history |
| GET | `/api/models/{id}/versions/{versionId}` | JWT:models.read | Version, package, signature, compatibility |
| PUT | `/api/models/{id}/versions/{versionId}` | JWT:models.manage | Update specs/compatibility while status <= Verified |
| POST | `/api/models/{id}/versions/{versionId}/package` | JWT:models.manage | Build manifest + `.edgepkg` |
| POST | `/api/models/{id}/sign` | JWT:models.sign | body `{versionId}` -> sign current package manifest (ECDSA P-256/SHA-256, Vault Transit or local key); Packaged -> Signed |
| POST | `/api/models/{id}/verify` | JWT:models.read | body `{versionId}` -> verify signature + hashes; records result |
| POST | `/api/models/{id}/versions/{versionId}/release` | JWT:models.manage | Verified -> Released (deployable) |
| POST | `/api/models/{id}/versions/{versionId}/deprecate` | JWT:models.manage | Released -> Deprecated (no new campaigns) |
| POST | `/api/models/{id}/versions/{versionId}/revoke` | JWT:models.sign | body `{reason}`; any state after Signed -> Revoked, signatures marked Failed |
| GET | `/api/models/{id}/versions/{versionId}/manifest` | JWT:models.read | Manifest JSON |
| GET | `/api/models/{id}/versions/{versionId}/download` | JWT:models.read | `{url, expiresAt, sha256, sizeBytes, packageId}`: presigned MinIO URL (TTL `package.download_url_ttl_seconds`), or the `download/content` endpoint when storage cannot presign |
| GET | `/api/models/{id}/versions/{versionId}/download/content` | JWT:models.read | Streams the current `.edgepkg` (application/zip) |
| GET | `/api/models/{id}/versions/{versionId}/compatibility` | JWT:models.read | Device classes + count of compatible devices per group |

## 4. Devices and groups (DOM-03)

| Method | Path | Auth | Purpose |
|--------|------|------|---------|
| POST | `/api/devices/enrollment-tokens` | JWT:devices.manage | Create one-time enrollment token (class, optional group, TTL) |
| GET | `/api/devices/enrollment-tokens` | JWT:devices.read | List (hashed; shows used/expired) |
| DELETE | `/api/devices/enrollment-tokens/{id}` | JWT:devices.manage | Revoke unused token |
| POST | `/api/devices/register` | anonymous + enrollment token (rate limited, `RateLimiting:EnrollmentPerMinute`) | Register device with CSR -> certificate (CN = device code), CA chain, endpoints, trusted signing keys, configuration. 401 unknown/used/expired/revoked token, 403 class mismatch, 409 code already holds an active certificate, 422 CSR invalid or CN mismatch |
| GET | `/api/devices` | JWT:devices.read | Paged; filters: `groupId`, `classId`, `location`, `status`, `health`, `modelVersionId`, `dataSource` (`System`, `Mqtt`, `Simulated`, `Unknown`), `search`. Each device: name, code, class, location, status, health, `currentModelName`, `currentModelVersion`, `ipAddress`, `lastHeartbeatAt`, `lastSeenAt`, `dataSource`, `testFaults`, `usage{collectedAt, cpuPercent, memoryPercent, diskPercent}` (newest sample, absent when none) |
| GET | `/api/devices/{id}` | JWT:devices.read | Device, class, groups, certificate, current model, last telemetry |
| PUT | `/api/devices/{id}` | JWT:devices.manage | Name, location, maintenance flag |
| DELETE | `/api/devices/{id}` | JWT:devices.manage | Decommission (revokes cert) |
| GET | `/api/devices/{id}/health` | JWT:devices.read | Status, health, last seen, resource snapshot, active deployment |
| PUT | `/api/devices/{id}/configuration` | JWT:devices.manage | Push config (window size, sensor source, thresholds) via MQTT |
| PUT | `/api/devices/{id}/status` | JWT:devices.manage | Set `Maintenance` / clear |
| GET | `/api/devices/{id}/certificates` | JWT:devices.read | Certificate history |
| POST | `/api/devices/{id}/certificates/revoke` | JWT:devices.manage | Revoke active cert (device must re-enrol) |
| POST | `/api/devices/{id}/certificates/renew` | mTLS:device | Agent-initiated renewal with new CSR; 403 when `{id}` is not the caller. Previous certificate stays valid until it expires |
| GET | `/api/devices/{id}/deployments` | JWT:devices.read | Per-device deployment history |
| GET | `/api/device-classes` | JWT:devices.read | Classes |
| GET | `/api/device-groups` | JWT:devices.read | Groups with device counts and status breakdown |
| POST | `/api/device-groups` | JWT:devices.manage | |
| GET | `/api/device-groups/{id}` | JWT:devices.read | |
| PUT | `/api/device-groups/{id}` | JWT:devices.manage | |
| DELETE | `/api/device-groups/{id}` | JWT:devices.manage | Only if no active campaign references it |
| POST | `/api/device-groups/{id}/devices` | JWT:devices.manage | Add devices `{deviceIds[]}` |
| DELETE | `/api/device-groups/{id}/devices/{deviceId}` | JWT:devices.manage | Remove |

## 5. Agent-facing endpoints (consumed by DOM-02, all mTLS)

Device identity comes only from the client certificate: chain to the device CA, validity period, SHA-256 thumbprint matched to an `Active` row in `device_certificates`. Revoked -> 403, anything else -> 401 with `WWW-Authenticate: ClientCertificate`. Kestrel terminates mTLS directly; behind a TLS-terminating gateway the certificate arrives in the header named by `DeviceAuth:ForwardedCertificateHeader` (the gateway must strip it from inbound traffic).

| Method | Path | Auth | Purpose |
|--------|------|------|---------|
| GET | `/api/agent/me` | mTLS:device | Identity echo, server time, assigned configuration, current expected model version |
| POST | `/api/agent/heartbeat` | mTLS:device | The heartbeat when the device has no broker session; otherwise it is published on `edge/{code}/heartbeat`. Agent version, uptime, current version, buffered items, `sensorSource`, `testFaults` |
| GET | `/api/agent/target` | mTLS:device | Desired state, asked by the agent at start and every `Agent:TargetPollSeconds` (60): `200` with the `DeviceCommand` (type `Deploy`) that brings the device to the model it should run, `204` when there is nothing to do. The latest campaign that included the device decides: while it runs, a device already sent the command gets it again; after it has succeeded, a device skipped because it stayed offline past the grace period gets its target reopened (`Skipped` -> `Notified`, history `target.catch_up`) as long as the version is still `Released`. A device skipped for maintenance at the start, and campaigns that failed, rolled back or were cancelled, give `204`. With `?running=none` the device says that it runs no model (it was set up again, or its storage was replaced): if its last successful rollout made it run a version that is still `Released`, it gets that version again; the target stays `Healthy` and the history notes `target.restore`. Not for a device in maintenance or with an open target in a running campaign |
| GET | `/api/agent/packages/{packageId}/download` | mTLS:device | Presigned URL (or `.../download/content` streamed by the API), only if the device has a target in an active campaign shipping that package, a target reopened by `/api/agent/target`, or the version it runs according to its last successful rollout (restore); 403 otherwise. `.../download/content` honours `Range` (`206 Partial Content`): the agent fetches 8 MiB pieces (`Agent:DownloadChunkBytes`) and continues after a broken connection from the bytes it has |
| POST | `/api/agent/deployments/{campaignId}/progress` | mTLS:device | HTTP fallback for `DeploymentProgress` (202). Monotonic: late/duplicate reports never move a target backwards; Healthy/RolledBack update the device's current version |
| GET | `/api/agent/commands` | mTLS:device | Commands waiting for the calling device, `?wait=0..25` seconds (long poll). Used when the device has no MQTT session; a command that arrives both ways runs once |
| GET | `/api/agent/ping` | mTLS:device | Connectivity probe for the buffer's reconnect logic |
| POST | `/api/agent/errors` | mTLS:device | The device's error log (agent 0.2.0): `{ errors: [{ component, code, category, severity, message, detail, firstAt, lastAt, count, fixed, fix }] }`, at most 100, `204`; `422` above 100. Open reports join the open `DeviceError` of the same device, component and code (count, last time) or open one, with a `device.error` alert from severity Error; `fixed: true` closes it as Resolved by nobody, shown as "Fixed automatically" (`fixedAutomatically` in `GET /api/errors`). Text is cleaned (names `[a-z0-9._-]`, lengths, control characters, future times). See `deployment/agent-background-and-self-healing.md` |
| POST | `/api/agent/training/readings` | mTLS:device | Training readings of the device (agent 0.3.0), every 60 s: `{ features: [names in ordinal order, 2 to 64, `[A-Za-z0-9._:-]`], readings: [{ ts, values[] }] (at most 1000), deviceSampleCount }` -> `{ added }`. Stored once per device, schema key (SHA-256 of the names) and time to the microsecond; unusable readings (wrong length, not finite, more than 5 min ahead, older than 30 days) are skipped. `422` for invalid names or more than 1000 readings. 4 MB limit. See `modules/automatic-training.md` |
| POST | `/api/agent/training/runs` | mTLS:device | Result of a training run on the device: `{ runId, startedAt, finishedAt, outcome: candidate\|kept\|rejected\|failed, reason, features, samples, trainingSamples, holdoutSamples, components, explainedVariance, threshold, falseAlarmRate, currentFalseAlarmRate, currentModelVersion, baseline, modelBase64 }` -> `{ status }`. A candidate needs `threshold` > 0 and the ONNX file (base64, at most 5 MB); it is registered, tested and rolled out by the training worker. The same `runId` again answers the stored status. 8 MB limit |

## 6. Deployments (DOM-04)

| Method | Path | Auth | Purpose |
|--------|------|------|---------|
| POST | `/api/deployments` | JWT:deployments.manage | Create campaign `{name, modelVersionId, deviceGroupIds[], canaryPercent, healthWindowSeconds, maxErrorRate, maxP95LatencyMs, autoRollback, scheduledAt?}`; `422` if version not Released or any target device incompatible |
| GET | `/api/deployments` | JWT:deployments.read | Paged; filters status, model, group, date range |
| GET | `/api/deployments/{id}` | JWT:deployments.read | Campaign + target summary by wave/status + health evaluations |
| PUT | `/api/deployments/{id}` | JWT:deployments.manage | Edit while Draft/Scheduled |
| POST | `/api/deployments/{id}/validate` | JWT:deployments.read | Dry-run compatibility report (per device reason) |
| POST | `/api/deployments/{id}/start` | JWT:deployments.manage | Draft/Scheduled -> InProgress (snapshot targets, canary wave) |
| POST | `/api/deployments/{id}/promote` | JWT:deployments.manage | Manual promotion Canary -> 100% (overrides health window) |
| POST | `/api/deployments/{id}/pause` | JWT:deployments.manage | Stop issuing new commands |
| POST | `/api/deployments/{id}/resume` | JWT:deployments.manage | |
| POST | `/api/deployments/{id}/cancel` | JWT:deployments.manage | Draft/Scheduled -> Cancelled |
| POST | `/api/deployments/{id}/rollback` | JWT:deployments.rollback | Manual rollback `{reason}` |
| GET | `/api/deployments/{id}/targets` | JWT:deployments.read | Paged targets with status, timestamps, errors |
| POST | `/api/deployments/{id}/targets/{targetId}/retry` | JWT:deployments.manage | Re-issue command to a failed target |
| GET | `/api/deployments/{id}/history` | JWT:deployments.read | Event timeline |
| GET | `/api/deployments/{id}/stream` | JWT:deployments.read | SSE: live target/campaign status changes |
| GET | `/api/rollbacks` | JWT:deployments.read | Rollback history (paged; auto/manual, duration, counts) |
| GET | `/api/rollbacks/{id}` | JWT:deployments.read | Detail with per-device outcome |

## 7. Telemetry (DOM-05)

| Method | Path | Auth | Purpose |
|--------|------|------|---------|
| POST | `/api/telemetry/inference` | mTLS:device | Batch of inference windows (max 500) -> `202 {acceptedIds[], stored, duplicates, rejectedIds[]?}` after the commit; duplicates acknowledged, not re-stored; rejected ids can never be stored and are dropped by the agent |
| POST | `/api/telemetry/device` | mTLS:device | Batch of resource samples |
| GET | `/api/telemetry/dashboard` | JWT:telemetry.read | KPI block (12 KPIs from spec section 4) with `?range=1h|24h|7d`. `?source=real` counts measured data only. The answer says what it contains: `realOnly`, `sources{real, simulated, unlabelled}` (inference windows of the period) |
| GET | `/api/telemetry/stream` | JWT:telemetry.read | SSE: the dashboard every 5 s (`?range`, `?source`, `?access_token` for EventSource) |
| GET | `/api/telemetry/devices/{id}` | JWT:telemetry.read | Device time-series: latency, counts, errors, cpu/mem/disk, connectivity, buffered items; `?from&to&bucketSeconds` (default: last hour, at most 31 days) |
| GET | `/api/telemetry/models/{id}` | JWT:telemetry.read | Model (all versions) time-series and per-version comparison |
| GET | `/api/telemetry/models/{id}/versions/{versionId}` | JWT:telemetry.read | Per-version metrics across fleet |
| GET | `/api/telemetry/errors` | JWT:telemetry.read | Error analysis: grouped by error type, device, version |
| GET | `/api/telemetry/transfer-savings` | JWT:telemetry.read | Raw bytes vs uploaded bytes, reduction % (success metric) |

## 8. Drift

| Method | Path | Auth | Purpose |
|--------|------|------|---------|
| GET | `/api/drift` | JWT:telemetry.read | Fleet drift overview: latest level per model version and feature |
| GET | `/api/drift/models/{id}` | JWT:telemetry.read | Per-feature PSI/mean-shift series; `?versionId&deviceId&from&to` |
| GET | `/api/drift/alerts` | JWT:telemetry.read | Active Warning/Critical drift alerts |

## 9. Notifications, audit, configuration, system

| Method | Path | Auth | Purpose |
|--------|------|------|---------|
| GET | `/api/notifications` | JWT | Own + broadcast, unread first |
| PUT | `/api/notifications/{id}/read` | JWT | |
| PUT | `/api/notifications/read-all` | JWT | |
| GET | `/api/audit-logs` | JWT:audit.read | Paged; filters actor, action, entity, outcome, date range |
| GET | `/api/audit-logs/{id}` | JWT:audit.read | |
| GET | `/api/system/configurations` | JWT:system.manage | Non-secret settings (presence timeout, retention, canary defaults, thresholds) |
| PUT | `/api/system/configurations/{key}` | JWT:system.manage | Validated per `value_type`; audited |
| GET | `/api/system/signing-keys` | JWT:system.manage | All trusted signing keys (id, public key PEM, active flag, created) |
| POST | `/api/system/signing-keys/rotate` | JWT:system.manage | Create new key version; old remains valid for verification |
| GET | `/api/system/ca` | JWT:system.manage | CA chain, issued/revoked counts |
| GET | `/api/system/environment` | JWT | What is connected, measured when asked: `mode` (`Real`, `Simulation`, `Mixed`, `NoDevices`, `Unknown`), `simulationAllowed` (absent while the database is away), `database{connected, server?, name?, latencyMs?}`, `broker{enabled, connected, since?}`, `devices{total, online, realOnline, simulatedOnline, unknownOnline, lastHeartbeatAt?}`, `serverTime`. Answers also without the database, with `database.connected = false` |
| GET | `/health/live` | anonymous | Liveness |
| GET | `/health/ready` | anonymous (internal network) | Readiness: DB, MinIO, MQTT, queue, cache |
| GET | `/metrics` | internal network | Prometheus |
| GET | `/openapi/v1.json`, `/swagger` | anonymous in dev, JWT in prod | Contract |

## 9a. Common modules

Functions marked with a flag answer 404 while the flag is off.

| Method | Path | Access | Purpose |
|--------|------|--------|---------|
| GET | `/api/approvals` | deployments.read | Requests, newest first; `status`, `search` |
| POST | `/api/approvals/deployments/{campaignId}` | deployments.manage | Asks for approval of a rollout |
| POST | `/api/approvals/{id}/approve`, `/reject` | deployments.approve | Decision by another person; a rejection needs `comment` |
| POST | `/api/approvals/{id}/withdraw` | deployments.manage | Only by the person who asked |
| GET, POST, PUT | `/api/organisations`, `/{id}` | users.read / system.manage | Organisations |
| POST | `/api/organisations/{id}/device-groups` | system.manage | Moves groups and their devices |
| GET | `/api/reviews`, `/api/reviews/quality` | telemetry.read | Anomalies to judge, agreement per version. Flag `anomaly_review` |
| PUT | `/api/reviews/{id}` | reviews.manage | `Confirmed` or `FalseAlarm` |
| GET | `/api/models/{id}/evaluations`, `/versions/{vid}/evaluations` | models.read | Model tests. Flag `model_evaluation` |
| POST | `/api/models/{id}/versions/{vid}/evaluate?threshold=` | models.manage | Runs the test; `threshold` (optional, default 1.0) is the anomaly threshold the device will use |
| GET, POST, PUT, DELETE | `/api/connectors/webhooks`, `/{id}` | system.manage | Connected systems. Flag `webhooks` |
| GET, POST | `/api/connectors/webhooks/{id}/secret`, `/deliveries`, `/test` | system.manage | Key, sent messages, test message |
| GET, POST, DELETE | `/api/documents`, `/{id}`, `/{id}/content` | of the record | Files. Flag `documents` |
| GET | `/api/reports`, `/api/reports/{name}.csv` | of the report | CSV files with `from`, `to`. Flag `reports` |
| GET | `/api/reports/ai-usage` | telemetry.read | Use and cost per version, and the spend of the AI assistant (`assistant`) |
| GET | `/api/assistant/status` | signed in | Whether the AI assistant is on and has a key, and which model answers |
| POST | `/api/assistant/campaigns/{id}/explain` | deployments.read | Explains the campaign: canary verdicts, failed devices, rollback, next steps. `language=en|hi`. Flag `assistant` |
| POST | `/api/assistant/models/{id}/versions/{vid}/review` | models.read | Judges whether the version is ready for release |
| POST | `/api/assistant/briefing` | telemetry.read | The fleet of the last 24 hours: what needs attention first |
| POST | `/api/assistant/chat` | signed in | The chat. Body `{ messages: [{ role: "user"\|"assistant", content }], language: "en"\|"hi", page: "/devices/{id}" }`; the last message is the question (at most 2000 characters, 40 messages). Answers `{ reply, suggestions[], model, inputTokens, outputTokens, costUsd, durationMs }`. The platform data in the prompt is limited to the caller's read permissions and organisation; the record of `page` is added when the caller may read it. 12 questions per person per minute (`RateLimiting:AssistantPerMinute`), else 429. Flag `assistant` |
| GET | `/api/system/features` | signed in | Flags |
| GET | `/api/system/jobs` | system.manage | Background jobs |

## 9b. Universal device registry, integration, compatibility, errors

Devices of every kind: with the agent (`NATIVE_EDGE_AGENT`), read over an industrial protocol (`PROTOCOL_CONNECTED_DEVICE`), or through their own interface (`EXTERNAL_ADAPTER_DEVICE`).
A field that nobody supplied is `null`, never an empty or guessed value. Adapter settings never contain a secret; see the [adapter SDK](../integration/adapter-sdk.md).

| Method | Path | Access | Purpose |
|--------|------|--------|---------|
| GET | `/api/registry/categories` | devices.read | Categories with their device types and the number of devices of each type |
| POST, PUT | `/api/registry/categories`, `/{id}` | system.manage | Adds or changes a category. Categories are rows, not code |
| POST, PUT | `/api/registry/device-types`, `/{id}` | system.manage | Adds or changes a device type with the integration mode its devices usually have |
| GET | `/api/registry/manufacturers` | devices.read | Manufacturers |
| POST, PUT | `/api/registry/manufacturers`, `/{id}` | system.manage | Adds or changes a manufacturer |
| GET | `/api/projects` | devices.read | Projects of the organisation of the caller |
| POST, PUT | `/api/projects`, `/{id}` | devices.manage | Adds or changes a project. A user of an organisation creates projects of that organisation only |
| POST, DELETE | `/api/projects/{id}/devices`, `/{id}/devices/{deviceId}` | devices.manage | Puts a device in a project with site and location, or takes it out. A device can be in several projects |
| GET | `/api/registry/devices` | devices.read | Every device, paged; `projectId`, `categoryId`, `deviceTypeId`, `integrationMode`, `gatewayId`, `search`, `sort` |
| GET | `/api/registry/devices/{id}` | devices.read | Device with projects, gateway and parent, devices behind it, capabilities with origin and time, protocols, connection |
| POST | `/api/registry/devices` | devices.manage | Registers a device **without** the agent (the agent registers itself). It starts offline, health unknown, `local_ai_execution=false` |
| PUT | `/api/registry/devices/{id}/profile` | devices.manage | Type, manufacturer, model and serial number, firmware, connection type, protocols |
| POST, DELETE | `/api/registry/devices/{id}/relationships`, `/{relationshipId}` | devices.manage | Links the device to a gateway (`Gateway`) or a parent (`PartOf`). Only an agent device can be a gateway; one gateway per device; no circles |
| PUT, DELETE | `/api/registry/devices/{id}/capabilities`, `/{name}` | devices.manage | Enters a capability with its origin: `Administrator`, `Manufacturer` or `Unverified`. `Discovered` is written by discovery only |
| POST | `/api/registry/devices/{id}/discover` | devices.manage | Asks the device through its adapter who it is and which values it delivers; records them as discovered |
| GET, PUT, DELETE | `/api/registry/devices/{id}/adapter` | devices.read / devices.manage | The connection of the device: adapter, settings, poll interval, on/off, keep original messages. GET answers 204 when there is none |
| POST | `/api/registry/devices/{id}/adapter/test` | devices.manage | One read with the given or the stored settings, at most 12 seconds. Stores nothing |
| GET, PUT, DELETE | `/api/registry/devices/{id}/mappings`, `/{mappingId}` | devices.read / devices.manage | Which metric fills which place of a model input, with scale, offset, unit, limits and the oldest value allowed; checked against the inputs read from the model file |
| GET | `/api/registry/devices/{id}/health` | telemetry.read | Health as the kind of device allows: agent metrics, or connection and readings; for a gateway the devices behind it. `notAvailable` names what this kind of device cannot report |
| GET | `/api/registry/devices/{id}/readings/latest`, `/readings` | telemetry.read | Readings in the canonical form; `metric`, `from`, `to`, `limit` (500). A failed read has quality `Bad` and no value |
| GET | `/api/integration/adapters` | devices.read | Included adapters, protocols without an adapter, and the **names** of the secrets the platform was given |
| POST | `/api/integration/validate` | devices.manage | Checks adapter settings without contacting a device; lists every problem with its field |
| GET | `/api/models/{id}/versions/{vid}/inspection` | models.read | What was read from the ONNX file: opsets, operators, inputs, outputs, external files, checks |
| POST | `/api/models/{id}/versions/{vid}/inspect` | models.manage | Reads the file again |
| GET | `/api/compatibility` | models.read | Stored results; `versionId`, `deviceId` |
| POST | `/api/compatibility/{vid}/devices/{deviceId}` | models.read | Checks one device: `DIRECT_EXECUTION_SUPPORTED`, `GATEWAY_EXECUTION_REQUIRED`, `COMPATIBLE_WITH_WARNING`, `INCOMPATIBLE` or `COMPATIBILITY_UNKNOWN`, with every check and its reason, and the device that would run the model |
| POST | `/api/compatibility/{vid}` | models.read | The same for `deviceIds` (at most 200), a `groupId` or a `projectId` |
| GET | `/api/errors` | telemetry.read | Errors of devices and adapters in one form; `projectId`, `categoryId`, `deviceId`, `gatewayId`, `modelId`, `severity`, `errorCategory`, `resolution`, `kind`, `from`, `to`, `search` |
| GET | `/api/errors/summary` | telemetry.read | Open errors by severity, acknowledged ones; `projectId` |
| PUT | `/api/errors/{kind}/{id}/resolution` | devices.manage | `Open`, `Acknowledged` or `Resolved` |

## 9c. Automatic training

Shared groups and shared runs are visible to platform users only; users of an organisation see the datasets and runs of their own devices.

| Method | Path | Access | Purpose |
|--------|------|--------|---------|
| GET | `/api/training/overview` | models.read | Settings, the dataset of every device (readings on the platform and on the device, inputs, schema key, last reading, model in use, whether it is its own), groups of devices that can share a model with their state, the 20 newest runs, counts |
| GET | `/api/training/runs` | models.read | Training runs, newest first; `deviceId`, `scope` (`Device`, `Shared`), `status`, paging. Each run: where it was trained, devices, inputs and left-out inputs, sizes, components, threshold, false-alarm rates (new model, model in use, per device for a shared model), model and version, rollout, status and reason |
| GET | `/api/training/runs/{id}` | models.read | One run |
| POST | `/api/training/shared/{groupKey}/train` | models.manage | Trains the shared model of the group now (`groupKey` = `<class code>.<schema key>`). Platform users only. Audit `training.train_shared` |
| POST | `/api/training/runs/{id}/distribute` | deployments.manage | A released model waiting for distribution: prepares a rollout (Draft) to the devices it fits, started and approved like any other. `422` when the run is not waiting. Audit `training.distribute` |

## 10. Permission catalog

`users.read`, `users.manage`, `roles.manage`, `models.read`, `models.manage`, `models.sign`,
`devices.read`, `devices.manage`, `deployments.read`, `deployments.manage`, `deployments.rollback`,
`telemetry.read`, `audit.read`, `system.manage`, `deployments.approve`, `reviews.manage`.

Seeded roles: **Administrator** (all), **MLEngineer** (models.*, telemetry.read, devices.read,
deployments.read), **FleetOperator** (devices.*, deployments.*, models.read, telemetry.read),
**Viewer** (all `*.read`), **ReleaseApprover** (`deployments.approve`, `deployments.rollback`, reads what is needed to decide).
ML engineers and fleet operators also have `reviews.manage`.

## 11. MQTT and Kafka contracts

The MQTT topics with their messages, delivery rules and access rules are described in [MQTT topics](mqtt-topics.md).
The Kafka rows were planned and not built, see [limitations](../limitations.md). Devices can also collect commands with
`GET /api/agent/commands`.

**Database outage.** While PostgreSQL is not reachable, every call that needs it answers `503` with a problem document
containing `code: "database_unavailable"` and the header `Retry-After: 5`. Nothing is answered from a cache.

| Channel | Topic | Direction | Message |
|---------|-------|-----------|---------|
| MQTT | `edge/{deviceCode}/deployment/command` | server -> device | `DeployCommand{campaignId,targetId,packageId,versionId,downloadUrl,sha256,manifest}`, `RollbackCommand{campaignId,targetId,toVersionId}`, `ConfigCommand{configuration}`, `PingCommand` |
| MQTT | `edge/{deviceCode}/deployment/status` | device -> server | `DeploymentProgress{campaignId,targetId,status,errorCode?,message?,healthCheckLatencyMs?,activeVersionId?,at}` |
| MQTT | `edge/{deviceCode}/heartbeat` | device -> server | `Heartbeat{agentVersion,uptimeSeconds,currentVersionId?,bufferedItems,at,sensorSource?,testFaults}` |
| MQTT | `edge/{deviceCode}/telemetry`, `edge/{deviceCode}/inference` | device -> server | `DeviceTelemetryBatch`, `InferenceTelemetryBatch`, each with `messageId` |
| MQTT | `edge/{deviceCode}/sync` | server -> device | `TelemetrySync{messageId,ack?,error?}`: what is stored and may leave the device's buffer |
| MQTT | `edge/{deviceCode}/status` (retained, LWT) | device -> server | `Presence{online,agentVersion,currentVersionId,at}` |
| MQTT | `sensors/{deviceId}/stream` | generator -> device | `{ts, features{temperature,vibration,pressure,current}}` |
| Kafka | `telemetry.inference` (key deviceId) | API -> ingestion | `InferenceWindow` |
| Kafka | `telemetry.device` (key deviceId) | API -> ingestion | `DeviceSample` |
| Kafka | `deployment.events` | orchestrator -> alerting/SSE | `DeploymentEvent` |
