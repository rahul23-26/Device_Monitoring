# Edge AI Console

The Angular 21 admin console of the Universal Edge AI Deployment Framework: 34 screens for models, devices, deployments, approvals,
monitoring, reports and administration, in English and Hindi, with a light and a dark theme. No UI library; components, charts and
styles are in `src/app/shared` and `src/styles.scss`.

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
# Opens every screen, reports page errors, failed calls, horizontal overflow and cut-off text, saves screenshots
EDGEAI_DEMO_PASSWORD=... node e2e/screens.mjs <folder> [base url] [light|dark] [width] [en|hi]

# Upload, sign, release, successful deployment, faulty version with rollback, new device, user and setting changes, demo situations
EDGEAI_DEMO_PASSWORD=... node e2e/flows.mjs <good.onnx> <faulty.onnx> <baseline.json> <folder> [base url]
```

## Structure

| Folder | Content |
|--------|---------|
| `src/app/core` | API client, sign-in session, live updates, loading state, system health, formats, language and theme |
| `src/app/shared` | Tables, filters, badges, dialogs, tooltips, charts, icons, stage tracker, donut and stepper widgets |
| `src/app/layout` | Collapsible sidebar, top bar with breadcrumbs, global search (Ctrl+K), system health, Create, notifications and profile |
| `src/app/features` | One folder per area; every screen is loaded when it is opened |

### Design

- Colours, spacing and type sizes are CSS variables at the top of `src/styles.scss`, with one set for each theme. Green, amber and red
  are used only for a state, never for a data series.
- Inter is the font of the interface, JetBrains Mono only of identifiers, versions and checksums. Both are served from `src/fonts`
  (SIL Open Font License, see `LICENSE.txt` there). The icons are from Lucide (ISC License).
- Codes and messages of the platform reach the reader through `core/format.ts` (`label`, `plain`), settings through
  `features/admin/setting-texts.ts`, audit entries through `features/admin/audit-texts.ts`.

### Languages

The English text is the key: `{{ 'Device Fleet' | tr }}`. `core/texts.hi.ts` holds the Hindi texts and is loaded only when Hindi is
chosen. Texts with numbers or names are patterns at its end: `# of # devices`, `Delete *`. A text without a translation stays English.

`src/app/core/api.models.ts` is generated from the API contract: `npm run api:pull` (API must run), then `npm run api:types`.

## Access

The access token is kept in memory and the refresh token in the session storage of the tab. Menu entries and buttons
follow the permissions of the user; the API checks every call again.
