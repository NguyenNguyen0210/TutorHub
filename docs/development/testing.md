# Testing

[Back to TutorHub](../../README.md) | [Docs Hub](../README.md) | [Local setup](setup.md)

Run commands from the repository root unless noted otherwise.

## Backend

Use the SDK selected by [global.json](../../global.json). Before integration tests, check that `ConnectionStrings__DefaultConnection` and `ConnectionStrings__Redis` point to disposable local services. The fixture drops and recreates `POSTGRES_TEST_DATABASE` and applies migrations.

```powershell
dotnet build backend/TutorHub.sln --configuration Release
dotnet test backend/TutorHub.sln --configuration Release --no-build
```

Integration tests use local PostgreSQL and Redis. The database connection is read from the environment or `.env`; the PostgreSQL user needs permission to create and drop the dedicated test database. The harness refuses remote hosts and restricts database names to `tutorhub_integration` or an allowed underscore suffix.

To use a separate test database name:

```powershell
$env:POSTGRES_TEST_DATABASE='tutorhub_integration_local'
dotnet test backend/tests/TutorHub.Api.IntegrationTests --configuration Release
```

## Frontend

From `frontend`:

```powershell
npm run lint
npm test
npm run build
```

Versioned regression tests are in `backend/tests/` (including `TutorHub.ArchitectureTests`) and `frontend/test/`. They cover domain rules, application handlers, infrastructure behavior, architectural dependency rules, and API/database integration, including financial concurrency and authentication scenarios. The shared UI, dispute decision and enrollment/session cancellation tests run in Chrome against an in-memory Vite bundle. They intercept browser requests locally. With Chrome installed, run the following from `frontend` in a Python 3.12 virtual environment.

```powershell
python -m pip install playwright==1.64.1
python -B test/shared_ui_browser.py
```

The [CI workflow](../../.github/workflows/ci.yml) defines backend build/tests and frontend lint, Node tests, Chrome tests and production build for pushes and pull requests targeting `main`. Integration tests run against PostgreSQL 16 and Redis 7 services in CI.
