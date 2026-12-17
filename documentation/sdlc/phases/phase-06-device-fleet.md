# Phase 6 - Device Fleet Management

## Objective

Deliver DOM-03: devices enrol with a one-time token and a CSR, receive a client certificate from the platform's
device CA, and from then on authenticate every agent call with that certificate (mTLS). Operators manage the
fleet: inventory with filters, groups, classes, health and presence, configuration push over the command channel,
Maintenance status, certificate revocation and renewal, decommissioning. The agent-facing endpoints that the
Phase 5 agent already calls (`/api/agent/*`, package download, deployment progress) are now served.

## Files created / changed

| Path | Purpose |
|------|---------|
| `src/EdgeAI.Application/Abstractions/ICertificateAuthority.cs` | CSR -> certificate issuance, CA chain, trusted issuers (dev local CA or Vault PKI) |
| `src/EdgeAI.Application/Abstractions/ICommandPublisher.cs` | Server -> device command channel (`edgeai/devices/{code}/commands`) |
| `src/EdgeAI.Application/Devices/DeviceDtos.cs` | DTOs, list queries and FluentValidation rules for tokens, devices, groups, classes, certificates, `AgentConfiguration` |
| `Devices/EnrollmentTokenService.cs` | `eat_` + 32 random bytes; SHA-256 stored only; list with derived state Active/Used/Expired/Revoked; revoke |
| `Devices/EnrollmentService.cs` | Registration: token lookup + class binding, CSR issuance, **atomic token claim** (`ExecuteUpdate ... WHERE used_at IS NULL` inside the EF execution strategy), device upsert, certificate row, group mapping from the token, bootstrap response (endpoints, trusted signing keys, configuration) |
| `Devices/DeviceCertificateService.cs` | Thumbprint lookup for the auth handler, certificate history, operator revoke, agent renew (caller must be the device) |
| `Devices/DeviceService.cs` | Inventory (filters `groupId`, `classId`, `location`, `status`, `health`, `modelVersionId`, `search`, sort whitelist), detail, update, decommission (blocked while targeted by an active campaign), health view, configuration push, Maintenance status, per-device deployment history |
| `Devices/DeviceGroupService.cs` | Groups with status/health breakdowns, CRUD, membership, delete refused while an active campaign references the group; `DeviceClassService` with device counts |
| `Devices/PresenceService.cs` | Sightings update `last_seen_at`, agent version, IP, current version; Online/Offline toggling never overrides Maintenance; sweep marks stale devices Offline after `presence.offline_after_seconds` |
| `Devices/AgentService.cs` | `/api/agent/me` (expected model version from the open target), heartbeat, ping, package download authorised by deployment target, progress |
| `Deployments/DeploymentProgressService.cs` | Applies `DeploymentProgress` to the target with monotonic ranks, timestamps, attempt count, history rows; Healthy/RolledBack update `devices.current_model_version_id` (Phase 7 builds campaign evaluation on top) |
| `Devices/DeviceMapping.cs` | Entity -> DTO mapping, configuration JSON, active-certificate selection, active campaign/open target status sets |
| `src/EdgeAI.Infrastructure/Security/LocalCertificateAuthority.cs` | ECDSA P-256 CA: PEM from Vault KV, or `ca.crt`/`ca.key` in a key directory (generated on first use), or ephemeral in Development. Issues client certs from CSRs (signature verified, requested extensions dropped, CN must equal the device code, EC or RSA >= 2048, 128-bit random serial, clientAuth EKU, SKI/AKI, URI SAN, validity capped by the CA) |
| `Security/VaultPkiCertificateAuthority.cs` | Same contract on Vault PKI (`sign/<role>`), CA chain from the mount; the CA key never leaves Vault |
| `src/EdgeAI.Infrastructure/Messaging/CommandPublishers.cs` | `MqttCommandPublisher` (MQTTnet 5, QoS 1, lazy connect, TLS with custom CA) and `InMemoryCommandPublisher` (no broker: logs and keeps the last 1000 commands for the dev profile and tests); `MqttTopics` |
| `src/EdgeAI.API/Authentication/DeviceCertificateAuthentication.cs` | `DeviceCertificate` scheme handler (chain to the device CA with custom root trust, validity window, thumbprint -> active row; revoked 403, else 401 + `WWW-Authenticate: ClientCertificate`), `[AuthorizeDevice]`, `device` policy, forwarded-certificate middleware for gateways |
| `src/EdgeAI.API/Controllers/DevicesController.cs` | Enrollment tokens, anonymous rate-limited registration, inventory, update, decommission, health, configuration, status, deployments, certificates (revoke by operator, renew by device) |
| `Controllers/DeviceGroupsController.cs` | Groups and device classes |
| `Controllers/AgentController.cs` | `/api/agent/me`, `heartbeat`, `ping`, `packages/{id}/download[/content]`, `deployments/{campaignId}/progress` |
| `src/EdgeAI.API/Workers/PresenceMonitor.cs` | 15 s sweep calling `IPresenceService.SweepOfflineAsync` |
| `src/EdgeAI.API/Program.cs` | Kestrel `AllowCertificate` (validation delegated to the scheme), `DeviceCertificate` scheme, `device` policy, `enrollment` rate-limit policy, forwarded-certificate middleware, presence worker, OpenAPI `mutualTLS` scheme |
| `appsettings*.json` | `DeviceAuth`, `Agent` (endpoints handed to devices), `Mqtt`, `Ca` sections (no secrets; Vault supplies PEMs, tokens, passwords) |
| `src/EdgeAI.Shared/Agent/AgentContracts.cs` | `RenewCertificateRequest/Response` added to the source-generated context |
| `src/EdgeAI.Shared/Constants/PermissionCodes.cs` | `ClaimNames.DeviceTokenType`, `DeviceId`, `DeviceCode` |
| `src/EdgeAI.EdgeAgent/*` | Agent renews its certificate when fewer than `Agent:CertificateRenewBeforeDays` (14) remain, checked on every heartbeat (`EnrollmentService.RenewCertificateIfNeededAsync`, `PlatformApiClient.RenewCertificateAsync`) |
| `tests/EdgeAI.Infrastructure.Tests/Security/LocalCertificateAuthorityTests.cs` | 6 tests |
| `tests/EdgeAI.API.Tests/DeviceEnroller.cs`, `DevicesApiTests.cs` | Test enrolment kit (real key pair + CSR, certificate presented as a gateway would forward it) and 7 end-to-end tests |
| `documentation/api/api-catalog.md`, `architecture/07-traceability-matrix.md`, `README.md`, `.gitignore` | Catalog notes for registration/renew/download/progress, M3-* and SEC-03 rows, status table, `.local/` ignored |

