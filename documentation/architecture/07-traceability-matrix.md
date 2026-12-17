# 07 - Requirement-to-Module Traceability Matrix

Status legend: `Planned` (Phase 1), `In progress`, `Implemented` (code merged), `Verified` (named test
passes). Per development rule 16, a row becomes `Verified` only when its test is green in the test
execution report.

## DOM-01 Model Packaging

| Req | Requirement | Module / component | Planned implementation | Planned test | Status |
|-----|-------------|--------------------|------------------------|--------------|--------|
| M1-01 | Upload AI models | ModelService, `POST /api/models/{id}/versions` | `Application/Models/ModelService.UploadVersionAsync`, `Infrastructure/Storage/FileSystemObjectStorage.cs`, `MinioObjectStorage.cs` | `ModelsApiTests.Full_lifecycle_upload_package_sign_verify_release` | Verified (Phase 4) |
| M1-02 | ONNX and TFLite support | `ModelFileInspector` (protobuf / TFL3 structure), manifest `format` | `Application/Models/ModelFileInspector.cs` | `ModelFileInspectorTests.*`, `ModelsApiTests.Upload_rejects_wrong_content_wrong_extension_and_duplicates`, `Tflite_version_targets_only_classes_with_a_python_runtime` | Verified (Phase 4) |
| M1-03 | Extract/register metadata | Manual entry validated on upload (`SpecParsing`); ONNX graph inspection endpoint in the Python service | `Application/Models/ModelDtos.cs`, `ai-services/anomaly-detection/inspect.py` | `SpecParsingTests`, `MetadataExtractionTests` | Implemented (manual) / Planned (Python inspect, Phase 5) |
| M1-04 | Input/output specs | `model_versions.input_spec/output_spec` jsonb, `SpecParsing` | `Application/Models/ModelDtos.cs` | `SpecParsingTests.Rejects_invalid_tensor_specs` | Verified (Phase 4) |
| M1-05 | Compatible device classes | `device_model_compatibility`, `GET .../compatibility` | `ModelService.GetCompatibilityAsync`, `Domain/Rules/CompatibilityRule.cs` | `ModelsApiTests.Tflite_version_targets_only_classes_with_a_python_runtime`, `RulesTests` | Verified (Phase 4) |
| M1-06 | Version history | `GET /api/models/{id}/versions`, UK (model_id, version), checksum dedupe | `ModelService.ListVersionsAsync` | `ModelsApiTests.Upload_rejects_wrong_content_wrong_extension_and_duplicates` | Verified (Phase 4) |
| M1-07 | Package manifests | PackagingService, `EdgeAI.Shared/Manifest`, `Shared/Packaging/PackageWriter` | `Application/Models/PackagingService.cs` | `PackageSecurityTests.Packaging_is_deterministic`, `ModelsApiTests.Full_lifecycle_*` (manifest hashes, classes, baseline) | Verified (Phase 4) |
| M1-08 | Digital signing | SigningService, Vault Transit / local ECDSA P-256 | `Infrastructure/Signing/VaultTransitSigner.cs`, `LocalEcdsaSigner.cs`, `Shared/Security/EcdsaP256.cs` | `PackageSecurityTests.Signature_is_der_encoded_ecdsa_over_sha256_as_cosign_expects`, `ModelsApiTests.Key_rotation_keeps_old_packages_verifiable`; `scripts/verify-package-with-cosign.sh` (cosign binary not available on the dev PC, see phase report) | Verified (local signer); Vault Transit implemented, not yet exercised |
| M1-09 | Verify before deployment | VerificationService (+ CampaignService guard in Phase 7) | `Application/Models/VerificationService.cs`, `Shared/Packaging/PackageVerifier.cs` | `PackageSecurityTests.Tampered_*`, `Unsigned_*`, `Untrusted_*`, `ModelsApiTests.Tampered_package_in_storage_fails_verification_and_blocks_release` | Verified (Phase 4); campaign guard verified (Phase 7) |
| M1-10 | Lifecycle status | `ModelVersionLifecycle` state machine | `Domain/StateMachines/ModelVersionLifecycle.cs` | `ModelVersionLifecycleTests`, `ModelsApiTests.Revoked_version_cannot_be_verified_or_released`, `Editing_specs_after_packaging_resets_to_uploaded_and_requires_repackaging` | Verified (Phase 4) |

