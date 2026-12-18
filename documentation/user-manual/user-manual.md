# User manual

The console also has a Help page that shows only the tasks of your roles.

## Roles

| Role | Can do |
|------|--------|
| ML engineer | Upload, test, sign and release models; judge anomalies |
| Fleet operator | Add and configure devices; prepare, start and roll back rollouts; judge anomalies |
| Release approver | Approve or reject rollouts; roll back; read the audit log |
| Viewer | Read everything except the system configuration |
| Administrator | Everything, but cannot approve own rollouts |

## Sign in

Open the address of your platform. After five wrong passwords the account is locked for 15 minutes. Language and colours can be
changed at the top right, your password under your name.

## Publish a model

1. Open **Upload and package**. Choose the model, enter a version number such as `1.2.0` and select the ONNX or TFLite file. Add
   the file with the training statistics; without it drift cannot be measured.
2. Choose **Upload, package and sign**. Four steps turn green.
3. Choose **Open version**, then **Test version**. The platform runs the model on generated samples. A red result names the check
   that failed.
4. Choose **Release**. Only released versions can be sent to devices.

**Revoke** withdraws a version for good. Devices refuse it from then on.

## Add a device

1. Open **Enrolment**, choose **New token**, then the device class and group. The token is shown once.
2. Start the agent on the device with this token.
3. The device appears in **Device inventory** as online.

On the page of a device you see its resources, certificate, charts and history. **Maintenance** keeps it out of rollouts.

### A real device with its own model

Any Linux or Windows machine that can reach the platform can be a real device: the agent reads the machine's own CPU, memory, disk,
network and process figures as its sensor stream (sensor source **System**, set in the device configuration or with
`EDGEAGENT_Agent__SensorSource=system` on the device) and records them to a CSV file when `EDGEAGENT_Agent__SampleLogFile` is set.

1. Start the agent on the machine with an enrolment token, the System sensor source and the sample file. Let it run for ten minutes or more while the machine does its normal work.
2. On the platform server run `edgeai-modelforge train <samples.csv> <out-dir>`. It learns what "normal" looks like for that machine and prints the suggested anomaly threshold.
3. Publish the ONNX file from `<out-dir>` as a new version: the input and output specification are in `specs.json`, the drift baseline in `baseline.json`. Package, sign, verify, test and release it as usual.
4. Roll the version out to the device. Set the device's anomaly threshold to the suggested value in its configuration.
5. Watch the device page: the anomaly rate rises when the machine leaves its normal range (a load spike, a memory leak, a network burst), drift alerts appear when its normal shifts, and **Brief me** on the dashboard explains what the figures mean.

## Roll out a version

1. Open **Campaigns** and choose **New campaign**: version, groups, share of the first devices and health limits.
2. Choose **Check devices**. Devices that cannot run the version are listed with the reason.
3. Choose **Ask for approval**. A release approver receives a notification.
4. After the approval choose **Start**. The page shows the progress live.

The first 10% get the version. If they stay healthy for the chosen time, all others follow. If not, the platform restores the
previous version by itself. **Roll back** does the same by hand and needs a reason.

## Approve a rollout

Open **Approvals**. Read the summary, open the rollout if you need details, then choose **Approve** or **Reject**. A rejection
needs a reason. You cannot approve what you prepared yourself.

## Watch the fleet

| Page | Answers |
|------|---------|
| Dashboard | Is everything running? |
| Edge telemetry | Which devices are slow, full or offline? |
| Model performance | Does the new version work as well as the old one? |
| Drift monitoring | Does the sensor data still look like the training data? |
| Anomaly review | Were the reported anomalies real? |
| Reports | What did it cost, and how much was saved? Files for spreadsheets |

### Ask the AI assistant

When the platform has an API key for the assistant, three pages carry a button for it: **Brief me** on the dashboard, **Explain this
campaign** on a campaign page and **Review version** under the test results of a model. The assistant reads the platform's own
records behind the page and answers with a verdict, a short summary, the findings that matter and suggested next steps, with a
confidence level. It answers in the language of the console. The answer is advice: check it against the figures on the page, then use
the usual buttons. Each answer shows the model, the tokens and the cost; the AI usage report adds them up.

### Chat with the AI assistant

The round button with the sparkle at the bottom right of every page opens the chat. Type a question, for example "Which devices
need attention?", "Why did the last deployment roll back?" or "How do I deploy a model to the fleet?", and press Enter
(Shift+Enter starts a new line). On a device, deployment or model page, "this device", "this deployment" or "this model" means the
record on that page, and the first suggested question is about it.

- The assistant answers from the live platform data you may see with your role: a person without `devices.read` gets no device data,
  and users of an organisation only that organisation's records. It can only read. To act, follow the links in the answer to the
  page and use the usual buttons.
- Up to three follow-up questions appear under an answer; click one to ask it. **New conversation** (the circular arrow) clears the
  chat. The conversation stays while the browser tab is open and is removed at sign-out.
- If an answer fails (no network, the AI service is busy), the message says why and **Try again** sends the question again.
- Each answer shows the model, the tokens and the cost. A person can ask at most 12 questions a minute
  (`RateLimiting__AssistantPerMinute`).

## Administration

| Page | Use |
|------|-----|
| Users and roles | New users receive a temporary password, shown once |
| Organisations | Separates plants or customers. Users of an organisation see only its devices |
| Connected systems | Sends notifications to other systems. **Send test** checks the connection |
| Background jobs | Shows whether the automatic work runs |
| Audit log | Who did what |
| System configuration | Limits, prices and switches for optional functions. The second person for rollouts can be switched off here |

## Questions

**A button is missing.** Your role does not include the action.
**A device is offline.** It keeps working and stores its results. They arrive when the connection is back.
**Start is missing on a rollout.** It is not approved yet.
**A figure shows "–".** Nothing was measured in this period.