## Implementation summary

**Enrolment.** An operator creates a token bound to a device class and optionally a group (`POST /api/devices/enrollment-tokens`,
TTL 1 h to 30 d). The plain token is returned once; the table holds only its SHA-256. The agent posts the token, its
code, class and a PKCS#10 CSR. The service checks the token (unknown, used, revoked or expired -> 401; class
mismatch -> 403), refuses a code that already holds an active certificate (409), asks the CA for a certificate
(invalid CSR or CN != device code -> 422, the token is **not** consumed), then claims the token with a conditional
`UPDATE` inside a transaction run by the EF retrying execution strategy, so two concurrent registrations with the
same token cannot both succeed. The response carries the certificate, the CA chain, the API/MQTT endpoints, every
trusted signing public key (pinned by the agent, Phase 5) and the default `AgentConfiguration`.

**Device identity.** Kestrel accepts any client certificate at the TLS layer and the `DeviceCertificate`
authentication scheme does the real work: chain to the platform's device CA (custom root trust, no system store),
validity window, SHA-256 thumbprint looked up in `device_certificates`. A revoked certificate gets 403 (the agent
must re-enrol, not retry); anything else 401. The principal carries `typ=device`, `device_id`, `device_code`.
Device endpoints use `[AuthorizeDevice]` (scheme + policy), console endpoints keep `[RequirePermission]` on the JWT
scheme, so a device certificate opens no console endpoint and a user token opens no agent endpoint. Behind a
TLS-terminating gateway the certificate is read from the header named by `DeviceAuth:ForwardedCertificateHeader`
(empty by default; the gateway must strip it from inbound traffic). TestServer has no TLS, so the tests use that
header path with real certificates issued by the real CA.

