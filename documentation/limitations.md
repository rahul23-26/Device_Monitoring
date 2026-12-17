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
| Broker | A revoked device certificate is refused by the API at once. The broker accepts it until it expires, but the device can only read its own commands |
| Webhooks | The signature key is derived from the sign-in key. Changing that key changes all webhook keys |
| Documents | Type and content are checked, viruses are not |
| Job counters | Kept in memory; they start again with the platform |
| Language | Help texts are in English only; the AI assistant answers in the language of the console |
| AI assistant | Uses the Claude API or the OpenAI API over the internet: the records it is asked about (campaign, version, fleet figures, device names, alert texts) leave the server for that request. Answers are advice with a confidence level, not actions; the platform never acts on them. Each answer costs money (shown next to it and in the AI usage report); the same question on unchanged data is answered from a 10-minute cache |
| Real devices | The `system` sensor source reads the health of the machine the agent runs on (CPU, memory, disk, network, processes), not an industrial sensor; industrial sensors reach the agent over MQTT. The model trained with `edgeai-modelforge train` is linear (PCA auto-encoder): good at a machine's load, memory or network leaving its normal range, blind to a change that stays inside the training distribution |
| Simulated devices | The demonstration fleet runs the real agent with generated sensor data. Devices of both classes share one machine; the agent itself is built and started on real x64 and ARM64 machines in CI |

## Next steps, in order of value

1. Copy the backup to a second machine and repeat the restore test there.
2. Run the Vault adapters against the company Vault and move the signing key into it.
3. Connect the company directory through Keycloak.
4. Several API instances: move the cache to Valkey and let one instance hold the job lock.
5. Read real sensors through OPC UA or Modbus in the agent.