## DOM-02 Edge Agent

| Req | Requirement | Component | Planned implementation | Planned test | Status |
|-----|-------------|-----------|------------------------|--------------|--------|
| M2-01 | Register device | EnrollmentService | `EdgeAgent/Identity/EnrollmentService.cs`, `CertificateStore.cs` | end-to-end in Phase 6 (`RegistrationTests`) | Verified (Phase 6, demo) |
| M2-02 | Authenticate | mTLS client cert | `EdgeAgent/Platform/PlatformApiClient.cs`, API `DeviceCertificateAuthHandler` (Phase 6) | `SecurityTests.Agent_Without_Cert_401`, `Revoked_Cert_403` | Verified (Phase 6, demo) |
| M2-03 | Receive deployment instructions | MqttConnection + CommandDispatcher | `EdgeAgent/Commands/*` | `DeploymentTests.Command_dispatcher_parses_envelopes_and_rejects_garbage`; broker session in Phase 11 | Verified (Phase 11: broker sessions counted in CI) |
| M2-04 | Download packages | PackageDownloader (presigned URL / API stream) | `EdgeAgent/Deployment/PackageDownloader.cs` | `DeploymentTests.Download_retries_transient_failures_with_backoff`, `Announced_checksum_mismatch_fails_after_retries` | Verified (Phase 5) |
| M2-05 | Verify integrity + signature | `EdgeAI.Shared/Packaging/PackageVerifier` with pinned keys | `EdgeAgent/Deployment/DeploymentExecutor.Verify` | `DeploymentTests.Tampered_package_fails_verification_and_current_model_stays`, `Unsigned_package_and_unknown_key_are_rejected`, `Manifest_ids_must_match_the_command`, `Package_for_another_device_class_is_refused` | Verified (Phase 5) |
| M2-06 | Install and execute | ModelStore (pointer/symlink swap), runtime load | `EdgeAgent/Deployment/ModelStore.cs` | `DeploymentTests.Deploy_downloads_verifies_installs_health_checks_and_activates`, `Rollback_reactivates_previous_version_locally_without_download`, `Active_model_is_restored_after_restart_and_prune_keeps_current_and_previous` | Verified (Phase 5) |
| M2-07 | Inference on sensor data | InferencePipeline, `IInferenceRuntime` | `EdgeAgent/Inference/*` | `InferenceTests.Onnx_runtime_loads_forged_model_and_scores_normal_input_low_and_outliers_high`, `Faulty_model_variant_scores_everything_as_anomalous` | Verified (ONNX); TFLite via HTTP runtime Implemented |
| M2-08 | Collect results | WindowAggregator | `EdgeAgent/Inference/WindowAggregator.cs` | `InferenceTests.Window_aggregator_computes_counts_quantiles_feature_stats_and_histograms` | Verified (Phase 5) |
| M2-09 | Record latency | per-inference stopwatch, p50/p95/max | same | same, `Quantile_interpolates` | Verified (Phase 5) |
| M2-10 | Errors and resource consumption | ResourceSampler (/proc), error samples | `EdgeAgent/Telemetry/ResourceSampler.cs` | aggregator error samples verified; /proc parsing exercised on Linux in Phase 11 | Verified (Phase 11: agents on Linux report resources) |
| M2-11 | Buffer offline | SqliteBuffer | `EdgeAgent/Telemetry/SqliteBuffer.cs` | `BufferTests.Windows_persist_across_restart_and_are_drained_oldest_first`, `Buffer_is_bounded_and_drops_device_samples_before_windows_and_never_progress` | Verified (Phase 5) |
| M2-12 | Sync after reconnect | TelemetryUploader | `EdgeAgent/Telemetry/TelemetryUploader.cs` | `BufferTests.Uploader_resumes_after_reconnect_without_duplicates_and_keeps_unacknowledged_items` | Verified (Phase 5) |
| M2-13 | Native AOT | `PublishAot`, `edge-agent.Dockerfile` | `EdgeAgent/EdgeAI.EdgeAgent.csproj`, `infrastructure/docker/edge-agent.Dockerfile` | CI `publish -r linux-x64 -p:PublishAot=true` | Verified (Phase 11: built and started on x64 and ARM64) |
| M2-14 | Two device classes | `GATEWAY_X64`, `GATEWAY_ARM64` | seed data, `DeploymentExecutor` class check, compose scale | `DeploymentTests.Package_for_another_device_class_is_refused`, demo fleet | Verified (class guard, demo) |

