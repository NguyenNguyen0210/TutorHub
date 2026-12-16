# Git Workflow

[Docs Hub](../README.md) | [Contributing](../../CONTRIBUTING.md)

## Branching Model

TutorHub uses a lightweight **trunk-based / feature-branch** workflow targeting `main`:
* `main` is always kept buildable and passes [CI](../../.github/workflows/ci.yml).
* Create short-lived branches from `main`:
  * `feat/<short-description>` — new features
  * `fix/<short-description>` — bug fixes
  * `refactor/<short-description>` — structural/code cleanup without behavior changes
  * `docs/<short-description>` — documentation updates
  * `test/<short-description>` — test additions or fixes

## Commit Convention

Use **Conventional Commits** (`<type>(<scope>): <summary>`):
* `feat(bookings): add 15-minute holding timeout`
* `fix(payments): handle late VNPay IPN callback`
* `refactor(api): group logging and cors capabilities`
* `test(architecture): enforce Clean Architecture boundaries`
* `docs(adr): record structured logging decision`
* `build: enable Central Package Management`

Avoid mixing structural refactors, business logic changes, and dependency upgrades in the same commit.

## Pull Request & CI Gate

Every PR to `main` triggers `.github/workflows/ci.yml`:
1. **`backend-build-test`**: Spins up PostgreSQL 16 + Redis 7, restores `backend/TutorHub.sln`, builds in `Release` with `TreatWarningsAsErrors=true`, and runs all 5 backend test suites.
2. **`frontend-build-lint`**: Runs `npm ci`, `npm run lint`, `npm test`, and `npm run build` in `frontend/`.
