# Contributing to TutorHub

Thank you for your interest in contributing to **TutorHub**! Please follow the conventions below so changes stay consistent and easy to review.

## Getting Started

1. Set up your local environment using the [Setup Guide](docs/development/setup.md).
2. Read the [Architecture Overview](docs/design/architecture.md) and [Coding Standards](docs/development/coding-standards.md).
3. Review our [Git Workflow](docs/development/git-workflow.md) before creating branches or commits.

## Verification Before Opening a PR

All pull requests targeting `main` must pass the [CI Pipeline](.github/workflows/ci.yml):

### Backend (.NET 10)

Use [global.json](global.json) for SDK selection. Configure a disposable PostgreSQL and Redis environment following the [testing guide](docs/development/testing.md) before running the suite.

```powershell
dotnet restore backend/TutorHub.sln
dotnet build backend/TutorHub.sln --configuration Release --no-restore
dotnet test backend/TutorHub.sln --configuration Release --no-build
```

Note: `backend/Directory.Build.props` sets `TreatWarningsAsErrors=true` for all source and test projects.

### Frontend (Node.js 24, React 18 and Vite 7)

Install Chrome and the Python test dependencies in the [testing guide](docs/development/testing.md#frontend).

```powershell
cd frontend
npm ci
npm run lint
npm test
python -B test/shared_ui_browser.py
npm run build
```

## Pull Request Checklist

- [ ] Code follows [Coding Standards](docs/development/coding-standards.md) and passes `TutorHub.ArchitectureTests`.
- [ ] New or changed behavior is covered by unit/integration tests (see [Testing Guide](docs/development/testing.md)).
- [ ] API route/contract changes are reflected in `docs/design/api-spec.md` and the generated `docs/design/openapi.json` when applicable.
- [ ] Commit messages follow Conventional Commits (`feat:`, `fix:`, `refactor:`, `test:`, `docs:`, `build:`).
- [ ] No secrets, `.env` files, or credentials are committed.