## DOM-03 Device Fleet Manager

| Req | Requirement | Component | Planned implementation | Planned test | Status |
|-----|-------------|-----------|------------------------|--------------|--------|
| M3-01 | Registration | EnrollmentService (one-time hashed token, atomic claim, CSR -> certificate) | `Application/Devices/EnrollmentService.cs`, `EnrollmentTokenService.cs` | `DevicesApiTests.Register_with_one_time_token_*`, `Register_rejects_*` | Verified (Phase 6) |
| M3-02 | Authentication | DeviceCertificateAuthHandler (chain to device CA, validity, thumbprint lookup, revoked -> 403) | `API/Authentication/DeviceCertificateAuthentication.cs` | `DevicesApiTests.Device_certificate_authenticates_agent_endpoints_and_nothing_else` | Verified (Phase 6) |
| M3-03 | Inventory | `GET /api/devices`, `GET /api/devices/{id}` | `DeviceService.ListAsync/GetAsync` | `DevicesApiTests.Inventory_filters_groups_configuration_push_and_maintenance` | Verified (Phase 6) |
| M3-04 | Grouping | DeviceGroupService (CRUD, membership, delete blocked by active campaign) | `Application/Devices/DeviceGroupService.cs` | `DevicesApiTests.Inventory_filters_*`, `Agent_reports_progress_*` (409 on delete) | Verified (Phase 6) |
| M3-05 | Classification | `device_classes` seed + `GET /api/device-classes` with device counts; token bound to a class | `DeviceClassService` | `DevicesApiTests.Inventory_filters_*`, `Register_rejects_*` (class mismatch 403) | Verified (Phase 6) |
| M3-06 | Status monitoring | PresenceService (heartbeat/ping/progress sightings) + PresenceMonitor sweep (`presence.offline_after_seconds`) | `Application/Devices/PresenceService.cs`, `API/Workers/PresenceMonitor.cs` | `DevicesApiTests.Presence_sweep_marks_stale_devices_offline` | Verified (Phase 6); MQTT LWT bridge Planned (Phase 11) |
| M3-07 | Configuration | `PUT /api/devices/{id}/configuration` -> stored + `Config` DeviceCommand via `ICommandPublisher` (MQTT or in-memory) | `DeviceService.SetConfigurationAsync`, `Infrastructure/Messaging/CommandPublishers.cs` | `DevicesApiTests.Inventory_filters_*` (command observed, invalid config 400) | Verified (Phase 6); broker publish Planned to exercise (Phase 11) |
| M3-08 | Device-model compatibility | Compatibility rule, enforced by campaigns | `Domain/Rules/CompatibilityRule.cs` | `RolloutApiTests.Guards_reject_incompatible_unreleased_overlapping_and_illegal_actions` | Verified (Phase 7) |
| M3-09 | Certificate management | DeviceCertificateService (list, revoke, agent renew) + LocalCertificateAuthority / VaultPkiCertificateAuthority; agent auto-renews before expiry | `Application/Devices/DeviceCertificateService.cs`, `Infrastructure/Security/*CertificateAuthority.cs`, `EdgeAgent/Identity/EnrollmentService.RenewCertificateIfNeededAsync` | `LocalCertificateAuthorityTests` (6), `DevicesApiTests.Device_renews_*`, `Device_certificate_*` | Verified (Phase 6); Vault PKI Planned to exercise (Phase 11) |
| M3-10 | mTLS | Kestrel `AllowCertificate` + DeviceCertificate scheme; gateway header forwarding (`DeviceAuth:ForwardedCertificateHeader`); Mosquitto `require_certificate` | `API/Program.cs`, `API/Authentication/DeviceCertificateAuthentication.cs`, `infrastructure/docker/mosquitto/` | `DevicesApiTests.Device_certificate_*` (header path) | Verified (Phase 6, forwarded-header path); TLS handshake path + Mosquitto Planned (Phase 11) |
| M3-11 | Last-seen | `devices.last_seen_at` set by `/api/agent/me`, heartbeat, ping, progress (telemetry in Phase 8) | `PresenceService.MarkSeenAsync` | `DevicesApiTests.Device_certificate_*` (health shows lastSeenAt) | Verified (Phase 6) |
| M3-12 | Health status | `GET /api/devices/{id}/health` (status, online, last resource snapshot, active deployment, certificate); health grading from telemetry thresholds | `DeviceService.GetHealthAsync` | `DevicesApiTests` (health view) | Endpoint Verified (Phase 6); telemetry-derived grading Planned (Phase 8) |
| M3-13 | Statuses Online/Offline/Maintenance/DeploymentInProgress/Error | `DeviceStatus` enum; `PUT /api/devices/{id}/status` (Maintenance sticky across heartbeats); presence toggles Online/Offline only | `DeviceService.SetStatusAsync`, `PresenceService` | `DevicesApiTests.Inventory_filters_*` | Verified (Phase 6); DeploymentInProgress set by orchestrator (Phase 7) |
| M3-14 | Filters by group/type/location/status | `groupId`, `classId`, `location`, `status`, `health`, `modelVersionId`, `search`, sort whitelist | `DeviceService.ListAsync` | `DevicesApiTests.Inventory_filters_*` | Verified (Phase 6) |

