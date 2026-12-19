# Automatic training on every device

From agent version 0.3.0 and platform migration `20261219070045_AutomaticTraining`. Console: Models > Automatic Training (`/training`).

A device that is connected and enrolled needs no model made for it by hand. Its agent keeps its readings, sends them to the
platform and trains a model of its own readings. The platform signs that model, tests it and rolls it out back to the device,
with health checks and automatic rollback. Devices of one kind that deliver the same readings also get one shared model,
trained on the platform. A person distributes the shared model.

Nothing assumes one model or one set of inputs for all devices. Each device trains on the readings it actually delivers,
for example 12 system metrics of a PC or 4 values of a pump read over MQTT. A model is tied to that set of readings by its
schema key. Devices are grouped for a shared model only when their class and their schema key are the same.

## Words

| Word | Meaning |
|------|---------|
| Reading | One sample of all values of a device, kept every 10 seconds (the sensor source delivers more often; the others are dropped) |
| Inputs, feature set | The names of the values of a reading, in ordinal order. A model's input vector has this order |
| Schema key | The first 12 hexadecimal digits of SHA-256 over the sorted input names. The same inputs give the same key on every device |
| Dataset | The readings of one device for one schema key: on the device (CSV files) and on the platform (`training_readings`) |
| Holdout | The newest 20% of the readings. A model is trained on the older ones and tested on these |
| False-alarm rate | Share of the holdout readings (normal operation) that the model flags at its threshold |
| Own model | `auto-<device code>`, trained on the device on its own readings, version `1.0.N` |
| Shared model | `shared-<class>-<schema key>`, trained on the platform on the readings of several devices |

## On each device (agent)

| Step | What happens | Setting (`agent.json` / `EDGEAGENT_Agent__*`) |
|------|--------------|----------------------------------------------|
| Collect | Every sensor sample goes through the inference pipeline. One sample every 10 seconds is appended to `data/training/readings-yyyyMMdd-HHmmss.csv` (header `ts` and the input names). A new file starts each day and whenever the inputs change. Files older than 7 days are deleted | `TrainingReadingSeconds` 10, `TrainingKeepDays` 7 |
| Send | Every 60 seconds the readings not sent yet go to `POST /api/agent/training/readings`, at most 500 per request. The time of the last reading sent is kept in `data/training/upload.position`, so a restart or a time without network sends exactly what is missing. A platform without the endpoint is asked again every 10 minutes | `TrainingUploadReadings` true |
| Decide | Every 15 minutes: training is due when 1,080 readings (3 hours) are kept and no model was trained yet for these inputs, or when 8,640 new readings (one day) came in since the last training. After a training that gave no model (rejected in its test, or failed) 360 new readings (one hour) are enough, from agent 0.3.1: see "A first model that fails its test" below | `TrainingCheckMinutes` 15, `TrainingMinSamples` 1080, `TrainingRetrainSamples` 8640, `TrainingRetrySamples` 360 |
| Train | A linear auto-encoder (principal components that explain 80% of the variance, as ReLU pairs) on the older 80% of up to 7 days of readings. Threshold: 3 times the 99th percentile of the training scores, at least 1 | |
| Test | The new model and the model in use are scored on the same newest 20%. The model in use runs in its own runtime with the threshold it runs with on the device | `TrainingMaxFalseAlarmRate` 0.02 |
| Compare | The new model fails above 2% false alarms: run reported as rejected. It replaces the model in use when no model runs, when the model in use needs inputs the device does not deliver, when the model in use is above 2%, or when the new one has at least 0.5 percentage points fewer false alarms. Otherwise the model in use stays: run reported as kept | |
| ONNX | A replacing model is written as ONNX (opset 13: standardise, MatMul and Relu, mean squared error as output `reconstruction_error`) and kept in `data/training/models/` (the newest 5) | |
| Report | Every run goes to `POST /api/agent/training/runs` with inputs, sizes, components, threshold, both false-alarm rates and the version in use. A replacing model also carries its ONNX file (base64) and the statistics of its inputs. The report is kept in `data/training/pending-run.json` until the platform has it | |
| Run | The device runs the model only when it arrives as a signed package through a rollout, like any other model. The threshold it was tested with travels in the signed manifest (`anomalyThreshold`) and replaces the device setting while this model runs | |

Set `Training` to false to stop training on a device. It then still sends its readings unless `TrainingUploadReadings` is false.

### A first model that fails its test

The model is tested on the newest fifth of the readings. A device whose use changed shortly before the training fails that test: a
PC that was idle at night and is worked on in the morning has learnt the quiet hours and flags the busy ones. On 15 hours of
recorded readings of a real PC (WS-01, 17 to 18 Dec 2026, one reading every 10 seconds), 10 of 12 three-hour windows gave a model
with at most 0.5% false alarms; the two that failed (44% and 51%) ended in the first hours of the working day. An hour later the
older readings include the new use: started at 06:47, the first model at 09:49 failed with 67% and the next one at 10:50 passed
with 0.7%. So after a training that gave no model the agent trains again after one hour of new readings (`TrainingRetrySamples`),
not after a day. Every attempt is reported: the Training page shows it as rejected, with its false-alarm rate.

