# Edge AI Console

The Angular 21 admin console of the Universal Edge AI Deployment Framework: 27 screens for models, devices, rollouts, approvals, reports,
monitoring and administration. No UI library; components, charts and styles are in `src/app/shared` and `src/styles.scss`.

## Run

```bash
npm ci
npm start          # http://localhost:4200, calls to /api go to https://localhost:7443 (proxy.conf.json)
npm run build      # dist/edge-ai-dashboard/browser: static files for nginx, or for the API itself (Console:Root)
npm test -- --watch=false
```

On Windows start the tests from a path with an upper-case drive letter (`D:\\...`, not `d:\\...`); Vitest otherwise stops with
"failed to find the runner".

## Checks in a real browser

They use the installed Chrome and a running platform. The password of the test administrator is passed in the environment.

```bash
# Opens every screen, reports page errors, failed calls and horizontal overflow, saves screenshots
EDGEAI_DEMO_PASSWORD=... node e2e/screens.mjs <folder> [base url] [light|dark] [width] [en|hi]

# Upload, sign, release, successful rollout, faulty version with rollback, user and setting changes
EDGEAI_DEMO_PASSWORD=... node e2e/flows.mjs <good.onnx> <faulty.onnx> <baseline.json> <folder> [base url]
```

## Structure

| Folder | Content |
|--------|---------|
| `src/app/core` | API client, sign-in session, live updates, loading state, formats, language and theme |
| `src/app/shared` | Tables, filters, badges, dialogs, charts, icons, donut and stepper widgets |
| `src/app/layout` | Collapsible icon sidebar, header with global search (Ctrl+K), Create and alerts menus, breadcrumbs, user menu |
| `src/app/features` | One folder per area; every screen is loaded when it is opened |

`src/app/core/api.models.ts` is generated from the API contract: `npm run api:pull` (API must run), then `npm run api:types`.

## Access

The access token is kept in memory and the refresh token in the session storage of the tab. Menu entries and buttons
follow the permissions of the user; the API checks every call again.
