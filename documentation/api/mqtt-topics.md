# MQTT topics

What the edge agent and the platform say to each other over the broker. The topic names and the access rules are
defined once, in `src/EdgeAI.Shared/Agent/EdgeTopics.cs`; the agent, the platform, the development broker and the
tests use that file, and the test `DevBrokerTests` checks that the Mosquitto access files list the same topics.

`{code}` is the device code. It is the common name of the device's certificate, so a device cannot choose it.

## Topics

| Topic | Direction | QoS | Retained | Message (JSON) |
|-------|-----------|-----|----------|----------------|
| `edge/{code}/heartbeat` | device → platform | 1 | no | `Heartbeat{agentVersion, uptimeSeconds, currentVersionId?, bufferedItems, at, sensorSource?, testFaults}` |
| `edge/{code}/telemetry` | device → platform | 1 | no | `DeviceTelemetryBatch{samples[], messageId}`; each sample: `sampleId, collectedAt, cpuPercent, memoryPercent, diskPercent, ...` |
| `edge/{code}/inference` | device → platform | 1 | no | `InferenceTelemetryBatch{windows[], messageId}`; each window: `batchId, modelVersionId, windowStart, windowEnd, counts, latencies, dataSource, ...` |
| `edge/{code}/status` | device → platform | 1 | yes | `Presence{online, agentVersion, currentVersionId?, at}`. Also the last will: the broker publishes `online=false` when the session drops |
| `edge/{code}/deployment/status` | device → platform | 1 | no | `DeploymentProgress{campaignId, targetId, status, errorCode?, message?, healthCheckLatencyMs?, activeVersionId?, at}` |
| `edge/{code}/deployment/command` | platform → device | 1 | no | `DeviceCommand{type, commandId, issuedAt, ...}` with `type` = `Deploy`, `Rollback`, `Config` or `Ping` |
| `edge/{code}/sync` | platform → device | 1 | no | `TelemetrySync{messageId, ack?, error?}`, the answer to one upload on `telemetry` or `inference` |

The platform subscribes to `edge/+/heartbeat`, `edge/+/telemetry`, `edge/+/inference`, `edge/+/status` and
`edge/+/deployment/status`. A device subscribes to its own `deployment/command` and `sync`.

A separate, optional topic carries sensor values **into** an agent whose sensor source is `mqtt`:
`sensors/{deviceId}/stream` with `{ts, features{name: value}}`. It belongs to the sensor side (a gateway's local broker
or the plant's broker, `Agent:SensorMqttHost`), not to the platform's broker.

## Delivery: nothing is deleted on the device before the platform has stored it

QoS 1 only says that the broker took the message. It does not say that the platform stored it. Therefore:

1. Every upload carries a `messageId`, and every item in it has its own id (`sampleId`, `batchId`), created on the device.
2. The platform writes the items to PostgreSQL and then publishes `TelemetrySync{messageId, ack{acceptedIds, stored, duplicates, rejectedIds}}`
   on `edge/{code}/sync`.
3. Only then does the agent remove the accepted items from its buffer on disk (SQLite). Rejected ids are dropped as
   well: the platform will never take them.
4. No answer within `Agent:MqttAnswerTimeoutSeconds` (default 15 s): the agent sends the same items
   over HTTPS (`POST /api/telemetry/...`) and stays on HTTPS for 5 minutes.
5. The same item can arrive twice (after a lost answer). The unique keys `(device_id, batch_id)` of the windows and `(device_id, collected_at)` of the samples
   make the second arrival a counted duplicate, not a second row.

`error` in the answer is `invalid` (the message failed validation; the agent drops it) or `unavailable` (the platform
could not store it now, for example without its database; the agent keeps the items).

While the device has no connection at all, windows and samples collect in the buffer (limit `bufferMaxMb` of the device
configuration, oldest first out) and are sent in order when the connection is back.

Commands are also available over HTTPS (`GET /api/agent/commands`), which the agent asks while it has no broker
session. Each command has a `commandId`; the agent remembers the ids it has executed and ignores a repetition.

A pushed command reaches only a device that is connected when it is sent. On top of the push, the agent therefore
**pulls its desired state**: at start and every `Agent:TargetPollSeconds` (default 60) it asks `GET /api/agent/target`
which model it should run, and installs it when the answer is a deploy command (`204`: nothing to do). This is how a
device catches up that was offline longer than its campaign's grace period and was marked `Skipped`: when it is back,
the platform reopens its target and it installs the version the campaign released, unless that version has been
revoked or deprecated since. A deployment that is already running is not started a second time, and a version that is
already active only reports `Healthy` again. An agent without a model asks with `?running=none`: a device that was set up again, or whose
storage was replaced, gets back the version its last successful rollout had installed.

## Who may connect, and to what

| Side | Listener | Proof of identity | May publish | May subscribe |
|------|----------|-------------------|-------------|---------------|
| Device | TLS, port 8883 | Client certificate issued by the platform's device authority; its common name is the device code | `edge/{own code}/heartbeat`, `telemetry`, `inference`, `status`, `deployment/status` | `edge/{own code}/deployment/command`, `edge/{own code}/sync` |
| Platform | Inside the server only (port 1883 of the container network, or 127.0.0.1) | User name `edgeai-api` and password | `edge/+/deployment/command`, `edge/+/sync` | The five device topics with `+` |

Everything else is refused: no connection without a certificate of the device authority (none, another authority's,
self-signed, expired), no topic of another device, no wildcard subscription by a device, no publishing by the platform
on a device's report topics. A certificate whose name contains `/`, `+` or `#` is not a device.

On top of the broker's rules the platform checks each message itself: the device named in the topic must exist and
hold an active certificate that is not revoked and not expired; otherwise the message is ignored and logged.

| Broker | Where the rules are | Checked how |
|--------|--------------------|-------------|
| Mosquitto (Docker Compose, Helm) | `infrastructure/docker/mosquitto/mosquitto.conf`, `acl-devices`, `acl-platform`; the same three files in `infrastructure/helm/edgeai/files/` | The topic lists are compared with `EdgeTopics` by a test. Mosquitto itself was not started on the development machine, see [limitations](../limitations.md) |
| Development broker (`tools/EdgeAI.DevBroker`, for a machine without Docker) | Calls `EdgeTopics.DeviceMayPublish` and the three sibling rules | 36 test cases in `DevBrokerTests`, with real TLS connections and certificates made for the test |

## Trying it

`scripts/local/start-broker.sh` starts the development broker for a local installation, see
[local installation with a real database and a real device](../deployment/local-real-environment.md). Its log shows
every accepted and refused connection, publication and subscription:

```
11:12:48 device ws-realenv-01 connected from 127.0.0.1:51194
refused publish of device gw-1 on edge/gw-2/heartbeat
refused 127.0.0.1:50211: no valid certificate of the device CA
```