## On the platform

| Step | What happens |
|------|--------------|
| Datasets | `POST /api/agent/training/readings` stores each reading once per device, schema key and time (to the microsecond), so a resent batch adds nothing. Readings with a wrong number of values, values that are not numbers, more than 5 minutes in the future or older than 30 days are skipped without an error. The readings stay 14 days (`training.readings_retention_days`) |
| Own model | The training worker (every 30 s, job `training-register`) takes each reported model as the user `auto-training`, a system account that cannot sign in. Steps: register as the next version `1.0.N` of `auto-<device code>`; package, sign and verify; test it on the device's newest 2,000 readings on the platform, with faults made by moving a third of the inputs 4 to 8 standard deviations; release. Then a rollout to the group `Only <device code>` with 100% canary and automatic rollback |
| Approval | A rollout of an own model trained on the device does not wait for approval (`training.auto_deploy_device_models`, true). The rollout still checks health and rolls back. Set the setting to false and these models wait on the Training page like shared models |
| Same model | A model with exactly the same file as an earlier version (the same readings) is rejected as "Nothing new" |
| Shared model | Every 30 minutes (job `training-shared`, or "Train Now" on the Training page) for each class and schema key with at least 2 devices (`training.shared_min_devices`) with at least 1,080 readings (`training.min_samples`). It runs again when a device joined, the readings grew by 25% (`training.shared_retrain_growth`) or a failed run is an hour old. Inputs that describe the machine rather than its behaviour are left out: an input whose level differs between devices by more than twice its spread on each device, such as disk use, installed memory or process count. The newest 20% of each device is held out. The model must keep the false alarms of at least 2 devices at or below 2% (`training.max_false_alarm_rate`). It is registered, signed, tested on the held-out readings of the devices it fits, and released. Then it waits for a person |
| Distribute | "Distribute" on the Training page (`deployments.manage`) prepares a rollout of the shared model to the devices it fits. The rollout is started and, where required, approved like any other |
| Follow | `training-register` also follows the rollouts: successful marks the run Deployed; failed, rolled back or cancelled marks it Rolled back (the device runs its previous model) |
| Retention | Job `training-prune` deletes readings past the retention period and recounts the datasets |

Statuses of a run: Received (the device sent a model), Kept (the model in use stays), Rejected (failed a test, or nothing new),
Failed (could not be finished; the reason says why), Waiting for distribution, Rolling out, Deployed, Rolled back.

Every model is tied to the device ID (own models), the device class and category, the input names and schema key, and the
model version. The training run records these, the Training page and `GET /api/training/runs` show them, and the release notes
of each version repeat them.

## The first run on a real PC

WS-01 is a Windows PC that had no model. Its first run on 19 Dec 2026 (agent 0.3.1; started as 0.3.0 and updated at 15:32),
from the agent's log and the platform's tables. Nobody clicked anything.

| Time | Where | What |
|------|-------|------|
| 15:19:55 | Device | The agent starts to keep one reading every 10 seconds (10 inputs: CPU, memory, disk, network, processes) |
| 18:33:09 | Device | Training starts on the 1,102 readings kept: 882 to train, the newest 220 to test |
| 18:33:17 | Device | Model ready: 4 components explain 86% of the variance, threshold 4.08, 2 of the 220 test readings flagged (0.9%). No model runs on the device, so the new one replaces |
| 18:33:25 | Platform | The run and its ONNX file (1,504 bytes) have arrived: Received |
| 18:33:33 | Platform | Registered as `auto-ws-01` 1.0.1, packaged and signed |
| 18:33:44 | Platform | Tested on 1,100 readings of the device and 400 faults made from them: 6 false alarms (0.55%), 341 faults found (85%), AUC 0.995, p95 0.05 ms. Passed, released a second later |
| 18:33:47 | Platform | Rollout `auto-ws-01 1.0.1 to WS-01` started, without approval |
| 18:34:03 | Device | Package (3,527 bytes) downloaded, verified and installed |
| 18:34:06 | Device | Health check passed (0.2 ms); the model runs |
| 18:35:10 | Platform | Rollout successful after the health window; the run is marked Deployed at 18:35:30 |

From the start of the training to the model running on the device: 57 seconds. In its first 15 minutes the model scored 2,330
samples and flagged 1; in its first hour 11,606 and 17 (0.15%).

## The first shared models

The same evening on the nine simulated gateways of the local demo (agent 0.3.1, 16 sensor inputs, model in use
`vibration-anomaly-ae` 1.1.0). Six are of the class Industrial PC gateway (x86-64), three of Compact ARM gateway (arm64).

