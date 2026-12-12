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
