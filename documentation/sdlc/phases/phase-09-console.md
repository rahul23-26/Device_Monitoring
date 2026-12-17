# Phase 9 - Angular Console

## Objective

Deliver the central console: 17 screens, live figures, and every action of the jury demo without a command line.

## Files created / changed

| Path (branch `devlopment-frontend`: `frontend/edge-ai-dashboard/`) | Purpose |
|------|---------|
| `src/app/core/*` | API client, generated contract types, session with token renewal, live updates, formats, Hindi texts |
| `src/app/shared/*` | Badges, tables with search, filters, sorting and paging, dialogs, SVG charts with a table view |
| `src/app/layout/*` | Responsive sidebar and header |
| `src/app/features/*` | The screens |
| `src/app/**/*.spec.ts` | 25 unit tests |
| `e2e/screens.mjs`, `e2e/flows.mjs` | Checks in Chrome against the running platform |
| **Branch `developement-backend`** | |
| `src/EdgeAI.API/ConsoleHosting.cs` | The API can serve the built console itself (`Console:Root`) |
| `src/EdgeAI.API/Program.cs`, `Controllers/AuthController.cs` | Separate limit for session renewal; enums described by name in the contract |

## Screens

| # | Screen | Address | Component |
|---|--------|---------|-----------|
| 1 | Sign-in | `/login` | `account/login.ts` |
| 2 | Dashboard, 12 figures | `/` | `dashboard/dashboard.ts` |
| 3 | Model registry | `/models` | `models/model-list.ts` |
| 4 | Upload and package | `/models/upload` | `models/model-upload.ts` |
| 5 | Version management | `/models/:id` | `models/model-detail.ts` |
| 6 | Device inventory | `/devices` | `devices/device-list.ts` |
| 7 | Device groups | `/devices/groups` | `devices/device-groups.ts` |
| 8 | Device details | `/devices/:id` | `devices/device-detail.ts` |
| 9 | Campaign management | `/deployments`, `/deployments/new` | `deployments/campaign-list.ts`, `campaign-form.ts` |
| 10 | Rollout monitoring, live | `/deployments/:id` | `deployments/rollout.ts` |
| 11 | Rollback history | `/deployments/rollbacks` | `deployments/rollback-list.ts` |
| 12 | Edge telemetry | `/telemetry` | `monitoring/telemetry.ts` |
| 13 | Model performance | `/performance` | `monitoring/performance.ts` |
| 14 | Drift monitoring | `/drift` | `monitoring/drift.ts` |
| 15 | Users and roles | `/users` | `admin/users.ts` |
| 16 | Audit log | `/audit` | `admin/audit-log.ts` |
| 17 | System configuration, keys | `/settings` | `admin/settings.ts` |
| + | Enrolment, notifications, account | `/devices/enrolment`, `/notifications`, `/account` | |

## Implementation summary

- **Contract first.** The 145 data types are generated from the OpenAPI contract, so a changed field breaks the build.
- **Session.** Access token in memory only, refresh token in the tab's session storage and replaced on every use.
  Parallel calls share one renewal. A busy or unreachable platform does not sign the user out.
- **Live updates** over server-sent events on the dashboard and the rollout; other screens repeat their request.
- **Sensitive actions** ask for confirmation; a rollback or revocation needs a reason, removing a device needs its code.
- **Charts** show a gap where nothing was measured and leave out the interval that is still being filled.
- **Languages.** Menus, titles, figures and states are available in Hindi; longer explanations are still English.
- **Security headers** when the API serves the console: scripts only from the same origin, no framing.

## Tests

| Check | Result (2026-12-17) |
|-------|--------|
| Unit tests (Vitest) | 25 of 25 passed |
| All screens, 1440 px, light and dark; 390 px in Hindi | No page error, no failed call, no horizontal overflow |
| `flows.mjs` against 10 running agents | Upload to release 1 to 2 s; good version on 10 devices after 29 to 34 s; faulty version rolled back, campaign ended after 28 to 29 s (canary watched for 20 s) |
| Same two checks with the console served by the API, Production mode | Passed |
| Production build | 289 kB initial (81 kB transferred), screens loaded on demand |
| `npm audit --omit=dev` | 0 vulnerabilities in what is delivered. Moderate findings remain in build tools; their fixes need a breaking upgrade |

The devices were agent processes on one Windows PC with simulated sensors; devices of class `GATEWAY_ARM64` also ran on
x64 hardware.

## Completed and pending

Completed: 17 screens with real data and real actions. Pending: Firefox and Safari, a screen-reader check, remaining
Hindi texts.
