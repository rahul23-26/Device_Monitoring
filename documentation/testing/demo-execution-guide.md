# Demonstration guide

Duration: about 12 minutes. Everything can also run by itself with one command (see the end).

## One hour before

1. Open `https://<server>/health/ready`: it shows `Healthy`.
2. Start ten simulated gateways: `docker compose --profile demo up -d`. The inventory shows 10 devices online.
3. Create two users: one fleet operator with the role ML engineer added, one release approver. Sign in with the second one in a
   private window, so both are open side by side.
4. Copy the model files to the PC: `docker compose cp fleet:/opt/edgeai/models ./models`. The folder `stage` holds twelve rounds,
   each with a healthy version `2.N.0` and a faulty one `2.N.1`. `baseline.json` belongs to all of them.
5. Run steps 1 to 3 once with round 1.

The platform accepts each file only once. Every rehearsal and the final run therefore take the next round.

## The five steps

| # | Show | Do | Say |
|---|------|----|-----|
| 1 | Package and sign | **Upload and package**, model `vibration-anomaly-ae`, version `2.N.0` with its file and `baseline.json`. Then **Test version**, **Release** | The signature is checked here and again on every device. The test measures quality before anyone gets the model |
| 2 | 10%, then 100% | **New campaign**, group `demo-plant`, watch 20 s, **Check devices**, **Ask for approval**. In the other window **Approve**. Then **Start** | Nobody can roll out alone. One device goes first; after 20 healthy seconds the other nine follow. Two device classes |
| 3 | Faulty version | Upload `2.N.1`. The test shows 100% false alarms: release it anyway, on purpose. Roll it out as in step 2 | Only one device receives it. The limit is exceeded, and the previous version is back within seconds. The limit of the brief is two minutes |
| 4 | Lost connection | Device page, **Configure**, tick **Disconnect from the network** for 120 s | The device turns offline but keeps working. When it returns, the gap in the chart fills |
| 5 | Latency and drift | Dashboard, **Model performance**. On one device set **Input drift** to 0.8 under **Configure**, then open **Drift monitoring** | Latency per version, and the inputs that no longer match the training data |

Close with **Rollback history** (measured duration), **Reports** (less data, cost compared with a cloud) and **Audit log**.

## Figures to have ready

They come from the [test execution report](test-execution-report.md); the pages show the current values.

## If something goes wrong

| Problem | Do |
|---------|----|
| A device is offline | Continue. The rollout skips it or waits; the page shows why |
| The browser warns about the certificate | Trust `platform-ca.crt` on the demonstration PC beforehand |
| No network at the venue | Run the platform on the laptop (way B in the deployment guide) |
| The live run fails | Show the report of the last automatic run |

## Automatic run

```bash
docker compose --profile demo stop fleet
docker compose run --rm fleet --report /var/lib/edgeai-fleet/report.md
```

It performs the five steps through the public API, with a second user for the approvals, and prints a table of expected and
measured values.