## DOM-04 Rollout Manager

| Req | Requirement | Component | Planned implementation | Planned test | Status |
|-----|-------------|-----------|------------------------|--------------|--------|
| M4-01 | Create campaigns | CampaignService, `POST /api/deployments` | `Application/Deployments/CampaignService.cs` | `RolloutApiTests.Rollout_goes_to_ten_percent_then_to_the_whole_fleet` | Verified (Phase 7) |
| M4-02 | Select model version | Version must be Released | `Application/Deployments/CampaignService.cs` | `RolloutApiTests.Guards_reject_incompatible_unreleased_overlapping_and_illegal_actions` | Verified (Phase 7) |
| M4-03 | Select device groups | `deployment_campaign_groups` | `Application/Deployments/CampaignService.cs` | `RolloutApiTests.Rollout_goes_to_ten_percent_then_to_the_whole_fleet` | Verified (Phase 7) |
| M4-04 | Validate compatibility | `/validate`; checked on create and start | `Application/Deployments/CampaignService.cs` | `RolloutApiTests.Guards_reject_incompatible_unreleased_overlapping_and_illegal_actions` | Verified (Phase 7) |
| M4-05 | Start staged deployment | `/start`, target snapshot | `Application/Deployments/RolloutOrchestrator.cs` | `RolloutApiTests.Rollout_goes_to_ten_percent_then_to_the_whole_fleet` | Verified (Phase 7) |
| M4-06 | Deploy to first 10% | Canary wave = ceil(10 %), at least 1 | `Application/Deployments/RolloutOrchestrator.cs` | `RolloutApiTests.Rollout_goes_to_ten_percent_then_to_the_whole_fleet` | Verified (Phase 7) |
| M4-07 | Monitor health | Health evaluation from device reports and telemetry | `Application/Deployments/RolloutOrchestrator.cs` | `RolloutApiTests.High_error_rate_in_telemetry_rolls_back_devices_that_reported_healthy`, `RolloutApiTests.Slow_install_does_not_consume_the_health_window_but_a_stuck_one_fails` | Verified (Phase 7) |
| M4-08 | Continue to 100% | Promotion after health passes | `Application/Deployments/RolloutOrchestrator.cs` | `RolloutApiTests.Rollout_goes_to_ten_percent_then_to_the_whole_fleet` | Verified (Phase 7) |
| M4-09 | Stop on failure | Campaign stops on failure | `Application/Deployments/RolloutOrchestrator.cs` | `RolloutApiTests.Faulty_version_fails_the_canary_and_rolls_back_within_two_minutes` | Verified (Phase 7) |
| M4-10 | Automatic rollback | Rollback command to every affected device | `Application/Deployments/RolloutOrchestrator.cs` | `RolloutApiTests.Faulty_version_fails_the_canary_and_rolls_back_within_two_minutes`, `RolloutApiTests.High_error_rate_in_telemetry_rolls_back_devices_that_reported_healthy` | Verified (Phase 7) with simulated devices; real-device timing in Phase 10/11 |
| M4-11 | Deployment history | `deployment_history`, `/history` | `Application/Deployments/RolloutOrchestrator.cs` | `RolloutApiTests.Rollout_goes_to_ten_percent_then_to_the_whole_fleet` | Verified (Phase 7) |
| M4-12 | Statuses (8) | Campaign state machine | `Domain/StateMachines` | `RolloutApiTests.Guards_reject_incompatible_unreleased_overlapping_and_illegal_actions` | Verified (Phase 7) |
| M4-13 | Prevent incompatible deployment | Guard on create and start | `Application/Deployments/CampaignService.cs` | `RolloutApiTests.Guards_reject_incompatible_unreleased_overlapping_and_illegal_actions` | Verified (Phase 7) |
| M4-14 | Audit all actions | Audit log entries for campaign actions | `Application/Deployments/CampaignService.cs` | `RolloutApiTests.Rollout_goes_to_ten_percent_then_to_the_whole_fleet` | Verified (Phase 7); start action asserted |

