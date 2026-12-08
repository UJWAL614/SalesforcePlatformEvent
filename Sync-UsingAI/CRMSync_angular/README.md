# CRM Sync UI

Angular 22 front end for the AI-Assisted CRM Sync Engine (Solution Design v2, section 4). It talks only to the CrmSync API.

## Run

```bash
npm install
# start the API first (CRMSync/src/CrmSync.Api, http://localhost:5190)
npm start          # http://localhost:4200
npm test           # unit tests
npm run build
```

`proxy.conf.json` forwards `/api/*` to `http://localhost:5190` (stripping `/api`), so the backend needs no CORS setup in development. Change the target there if the API runs elsewhere.

## Screens

| Route | Screen | Backend |
|---|---|---|
| `/dashboard` | Approved mappings, last 10 runs, failed rows, API usage | built |
| `/schema` | Source table and Salesforce object side by side | built |
| `/mapping`, `/mapping/:id` | Mapping studio: generate, refine, rule grid, validate, approve, prompt history | built |
| `/push` | Choose, preview 10, dry run, run, live progress | built |
| `/pull` | Choose, preview, pull to staging, review, apply | **not built yet** (banner shown) |
| `/runs`, `/runs/:id` | Run history, counters, failed records, retry | list/detail built, **retry endpoint not built** |

## Structure

`core/` typed `ApiService`, error interceptor (problem details + correlation ID toasts), toasts ·
`features/` one lazy standalone component per screen · `shared/` badges, run progress, record table, run poller ·
`models/` TypeScript mirror of the API DTOs.

State is plain signals per component; no state library.

## Differences from the design document

- The API currently has no `/api/v1` prefix, no auth and uses `PATCH` for rule edits; the UI follows the API as built.
- No login or role-based UI yet (the API has no `/auth/token`). Add a bearer interceptor in `core/` when it exists.
- Plain CSS instead of Angular Material or PrimeNG (the doc says "or").
- Pull and retry call the endpoints from the design document; their response shapes (notably staging rows) are assumptions to confirm when the backend adds them.
