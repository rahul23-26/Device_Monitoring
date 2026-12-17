# Demonstration rehearsal report

Date: 2026-12-17. Result: all five steps of the jury demonstration passed.

## What was run

| Part | Used in this run |
|------|------------------|
| Platform | `EdgeAI.API` over HTTPS with PostgreSQL 17, local signing key and device CA, file storage |
| Devices | 10 separate processes of the real edge agent, each with its own key, certificate, model folder and buffer |
| Device classes | 7 registered as `GATEWAY_X64`, 3 as `GATEWAY_ARM64` |
| Models | ONNX models built by `tools/EdgeAI.ModelForge` from synthetic vibration data |
| Driver | `tools/EdgeAI.DemoRunner`, which uses only the public API |

## Results

| Step | Expected | Measured |
|------|----------|----------|
| 1 Package and sign | Signature verified, version released | 3 versions released |
| Fleet registered | All devices online with their own certificate | 10 online, 2 classes |
| 2 Rollout 10%, then 100% | All devices updated within 30 min | 1 canary device, then all 10 in 39 s |
| 3 Faulty version | Rollback within 120 s, previous version restored | Fault found after 30 s, rollback took 0.3 s, 10 of 10 on the previous version. Only 1 device ever received the faulty version |
| 4 Disconnect a device | Inference continues, nothing lost | 7 of 7 intervals have data; the oldest sample waited 136 s on the device |
| 5 Latency and drift | Visible for all devices | Mean latency 0.16 ms over 26,586 requests; drift alert 64 s after the input changed |
| Data transfer | At least 80% less | 91.5% less than sending raw sensor data |

## Faults found and fixed by the rehearsal

| Fault | Fix | Test |
|-------|-----|------|
| The agent hung at startup: its MQTT connection and its progress reporter needed each other | The worker passes the command handler to the connection | `CompositionTests.Agent_object_graph_can_be_built` |
| A faulty model that answers without errors, but calls everything an anomaly, passed the canary check | Limit `campaign.max_anomaly_rate` (default 0.5) | `HealthPolicyTests.Fails_when_most_results_are_anomalies_although_there_are_no_errors` |
| Without an MQTT broker no command reached a device | `GET /api/agent/commands` (HTTPS long poll) | `CommandChannelTests.Device_collects_its_configuration_over_https` |
| Presence and progress sent over MQTT had no listener on the server | `MqttDeviceBridge` | `CommandChannelTests.Broker_delivers_commands_and_reports_presence_including_the_last_will` |
| A simulated disconnect never ended | The device reconnects by itself after `disconnectSeconds` | `FaultInjectionTests.Simulated_disconnect_ends_by_itself` |
| After registration the agent trusted only the device CA and did not check the server name | System trust or private CA, always with name check | `ServerTrustTests` |

## Not covered by this run

- All agents ran on one Windows x64 PC. The three ARM64 devices were registered as that class, but did not run on ARM64 hardware.
- Commands went over HTTPS. The MQTT path was tested with an in-process broker without TLS, not with Mosquitto.
- TFLite models, MinIO, Vault, and the containers were not part of this run.

## Repeat the run

Start the API, build the models with `tools/EdgeAI.ModelForge`, then:

```
EDGEAI_DEMO_PASSWORD=<administrator password> dotnet run --project tools/EdgeAI.DemoRunner -- \
  --api https://localhost:7443 --agent <folder>/edgeai-agent.dll --models <folder> --devices 10 --report report.md
```

The program ends with code 0 only when every step passed. Add `--ca <file.pem>` for a private server certificate and
`--keep` to leave the fleet running afterwards.