**CA.** `Ca:Provider=Local` holds an ECDSA P-256 CA in process: PEM from Vault KV (`Ca:Local:CertificatePem` /
`PrivateKeyPem`), or `ca.crt`/`ca.key` in `Ca:Local:KeyDirectory` generated on first use (Development uses
`./.local/ca`, git-ignored), or an ephemeral CA when `DevelopmentEphemeralCa` is set. `Ca:Provider=VaultPki` signs
through Vault PKI (`Ca:VaultPki:Mount`, `Role`; the operator-facing `ca.issuer_ref` configuration key documents the
mount). Both implementations verify the CSR's self-signature, drop requested extensions and enforce CN = device code.

**Presence and status.** Any authenticated agent call (`me`, heartbeat, ping, progress) is a sighting:
`last_seen_at`, IP and agent version are updated and the device becomes Online. `PresenceMonitor` sweeps every
15 s and flips Online devices to Offline after `presence.offline_after_seconds` (90 s by default). Maintenance,
set by an operator, is never overridden by presence; clearing it restores Online/Offline from the last sighting.
`DeploymentInProgress` belongs to the Phase 7 orchestrator; `Error` to the health evaluator (Phase 8).

**Configuration push.** `PUT /api/devices/{id}/configuration` validates the `AgentConfiguration` (windows,
intervals, buffer size, threshold, sensor source `simulated|mqtt`, simulation switches), stores it on the device,
publishes a `Config` `DeviceCommand` on `edgeai/devices/{code}/commands` and returns the command id. With
`Mqtt:Enabled=false` the in-memory publisher records the command (the test asserts on it); with a broker the
MQTTnet publisher sends it with QoS 1. `/api/agent/me` returns the stored configuration, so an agent that missed
the command converges on restart.

**Packages and progress for agents.** `GET /api/agent/packages/{packageId}/download` is authorised by deployment
targets: the device must have a non-skipped target in an active campaign whose version ships that package;
otherwise 403. The link is presigned (MinIO) or the API's own mTLS-protected streaming endpoint. Progress reports
move the target forward only (rank check), set timestamps and attempt counts, write `deployment_history` rows, and
on Healthy / RolledBack update the device's current model version.

## Commands

```bash
export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"
dotnet build EdgeAI.slnx
EDGEAI_TEST_DB="Host=localhost;Port=5433;Username=postgres;Database=postgres" dotnet test EdgeAI.slnx

# Development run (local CA generated under src/EdgeAI.API/.local/ca, in-memory command publisher)
dotnet run --project src/EdgeAI.API
# Enrol a device with the agent: create a token in the console (devices.manage), write it to the agent's
# EnrollmentTokenFile and start the agent with Agent:ApiBaseUrl pointing at the API.
```

Device-facing configuration (no secrets in appsettings; Vault supplies `Ca:Local:PrivateKeyPem`, `Mqtt:Password`,
`Ca:VaultPki:Token`/`SecretId`):

| Key | Purpose |
|-----|---------|
| `DeviceAuth:ForwardedCertificateHeader` | Header a TLS-terminating gateway uses to pass the client certificate (empty = Kestrel mTLS only) |
| `Agent:ApiBaseUrl`, `Agent:MqttHost`, `Agent:MqttPort`, `Agent:MqttTls` | Endpoints returned to agents at enrolment |
| `Ca:Provider` = `Local` / `VaultPki`, `Ca:Local:*`, `Ca:VaultPki:*` | Device CA |
| `Mqtt:Enabled`, `Mqtt:Host`, `Mqtt:Port`, `Mqtt:Tls`, `Mqtt:Username`, `Mqtt:CaCertificateFile` | Command channel |
| `RateLimiting:EnrollmentPerMinute` | Per-IP ceiling on `/api/devices/register` (10) |
| `certificates.device_ttl_days`, `presence.offline_after_seconds` (system configuration) | Certificate validity, presence timeout |