## DOM-05 Telemetry and Drift

| Req | Requirement | Component | Planned implementation | Planned test | Status |
|-----|-------------|-----------|------------------------|--------------|--------|
| M5-01 | Latency, counts, success/failure | `inference_telemetry`, `POST /api/telemetry/inference` | `Application/Telemetry/TelemetryIngestService.cs` | `TelemetryApiTests.Batches_are_stored_once_and_invalid_windows_are_rejected_without_blocking_the_rest` | Verified (Phase 8) |
| M5-02 | CPU/memory/disk | `device_telemetry`, `POST /api/telemetry/device` | `Application/Telemetry/TelemetryIngestService.cs` | `TelemetryApiTests.Buffered_samples_arrive_later_and_the_delay_is_visible` | Verified (Phase 8) |
| M5-03 | Connectivity | Presence, upload delay and buffered items per bucket | `Infrastructure/Telemetry/TelemetryQueryService.cs` | `TelemetryApiTests.Buffered_samples_arrive_later_and_the_delay_is_visible`, `TelemetryApiTests.Device_health_follows_telemetry_and_alerts_on_change_only` | Verified (Phase 8) |
| M5-04 | Model execution errors | `error_samples`, `/telemetry/errors` | `Infrastructure/Telemetry/TelemetryQueryService.cs` | `TelemetryApiTests.Dashboard_reports_the_twelve_kpis_savings_errors_and_streams_updates` | Verified (Phase 8) |
| M5-05 | Model version info | `model_version_id` on every window | `Application/Telemetry/TelemetryIngestService.cs` | `TelemetryApiTests.Batches_are_stored_once_and_invalid_windows_are_rejected_without_blocking_the_rest` | Verified (Phase 8) |
| M5-06 | Input drift indicators | PSI and mean shift per input, fleet and device | `Application/Telemetry/MonitoringService.cs` | `TelemetryApiTests.Shifted_input_raises_drift_once_and_clears_when_the_input_returns_to_normal` | Verified (Phase 8) |
| M5-07 | Real-time monitoring | Server-sent events on `/telemetry/stream` | `API/Controllers/TelemetryController.cs` | `TelemetryApiTests.Dashboard_reports_the_twelve_kpis_savings_errors_and_streams_updates` | Verified (Phase 8) |
| M5-08 | Device-wise metrics | `/telemetry/devices/{id}` | `Infrastructure/Telemetry/TelemetryQueryService.cs` | `TelemetryApiTests.Buffered_samples_arrive_later_and_the_delay_is_visible` | Verified (Phase 8) |
| M5-09 | Model-wise metrics | `/telemetry/models/{id}` with version comparison | `Infrastructure/Telemetry/TelemetryQueryService.cs` | `TelemetryApiTests.Dashboard_reports_the_twelve_kpis_savings_errors_and_streams_updates` | Verified (Phase 8) |
| M5-10 | Historical trends | Time-bucketed series | `Infrastructure/Telemetry/TelemetryQueryService.cs` | `TelemetryApiTests.Batches_are_stored_once_and_invalid_windows_are_rejected_without_blocking_the_rest`, `TelemetryApiTests.Buffered_samples_arrive_later_and_the_delay_is_visible` | Verified (Phase 8) |
| M5-11 | Error analysis | Grouped by code, device and version | `Infrastructure/Telemetry/TelemetryQueryService.cs` | `TelemetryApiTests.Dashboard_reports_the_twelve_kpis_savings_errors_and_streams_updates` | Verified (Phase 8) |
| M5-12 | Health alerts | Alerts for health, offline devices and drift | `Application/Telemetry/MonitoringService.cs` | `TelemetryApiTests.Device_health_follows_telemetry_and_alerts_on_change_only`, `TelemetryApiTests.Shifted_input_raises_drift_once_and_clears_when_the_input_returns_to_normal` | Verified (Phase 8) |
| M5-13 | All metrics in central console | Angular telemetry screens | `frontend/edge-ai-dashboard/src/app/features/monitoring` | `e2e/screens.mjs`, `format.spec.ts` | Verified (Phase 9) |

