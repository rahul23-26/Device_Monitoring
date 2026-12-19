# Testing strategy

A function counts as finished when an automatic test proves it. CI runs everything on every push.

| Level | What it checks | Tools | Where |
|-------|----------------|-------|-------|
| Rules | State changes, health limits, drift, compatibility | xUnit | `tests/EdgeAI.Domain.Tests` |
| Packages | Format, signature, tampering | xUnit | `tests/EdgeAI.Application.Tests` |
| Database | Migrations from zero, keys, indexes, seed data | xUnit, real PostgreSQL | `tests/EdgeAI.Infrastructure.Tests` |
| API | Every module through HTTP with sign-in, permissions and errors | xUnit, real PostgreSQL | `tests/EdgeAI.API.Tests` |
| Agent | Download, verification, buffer, inference, restart | xUnit | `tests/EdgeAI.EdgeAgent.Tests` |
| AI services | Training, export to ONNX and TFLite with equal results, inference service | pytest | `ai-services` |
| Console | Session, lists, formats, permissions of pages | Vitest | console `src/**/*.spec.ts` |
| Browser | Every screen in light, dark, mobile and Hindi; the main work with two users | Playwright in Chrome | console `e2e/` |
| Complete system | Installation as documented, demonstration with ten native agents on an empty platform, backup, restore, a second start from the demo snapshot with its ten gateways online again, Kubernetes | Jenkins on one machine with Docker. ARM64 and Kubernetes: the GitHub Actions workflow only (switched off since 19 Dec 2026) | `Jenkinsfile`, `infrastructure/jenkins/stages`; `.github/workflows/ci.yml` |
| Load | Telemetry over mutual TLS while people use the console | Node | `scripts/load-test.mjs` |
| Security | Refused access, tampered packages, limits; scan of packages, images and repository | xUnit, NuGet and npm audit, Trivy | API tests, CI |

## Principles

- Tests use a real PostgreSQL database, not a replacement. Each run creates its own and deletes it.
- Time is controlled in tests of rollouts and locks, so they need no waiting.
- Test data is generated. No data of a real plant is used.
- A fault found by hand gets a test before it is fixed.

## Run the tests

```bash
export EDGEAI_TEST_DB="Host=localhost;Port=5433;Username=postgres;Database=postgres"   # any empty PostgreSQL server
dotnet test EdgeAI.slnx
cd frontend/edge-ai-dashboard && npx ng test --watch=false
EDGEAI_DEMO_PASSWORD=... node e2e/screens.mjs shots https://<server>
EDGEAI_DEMO_PASSWORD=... node e2e/flows.mjs good.onnx faulty.onnx baseline.json shots https://<server>
EDGEAI_DEMO_PASSWORD=... node scripts/load-test.mjs --api https://<server>:7443 --console https://<server>    # test system only
```

Without `EDGEAI_TEST_DB` the database and API tests are skipped, not passed.