- 19:17:39 to 19:18:16: each gateway trained on its 1,096 to 1,115 readings and scored the new model and the model in use on
  its newest 219 to 223 readings. Neither flagged one, so every run is reported as Kept: "the model in use still fits (0.0 %
  false alarms, the new one 0.0 %)". No model was sent.
- 19:34: the platform's shared training, which runs every 30 minutes, found two groups: one per class, with the same inputs.

| Shared model | Devices | Readings to train / held out | Threshold | Test on the held-out readings and 400 faults made from them |
|--------------|---------|------------------------------|-----------|--------------------------------------------------------------|
| `shared-gateway-arm64-c73eeeff7b11` 1.0.1 | 3 | 2,854 / 712 | 3.33 | No false alarm, 359 faults found (90%), AUC 1.000 |
| `shared-gateway-x64-c73eeeff7b11` 1.0.1 | 6 | 5,726 / 1,427 | 3.42 | No false alarm, 349 faults found (87%), AUC 0.9999 |

No input was left out: the gateways deliver the same 16 inputs at the same levels. Both models are released and wait on the
Training page until a person distributes them.

## Settings

| Key | Default | Meaning |
|-----|---------|---------|
| `training.enabled` | true | The platform registers reported models and trains shared models |
| `training.auto_deploy_device_models` | true | Own models of a device are rolled out to it without approval |
| `training.min_samples` | 1080 | Readings a device needs before it counts for a shared model |
| `training.shared_min_devices` | 2 | Devices a shared model must fit |
| `training.max_false_alarm_rate` | 0.02 | Highest false-alarm rate of a shared model on each device's newest readings |
| `training.shared_retrain_growth` | 0.25 | Growth of the readings after which a shared model is trained again |
| `training.readings_retention_days` | 14 | Days the platform keeps training readings |

## Why the platform's test uses real readings here

The platform's usual model test (`EvaluationService`) draws each input of a "normal" sample on its own from the histogram of
the training data. That keeps the spread of each input but not how inputs move together. A model of a real PC has learnt, for
example, that network traffic follows CPU load, so it flags such random combinations. In the tests one such model flagged 17% of
these samples, although it had passed its test on the device's real readings. For trained models the test therefore uses real
readings: those of the device, or the held-out readings for a shared model. The faults are made from those readings. Uploads
made by hand are tested as before.

## Database

Tables `training_datasets`, `training_readings` (BRIN index on time) and `training_runs`, and the column
`model_versions.anomaly_threshold`. Scripts: `database/02_tables/033_automatic_training.sql`,
`database/08_migrations/0008_automatic_training.sql`.

## Limits

- One model type: the linear auto-encoder for anomaly detection. Other tasks, such as classification or forecasting, are not
  trained automatically.
- A first model knows only the hours it was trained on, also when it passed its test. On the recording of WS-01 (see "A first
  model that fails its test"), models trained in the evening with someone at work on the PC (started 20:09 and 21:10) flagged
  0.2% of all readings until 11:00 the next day. Models trained on the quiet night (eight starts, 22:11 to 05:16) flagged 19% to
  72% of the readings that followed, nearly all of them in the working morning. The device keeps such a model until its next
  training, one day of new readings later; by then the readings hold both kinds of hours. A new device is best started while it
  does its usual work.
- The platform's input-drift check compares the last 10 minutes (`drift.window_minutes`) with the readings a model was trained
  on. It is made for sensors with a steady level. The inputs of a PC change by the hour, so a model of a PC is reported with
  critical drift within minutes: `auto-ws-01` 1.0.1 three minutes after it started, led by the disk level (59% used; 32% to 55%
  while the model was trained), although the model flagged 1 of 2,330 samples. An alert is sent each time the level of an
  input rises: 14 alerts in the model's first hour, 13 of them critical, led in turn by the CPU, memory and network inputs. The
  models made by hand for the same PC were reported the same way. For a PC the alert means "the PC does something else than
  in the training hours", not "the model is wrong".
- A device that does not send its readings (`TrainingUploadReadings` false) has its model tested on the platform with
  generated samples, which a model of correlated readings may fail.
- Shared groups and shared runs are shown to platform users only. Users of an organisation see the datasets and runs of
  their own devices.

## Tests

`TrainingTests` (agent): the computed score equals the ONNX Runtime output; holdout split; comparison rules; inputs left out
of shared models; the reading log (one per 10 s, files per feature set, restart, retention); upload with retry and position;
training when due, the report kept until sent, a rejected first model trained again after an hour of new readings, the model
in use kept when the new one is not better, replaced when the device's behaviour changed.
`TrainingApiTests` (platform, PostgreSQL): idempotent readings; a reported model registered,
released and rolled out without approval although approval is required; rolled back when it fails on the device; "nothing new"
for the same model; deployed; a shared model trained without the machine-specific input and distributed by a person; who may
call what. Console: `features/training/training.spec.ts`.
