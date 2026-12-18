# Phase 10 - Common modules, integration and performance tests

## Objective

Deliver the common modules of the brief that were still missing, and prove the whole system under real conditions.

## Files created / changed

| Path | Purpose |
|------|---------|
| `src/EdgeAI.Domain/Entities/Platform.cs` | Organisations, approvals, reviews, evaluations, webhooks, documents |
| `src/EdgeAI.Application/{Approvals,Organisations,Reviews,Evaluations,Connectors,Documents,Reports}` | One folder per module |
| `src/EdgeAI.Infrastructure/Inference`, `Messaging/WebhookSender.cs` | Runs ONNX models on the platform; sends signed messages |
| `src/EdgeAI.API/Controllers/PlatformControllers.cs`, `Workers/PlatformWorker.cs` | Addresses and background work |
| `database/08_migrations/0003_common_modules.sql` | Seven tables, organisation columns |
| `tests/EdgeAI.API.Tests/PlatformApiTests.cs` | Tests of these modules |
| `scripts/load-test.mjs` | Load test over mutual TLS |
| Console: eight new screens and panels | Approvals, anomaly review, reports, organisations, connected systems, background jobs, help; model tests and documents inside existing pages |

## Implementation summary

- **Second person.** A rollout stores a request with a summary of what will happen. Starting without an approval is refused by the
  rollout code itself, so no address can go around it. A change of the rollout cancels the approval.
- **Organisations.** The filter sits in the database layer and is set from the sign-in token. A forgotten filter in a new query is
  therefore not possible; raw SQL for charts filters explicitly and has a test.
- **Model test.** The normal samples are drawn from the training statistics of the version, the abnormal ones are shifted. The
  faulty demonstration model fails with 100% false alarms.
- **Review list.** At most one entry per device and version in 30 minutes, so one fault does not fill the list.
- **Webhooks** are stored first and sent by a background job, so a slow receiver never delays a rollout.

## Commands and results

See [testing strategy](../../testing/testing-strategy.md) and [test execution report](../../testing/test-execution-report.md).

## Completed and pending

Completed: all modules above, load test, browser test with two users, demonstration with approvals.
Pending: see [limitations](../../limitations.md).
