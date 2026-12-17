# 08 - Final Demonstration Strategy

The demo is executed from `documentation/demo-execution-guide.md` (Phase 12) against the `dev` Compose
profile on one laptop. Every step is also automated as an integration test so the same script proves
the acceptance criteria.

## Fleet used in the demo

| Item | Value |
|------|-------|
| Simulated devices | 20 containers: 12 x `GATEWAY_X64`, 8 x `GATEWAY_ARM64` (arm64 under QEMU, or x64 build with class override when QEMU is unavailable - stated in the report) |
| Groups | `plant-a-line-1` (10 devices), `plant-a-line-2` (6), `plant-b` (4) |
| Models | `vibration-anomaly-ae` v1.0.0 (ONNX, both classes), v1.1.0 (ONNX, both classes, healthy), v1.2.0 (ONNX, **faulty**: loads and answers without errors, but reports every input as an anomaly), v1.0.0-tflite (TFLite, x64 only) |
| Sensor source | In-agent simulated stream by default; Python generator over MQTT for drift injection |

## Step-by-step mapping

| Spec step | Action in console | Proof shown | Automated test |
|-----------|-------------------|-------------|----------------|
| 1 Upload + package | Models -> Upload wizard: file, specs, classes -> Package | Version `Uploaded` -> `Packaged`, manifest viewer, checksum | `PackagingTests.Package_Creates_Manifest_With_File_Hashes` |
| 2 Sign + verify | Version -> Sign -> Verify | `Signed` -> `Verified`, key id, cosign command output | `SigningTests.*`, CI cosign job |
| 3 Register fleet (2 classes) | `make demo-fleet` starts 20 agents with enrollment tokens | Device inventory shows 20 Online, class filter works | `RegistrationTests.Device_Registers_With_Token_And_Csr` |
| 4 Create campaign | Deployments -> New: v1.1.0, groups line-1 + line-2 | Validation report: 16 compatible; TFLite version against ARM64 shows rejection (`422`) | `CampaignTests.Rejects_Incompatible_Targets` |
| 5 Deploy 10% | Start | Status `Canary`, 2 of 16 targets Notified -> Healthy, live SSE updates | `RolloutTests.Canary_Wave_Is_Ten_Percent` |
| 6 Validate health | Rollout monitoring panel | Health evaluations: install ok, error rate 0%, p95 within limit | `HealthEvaluatorTests.Passes_When_All_Canary_Healthy` |
| 7 Complete 100% | Automatic promotion after window (or Promote) | Status `Successful`; 16 devices on v1.1.0; campaign duration shown vs 30-min target | `RolloutTests.Promotes_To_Full_After_Health_Pass` |
| 8 Push faulty version | New campaign with v1.2.0 on same groups, start | The canary exceeds the anomaly limit (`campaign.max_anomaly_rate`) within the health window | `HealthPolicyTests.Fails_when_most_results_are_anomalies_although_there_are_no_errors` |
| 9 Auto rollback <= 2 min | No action | Status `Failed` -> `RollingBack` -> `RolledBack`; Rollback history shows `duration_ms`; devices back on v1.1.0 | `RollbackTests.Auto_Rollback_Completes_Within_Two_Minutes` |
| 10 Disconnect device | Device details -> Simulate disconnect (fault-injection switch) or `docker network disconnect` | Device turns `Offline` (LWT) within presence timeout | `PresenceTests.Lwt_Marks_Offline` |
| 11 Offline inference + buffer | Wait 2-3 min | Agent log shows windows buffered; device telemetry (last known) shows buffered items growing | `BufferTests.Windows_Persist_While_Offline` |
| 12 Reconnect + sync | Reconnect | Telemetry gap fills in with correct timestamps; no duplicates; buffered items -> 0 | `SyncTests.Reconnect_Uploads_All_Without_Duplicates` |
| 13 Dashboard | Main dashboard, telemetry, drift screens | 12 KPIs, latency/error/resource charts, PSI drift Warning after generator drift injection, transfer savings >= 80% | `DashboardQueryTests.*`, `DriftTests.Psi_Raises_Warning_On_Shift` |

## Metrics captured during the demo

- Fleet deployment time (campaign start -> success) for 16 devices.
- Rollback latency (`detected_at` -> `completed_at`).
- Transfer reduction (`bytes_raw_input` vs `bytes_uploaded`).
- Ingestion throughput from the k6 run (windows/second sustained).

All four are reported in `documentation/testing/test-execution-report.md` with the measured values,
never as assumed figures.