## Console (section 4), security (8), performance (9), demo (10), tests (11), docs (12)

| Req | Requirement | Implementation | Test / evidence | Status |
|-----|-------------|----------------|-----------------|--------|
| UI-01..17 | 17 screens | `frontend/edge-ai-dashboard/src/app/features/*` | `e2e/screens.mjs` (all screens), `e2e/flows.mjs` (write actions), 33 unit tests; list in `sdlc/phases/phase-09-console.md` | Verified (Phase 9) |
| UI-KPI | 12 dashboard KPIs | `GET /api/telemetry/dashboard`, `Infrastructure/Telemetry/TelemetryQueryService.cs` | `TelemetryApiTests.Dashboard_reports_the_twelve_kpis_savings_errors_and_streams_updates` | Verified (Phase 8 server, Phase 9 screen) |
| SEC-01 | JWT auth | `Application/Auth` | `AuthApiTests` | Verified (Phase 3) |
| SEC-02 | RBAC server-side | `PermissionPolicyProvider` | `AuthApiTests.Viewer_*`, `ModelsApiTests.Model_endpoints_require_permissions` | Verified (Phase 3/4) |
| SEC-03 | Secure device auth / mTLS | see M3-02, M3-10; device certificates open no console endpoint, user tokens open no agent endpoint | `DevicesApiTests.Device_certificate_*`; demo over real TLS connections | Verified (Phase 11) |
| SEC-04 | Signed packages + SHA-256 | see M1-08, M2-05 | `PackageSecurityTests` (platform), `DeploymentTests` (agent) | Verified (Phase 4/5) |
| SEC-05 | Secrets outside source | Vault provider, empty appsettings, MinIO/Transit credentials from Vault | Trivy secret scan in CI | Verified (Phase 11); Vault adapter not run |
| SEC-06 | Upload validation | `ModelFileInspector` + size/extension from system configuration | `ModelFileInspectorTests`, `ModelsApiTests.Upload_rejects_*` | Verified (Phase 4) |
| SEC-07 | Rate limiting | ASP.NET rate limiter / Kong | `AuthApiTests.Login_rate_limited_429` | Verified (Phase 3) |
| SEC-08 | Audit logging | `IAuditWriter` | `AuthApiTests` (denied/success audit), model actions audited | Verified (Phase 3) |
| SEC-09 | Input validation | FluentValidation | `AuthApiTests.Empty_credentials_*`, `SpecParsingTests` | Verified (Phase 3/4) |
| SEC-10 | HTTPS | Kestrel/Kong TLS | CI step "Browser and device entry": HTTP answers 308 | Verified (Phase 11) |
| SEC-11 | No hardcoded credentials | policy + CI scan | Trivy secret scan in CI | Verified (Phase 11) |
| SEC-12 | No unauthorised model execution | agent refuses unverified packages and foreign classes | `DeploymentTests.*` | Verified (Phase 5) |
| PERF-01 | Fleet deployment <= 30 min | measured in demo | `testing/test-execution-report.md` | Verified |
| PERF-02 | 100% failed-update recovery | `RollbackTests` | `testing/test-execution-report.md` | Verified |
| PERF-03 | >= 80% transfer reduction | `/telemetry/transfer-savings` | `testing/test-execution-report.md` | Verified |
| PERF-04 | >= 2 device classes | seed + fleet | `testing/test-execution-report.md` | Verified |
| DEMO-01..13 | 13 demo steps | `tools/EdgeAI.DemoRunner`, `08-demo-strategy.md` | `documentation/testing/demo-rehearsal-report.md` (five jury steps); `e2e/flows.mjs` (same steps in the console) | Verified locally (Phase 9); server rehearsal open |
| TEST-01..11 | 11 test categories | `tests/*` | `testing/test-execution-report.md` | Verified |
| DOC-01..17 | 17 documents | `documentation/*` | README index | Done |

## Common modules

All 34 modules of the brief with code and proof: [module catalogue](../modules/module-catalogue.md).