## Tests (169 total, all green: Domain 64, Application 28, Infrastructure 29, EdgeAgent 20, API 28)

New in this phase:

| Test | What it proves |
|------|----------------|
| `LocalCertificateAuthorityTests` (6) | Issued certificate chains to the CA with clientAuth EKU and the requester's key; CN mismatch, malformed CSR and RSA-1024 are rejected with coded errors; validity capped by the CA; unique serials and thumbprints |
| `Register_with_one_time_token_issues_certificate_and_bootstrap_data` | Token format and state; certificate CN and chain; endpoints, pinned signing key, default configuration; inventory shows class, group from the token, hardware facts, certificate thumbprint; token single-use (401) and listed as Used with the device id; duplicate active registration 409 |
| `Register_rejects_unknown_revoked_expired_tokens_class_mismatch_and_bad_csr` | 401 for unknown/revoked/expired tokens (expired token listed as Expired), 403 class mismatch, 422 CSR mismatch without consuming the token, 400 invalid device code |
| `Device_certificate_authenticates_agent_endpoints_and_nothing_else` | `/api/agent/me` with the issued certificate; 401 with challenge when absent or with a user token; device certificate refused on console endpoints; self-signed certificate with the same CN refused; heartbeat -> Online + last seen in the health view; operator revocation -> 403 immediately with reason recorded; re-enrolment of the same code after revocation keeps the device id |
| `Device_renews_its_own_certificate_and_decommission_removes_access` | Renewal only for the caller's own id (403 otherwise); both certificates valid until expiry; decommission revokes, removes the device and both certificates stop working |
| `Inventory_filters_groups_configuration_push_and_maintenance` | Filters by group, class, search, location; group counts and breakdowns; class catalogue; configuration push stored, returned by `/api/agent/me` and published as a `Config` command on the right topic; invalid configuration 400; Maintenance sticky across heartbeats and cleared back to Online; membership removal, duplicate group name 409, delete |
| `Presence_sweep_marks_stale_devices_offline` | A device last seen 10 minutes ago is marked Offline by the sweep and reported offline by the health view |
| `Agent_reports_progress_and_downloads_only_packages_it_was_assigned` | Package download 403 without a target, 200 with one (bytes match the recorded SHA-256), bystander device 403 on link and content, 404 on foreign progress; group delete and device decommission refused (409) while the campaign is active; progress Downloading -> Verifying -> Installing -> Healthy recorded with latency, attempt count and 4 history rows; stale report ignored; device's current version updated; path/body campaign mismatch 422 |

## Completed vs pending

Completed in this phase: everything in the file table above; M3-01..07, M3-09..14 and SEC-03 verified by tests on
the forwarded-certificate path; agent-side certificate renewal.

Pending / not exercised on this machine (documented honestly):

- **TLS handshake path.** Kestrel is configured for client certificates and the scheme validates them, but the
  test host has no TLS, so the mTLS handshake itself (and Mosquitto `require_certificate`) is exercised in Phase 11
  with the compose profile. The header path uses the same handler with real CA-issued certificates.
- **Vault PKI CA** (`VaultPkiCertificateAuthority`) and the **MQTT command publisher** compile but need Vault and
  Mosquitto to run (Phase 11). The dev profile uses the local CA and the in-memory publisher.
- **MQTT presence / last-will bridge** (M3-06 LWT) arrives with the broker integration in Phase 11; the sweep
  already covers lost wills and HTTP-only agents.
- **M3-08 device-model compatibility** stays with the Phase 4 compatibility query; the orchestrator (Phase 7)
  enforces it when selecting targets.
- **M3-12 health grading** from telemetry thresholds and **Error** status come with telemetry ingestion (Phase 8).
- Rate limiting on registration is configured (`enrollment` policy) but not asserted by a test; the login policy
  test in Phase 3 covers the same limiter.
