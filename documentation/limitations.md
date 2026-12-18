# Known limitations and next steps

## Parts of the original plan that were not built

| Part | What is used instead | When it would be needed |
|------|----------------------|-------------------------|
| Kafka | Devices write to the API, which answers only after the data is in the database. Nothing can be lost between two systems | Above the measured limit, see the load test in the [test report](testing/test-execution-report.md), or when other systems want the raw stream |
| Valkey | Cache in the memory of the API | With more than one API instance |
| Keycloak | Own sign-in with the same token format | For single sign-on with a company directory |
| SonarQube | Compiler analysers; every warning stops the build | For a quality overview across projects |

## Limits of what was built

| Area | Limit |
|------|-------|
| Scaling | One API instance. Rollouts, presence checks and the other background jobs run inside it. A restart takes seconds and devices keep working meanwhile |
| Organisations | Devices, groups, rollouts, users and figures are separated. The model registry is shared. The organisation of a user cannot be changed later |
| TFLite | Packaged, signed and run through the Python inference service. The model test on the platform reads ONNX only |
| Vault, MinIO | Adapters exist but were not run against real servers. The installation uses secret files and a data volume |
| Cosign | Signatures follow the format cosign expects (`scripts/verify-package-with-cosign.sh`), but the check with the real tool was not run |
| Broker | A revoked device certificate is refused by the API at once. The broker accepts it until it expires, but the device can only read its own commands, and the platform ignores what it publishes |
| Mosquitto | The configuration and access files for Mosquitto were not run against a Mosquitto server: neither Docker nor Mosquitto is installed on the development machine. A test compares their topic lists with the rules in code; the rules themselves were tested with the development broker (`tools/EdgeAI.DevBroker`), which is for a developer's machine and not for a server |
| PostgreSQL 18 | All database checks ran on PostgreSQL 17.5. The containers use `postgres:18` and the scripts use nothing version-specific, but nothing was run on 18 by the project team |
| Docker Compose | `docker-compose.yml` in the root and `infrastructure/docker/compose.yml` were not started on the development machine (no Docker) |
| Linux gateway | The real device of the checks is a Windows PC running the agent on its own metrics. The agent is built and started on Linux x64 and ARM64 in CI, but the systemd unit in `infrastructure/edge-agent/` was not run on a gateway |
| Live updates | The console receives live figures through server-sent events, not SignalR: one direction is enough |
| Webhooks | The signature key is derived from the sign-in key. Changing that key changes all webhook keys |
| Documents | Type and content are checked, viruses are not |
| Job counters | Kept in memory; they start again with the platform |
| Language | Help texts are in English only; the AI assistant answers in the language of the console |
| AI assistant | Uses the Claude API or the OpenAI API over the internet: the records it is asked about (campaign, version, fleet figures, device names, alert texts) leave the server for that request. Answers are advice with a confidence level, not actions; the platform never acts on them. Each answer costs money (shown next to it and in the AI usage report); the same question on unchanged data is answered from a 10-minute cache. The chat sends the person's questions and a snapshot of the data they may read (up to 100 devices, the latest 12 deployments, 20 models) with every question; it does not search beyond that snapshot, and it has no memory beyond the browser tab |
| Models from short recordings | A model trained on a short recording calls everything abnormal once the machine leaves that range. In the check of 18 Dec 2026 a model trained on 20 minutes flagged all data after the disk had filled from 16.3-17.1 % to 18.4 %, and the platform rolled a new rollout of it back. Leave slowly drifting metrics out (`IGNORE=disk_used_pct`) or record for longer |
| Real devices | The `system` sensor source reads the health of the machine the agent runs on (CPU, memory, disk, network, processes), not an industrial sensor; industrial sensors reach the agent over MQTT. The model trained with `edgeai-modelforge train` is linear (PCA auto-encoder): good at a machine's load, memory or network leaving its normal range, blind to a change that stays inside the training distribution |
| Device adapters | Modbus TCP (also RTU through a converter), MQTT with JSON and HTTP with JSON are included. OPC UA, S7, EtherNet/IP, BACnet, CAN, IO-Link, serial ports and vendor SDKs (POS, ticketing, gates, RFID, cameras) are not; the console lists them as "Not included". New ones follow the [adapter SDK](integration/adapter-sdk.md). The adapters were tested against test servers on the loopback interface, not against a physical PLC or vendor system |
| Execution on a gateway | The compatibility check decides correctly that a device without the agent needs its gateway, and the readings of such a device are stored with the device as source. The agent does **not yet** host adapters, build the model input from the readings of the devices behind it and report results in their name: the platform reads these devices itself (`AdapterHost`), and a model check says so with `data_source_connectivity`. A model is never sent to a device without the agent: its device class `NO_RUNTIME` runs no model format. A rollout to a device group that contains such a device is refused as a whole and names the device, so keep these devices out of the groups used for rollouts |
| Projects | A project groups and filters devices. Who may see a device is still decided by its organisation; there are no permissions per project |
| Readings and kept messages | `device_readings` and kept original messages (`payloads/` in the model storage) have no clean-up job yet. Keep "Keep the original message of each read" off unless it is needed |
| Adapter settings | A user with `devices.manage` enters the address a device is read from; the platform then connects to that address from the server. Give this permission only to people who may make the server open such connections |
| Compatibility figures | The memory a model needs is an estimate (twice the file size plus 50 MB). The table of ONNX Runtime versions and operator sets ends at 1.20; for newer versions opset 21 is taken as the lower bound and nothing above it is claimed |
| Device errors | The error center shows errors of adapters. Failures reported by the agent are in the device page and the rollout pages, not yet in the error center |
| Simulated devices | The demonstration fleet runs the real agent with generated sensor data. Devices of both classes share one machine; the agent itself is built and started on real x64 and ARM64 machines in CI |

## Next steps, in order of value

1. Copy the backup to a second machine and repeat the restore test there.
2. Run the Vault adapters against the company Vault and move the signing key into it.
3. Connect the company directory through Keycloak.
4. Several API instances: move the cache to Valkey and let one instance hold the job lock.
5. Read real sensors through OPC UA or Modbus in the agent.
