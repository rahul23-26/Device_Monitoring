# Universal Edge AI Deployment Framework

SARJAN 2.0 - Use Case 31. A standalone, production-grade platform to package, sign, deploy, monitor and
roll back AI models (ONNX / TFLite) on heterogeneous Linux edge gateways, with staged OTA rollouts,
automatic rollback, offline buffering and a central Angular console.

## Status

| Phase | State |
|-------|-------|
| 1 Architecture | Approved 2026-12-17 |
| 2 Database design and migrations | Delivered (`documentation/sdlc/phases/phase-02-database.md`) |
| 3 Backend setup and authentication | Delivered, 100 tests green (`documentation/sdlc/phases/phase-03-backend-auth.md`) |
| 4 Model packaging and signature verification | Delivered, 136 tests green (`documentation/sdlc/phases/phase-04-model-packaging.md`) |
| 5 Edge agent and AI services | Delivered, 156 tests green (`documentation/sdlc/phases/phase-05-edge-agent.md`) |
| 6 Device fleet management | Delivered, 169 tests green (`documentation/sdlc/phases/phase-06-device-fleet.md`) |
| 7 Staged rollout and automatic rollback | Delivered, 177 tests green (`documentation/sdlc/phases/phase-07-rollout-rollback.md`) |
| 8 Telemetry, device health and drift | Delivered, 194 tests green (`documentation/sdlc/phases/phase-08-telemetry-drift.md`) |
| Demo rehearsal: five jury steps with 10 agent processes | Passed, 206 tests green (`documentation/testing/demo-rehearsal-report.md`) |
| 9 Console | Delivered, 25 unit tests and browser checks green (`documentation/sdlc/phases/phase-09-console.md`) |
| 10 Common modules, integration and load tests | Delivered, 232 backend and 33 console tests green (`documentation/sdlc/phases/phase-10-common-modules-and-tests.md`) |
| 11 Containers, server installation, CI/CD | Delivered; installation on the target server open (`documentation/sdlc/phases/phase-11-deployment.md`) |
| 12 Documentation | Delivered |

Build: `dotnet build EdgeAI.slnx` (requires the .NET 10 SDK, see `documentation/deployment/environment-prerequisites.md`).
Install on a server: `documentation/deployment/deployment-guide.md`. All 34 modules: `documentation/modules/module-catalogue.md`.

## Branches

| Branch | Content |
|--------|---------|
| `main` | Integrated releases (pull requests only) |
| `developement-backend` | `src/` (.NET 10 API, workers, edge agent), `ai-services/`, `database/`, `infrastructure/`, `documentation/` |
| `devlopment-frontend` | `frontend/edge-ai-dashboard` (Angular 21) |

The architecture documents and the OpenAPI contract are kept identical on both development branches.

## Documentation index

| # | Document | Location | Status |
|---|----------|----------|--------|
| 1 | Project overview | this README, `documentation/architecture/01-problem-understanding.md` | Done |
| 2 | Problem statement | `documentation/architecture/01-problem-understanding.md` | Done |
| 3 | Functional requirements | `documentation/architecture/07-traceability-matrix.md` | Done |
| 4 | Non-functional requirements | `documentation/architecture/01-problem-understanding.md` section 4 | Done |
| 5 | Software architecture | `documentation/architecture/02-solution-architecture.md` | Done |
| 6 | Database ER diagram | `documentation/database/er-diagram.md`, column level: `documentation/database/schema.md` | Done (Phase 2) |
| 7 | API documentation | `documentation/api/api-catalog.md` | Done |
| 8 | Module-wise technical documentation | `documentation/modules/module-catalogue.md` | Done |
| 9 | Deployment guide | `documentation/deployment/deployment-guide.md` | Done |
| 10 | Environment setup guide | `documentation/deployment/environment-prerequisites.md` | Done |
| 11 | Security architecture | `documentation/security/security-architecture.md` | Done |
| 12 | Testing strategy | `documentation/testing/testing-strategy.md` | Done |
| 13 | Test execution report | `documentation/testing/test-execution-report.md` | Done |
| 14 | User manual | `documentation/user-manual/user-manual.md` | Done |
| 15 | Demo execution guide | `documentation/testing/demo-execution-guide.md` | Done |
| 16 | SDLC documentation | `documentation/architecture/05-timeline-and-phases.md`, phase reports in `documentation/sdlc/phases/` | Done |
| 17 | Known limitations and future enhancements | `documentation/limitations.md` | Done |

Also: decisions and assumptions (`00-decisions-and-assumptions.md`), project structure (`03-`),
technology justification (`04-`), risks (`06-`), traceability (`07-`).
