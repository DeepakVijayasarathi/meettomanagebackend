# Test Strategy & Environments (Sprint 0)

## Test pyramid
| Layer | Tooling | Scope | Owner |
|---|---|---|---|
| Unit/service smoke | xUnit + SQLite in-memory (`iucs.meettomanage.tests`) | Services against the real DbContext + audit interceptor | Devs, per PR (runs in CI) |
| API integration | PowerShell/REST scripts now → WebApplicationFactory later | Auth, RBAC gates, CRUD contracts, ProblemDetails | Squad F, per sprint |
| E2E UI | Playwright (already a frontend devDependency) | Login → portal flows per role | Squad F, Sprint 2+ |
| Load | k6 against self-hosted Jitsi + API | Live-classroom concurrency | Sprint 3 scripting, Sprint 5 execution |
| Security | See SECURITY_TEST_PLAN.md | RBAC, payment data, session access | Sprint 2 kick-off |

## Environments
| Env | Purpose | Data |
|---|---|---|
| Local | Dev; docker-compose Postgres (host port 5433), seeded admin | Synthetic |
| Staging (client cloud, Sprint 2) | Regression + UAT; migrations applied by CI | Anonymised synthetic |
| Production | Go-live | Real; migrations gated by manual approval |

## Conventions
- Every regression wave (Sprints 2–4) adds tests to `iucs.meettomanage.tests`
  instead of one-off scripts; the CI test step is a required check.
- Bug fixes land with a reproducing test.

## Test runs in the Platform console

Every automated suite can be recorded in **Platform console → Test runs** (`/platform/test-runs`), broken down per module
(backend by test class or area, web by feature folder, mobile by file, optionally Playwright e2e).

- Run and record: from `meettomanage/`, `node scripts/qa-run.mjs --submit` (add `--only web,mobile` or `--only backend,e2e` to pick areas).
  Without `--submit` it only writes `qa-report/latest.json`; `--from qa-report/latest.json --submit` submits an existing report.
- Submitting needs `QA_API_URL`, `QA_PLATFORM_EMAIL` and `QA_PLATFORM_PASSWORD` in the environment (a platform admin login). Use a
  test/UAT API; the credentials are never written to the report.
- API: `GET/POST /api/platform/test-runs`, `GET /api/platform/test-runs/{id}` (PlatformAdmin only). Runs are stored as JSON files, not
  in a database: `TestRuns__Directory` if set, else `<Storage__LocalPath>/_qa/test-runs` (the persistent uploads volume), else
  `data/test-runs` under the content root. The 200 newest runs are kept.

## QA Monitor: smoke, regression and UAT (Platform console)
The live Playwright suite (`meettomanage/e2e-live`) is tagged by QA level, and the **Platform → QA Monitor** page shows each level with its latest result, a pass-rate trend and every test case.

| Level | Question | Tag | Contents |
|---|---|---|---|
| Smoke | Is it alive? | `@smoke` | API health and anonymous access refused, sign-in page, wrong-PIN message, admin dashboard and core lists, 19 public pages. Read-only, about a minute. |
| Regression | Did anything break? | `@regression` | Every portal's menus and role isolation, admin set-up journeys and form validation, plus the backend, web and mobile unit suites. |
| UAT | Does it work for the user? | `@uat` | Cross-role business scenarios: parent adds a child, admin approves, child appears in the student portal; admin schedules a class, teacher sees it. |

Run and record a level (test tenant only; the suite creates `QA-TEST` data and removes it):
`node scripts/qa-run.mjs --only live --level smoke --submit` (needs `QA_ADMIN_EMAIL`, `QA_ADMIN_PIN`, and for `--submit` `QA_API_URL`, `QA_PLATFORM_EMAIL`, `QA_PLATFORM_PASSWORD`). Omit `--level` to run all three. `@maintenance` tests (data cleanup) are never counted as cases.

### Buttons on the QA Monitor
- **Run smoke now** runs in the API (`POST /api/platform/test-runs/smoke`): anonymous, read-only GET checks of the API, access protection and public pages. One run at a time, 10-second cooldown.
- **Run <level> in browser** starts the Jenkins job `meettomanageQA` (`Jenkinsfile.qa`, web repo) through `POST /api/platform/test-runs/browser/{smoke|regression|uat}`; `GET .../browser/status` reports queued / running / last result. The job submits its own results. Configure with `QaRunner__JenkinsUrl`, `QaRunner__User`, `QaRunner__ApiToken` (and optionally `QaRunner__Job`) as environment variables; setup steps are in the web repo's `Docs/QA_MONITOR_SETUP.md`. Without them the browser buttons are disabled with an explanation.
