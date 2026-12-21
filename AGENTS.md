# TutorHub contributor notes

TutorHub is a tutoring marketplace with prepaid enrollment, session-based settlement and disputes. Read [architecture](docs/design/architecture.md), [coding standards](docs/development/coding-standards.md) and the relevant [requirements](docs/requirements/functional-requirements.md) before changing behavior.

## Boundaries

- Keep domain rules independent of HTTP and persistence. Group MediatR handlers, validators and DTOs by capability in `backend/src/TutorHub.Application/Features`. Keep controllers thin and PostgreSQL implementations in Infrastructure.
- Use the SDK in `global.json` and central versions in `backend/Directory.Packages.props`. Keep React features in `frontend/src/features` and reusable code in `frontend/src/shared`.
- Check participant ownership and admin policy in addition to authentication. Preserve response contracts and update the OpenAPI snapshot for contract changes.

## Financial changes

- Use decimal amounts. Gross released tuition includes platform fees. Separate refunds of excess captures from refunds of tuition.
- Require transaction locks on production write paths. Preserve lock ordering, recheck state after acquiring locks and persist ledger entries and in-app notifications with the business change. Await email and SignalR delivery after commit. Keep test doubles in test projects.
- A timeout cannot establish payment failure. Preserve ownership, idempotency keys, replay windows and manual recovery. Review [concurrency](docs/adr/0004-postgresql-concurrency.md), [notifications](docs/adr/0008-direct-notifications.md) and [idempotency](docs/adr/0006-payment-idempotency.md).
- Preserve applied migrations and custom SQL. Never use production credentials, real payments or live email for tests. Do not commit local configuration, credentials or personal data.

## Verification

Follow [setup](docs/development/setup.md) and [testing](docs/development/testing.md). Integration tests **drop and recreate the test database**. Verify a disposable loopback PostgreSQL instance, test database name and isolated Redis before running them.

```powershell
dotnet restore backend/TutorHub.sln
dotnet build backend/TutorHub.sln -c Release --no-restore
dotnet test backend/TutorHub.sln -c Release --no-build
cd frontend
npm ci
npm run lint
npm test
python -B test/shared_ui_browser.py
npm run build
```

Keep changes focused, include regression tests with fixes and use [Conventional Commits](docs/development/git-workflow.md). Report any checks that could not run. Obtain explicit approval before destructive database operations, changing published history or deploying.
