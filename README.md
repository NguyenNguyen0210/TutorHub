# TutorHub

**An online tutoring marketplace with session-based payments, scheduling, and dispute resolution.**

[![CI](https://github.com/NguyenNguyen0210/TutorHub/actions/workflows/ci.yml/badge.svg)](https://github.com/NguyenNguyen0210/TutorHub/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![React 18](https://img.shields.io/badge/React-18-149ECA)
![PostgreSQL 16](https://img.shields.io/badge/PostgreSQL-16-4169E1)

[Live demo](https://tutorhub.id.vn/) · [Engineering highlights](#engineering-highlights) · [Architecture](#architecture) · [Quick start](#quick-start) · [Documentation](docs/README.md)

TutorHub connects students with tutors through learning packages. Students purchase a package, tutors schedule lessons, and tuition is held through a post-lesson review window before settlement. This personal full-stack project focuses on financial consistency, concurrent workflows, and asynchronous delivery.

## Try it now

Explore **[tutorhub.id.vn](https://tutorhub.id.vn/)** with these shared demo accounts. The password for all three is `Test@123`.

| Workspace | Email | What to explore |
| --- | --- | --- |
| Student | `hocvien.baokhanh@tutorhub.vn` | Package checkout, lesson schedules, chat, reviews, and disputes. |
| Tutor | `tutor.bao@tutorhub.vn` | Package management, scheduling, lesson records, and earnings. |
| Administrator | `admin@tutorhub.vn` | Tutor approval, dispute resolution, withdrawal review, and audit logs. |


## Engineering highlights

| Problem | Solution |
| --- | --- |
| Concurrent financial requests must not settle the same funds twice | PostgreSQL transactions, row locks, and advisory locks (`ITransactionLock`) serialize wallet and settlement updates; integration tests exercise financial concurrency. |
| Client retries can repeat a completed operation | `[Idempotent]` filter with SHA-256 request fingerprinting prevents duplicate processing. |
| Notifications must follow committed business changes | In-app notifications commit with the change. Handlers await email and SignalR after commit. [Delivery and reminders](docs/adr/0008-direct-notifications.md) |
| Chat and notifications need live connections | Run one API instance. Both SignalR hubs deliver to connections on that instance. Redis stores password reset codes, tokens and request limits. |
| Tuition needs a review period before release | Booking reservation -> payment activation -> scheduled lesson -> 12-hour post-lesson review window -> settlement or dispute handling. |
| Financial and administrative history must remain auditable | Append-only database triggers protect transaction and audit records; wallet movements have a separate ledger. |

Authentication uses JWT access tokens, rotating refresh tokens, and role-based authorization. SignalR connections revalidate account status and `TokenVersion`.

## Architecture

The backend follows **Clean Architecture** with **Vertical Slice Architecture (VSA)** and **CQRS through MediatR**, organized around business capabilities. See [Architecture Overview](docs/design/architecture.md) and [ADRs](docs/adr/0001-clean-architecture.md).

```mermaid
flowchart LR
    Browser[React client] -->|REST and SignalR| API[ASP.NET Core API]
    API --> Application[Application: MediatR commands and queries]
    Application --> Domain[Domain: entities and business rules]
    API -->|Dependency composition| Infrastructure[Infrastructure: adapters and workers]
    Infrastructure -->|Implements application interfaces| Application
    Infrastructure --> PostgreSQL[(PostgreSQL)]
    Infrastructure --> Redis[(Redis)]
    Infrastructure --> VNPay[VNPay]
    Infrastructure --> R2[Cloudflare R2]
    Infrastructure --> SMTP[SMTP]
```

| Project | Responsibility |
| --- | --- |
| `backend/src/TutorHub.Domain` | Entities, lifecycle transitions, and domain services (zero external dependencies). |
| `backend/src/TutorHub.Application` | Vertical-slice commands, queries, validation, policies, and abstractions. |
| `backend/src/TutorHub.Infrastructure` | EF Core persistence, Redis, background workers, and external integrations. |
| `backend/src/TutorHub.Api` | REST controllers, SignalR hubs, authentication, logging, idempotency, and DI composition. |
| `frontend/` | Feature-based React client (`app/`, `features/`, `shared/`). |

## Tech stack

| Area | Technologies |
| --- | --- |
| API | C#, .NET 10, ASP.NET Core, MediatR, FluentValidation |
| Data | PostgreSQL 16, EF Core 10, Redis 7 |
| Web | React 18, Vite 7, Tailwind CSS, TanStack Query, Zustand |
| Integrations | VNPay, SignalR, Cloudflare R2, MailKit SMTP |
| Quality | xUnit, FluentAssertions, Moq, ArchitectureTests, Node.js test runner |
| Operations | Docker Compose, GitHub Actions, Serilog, health checks |

## Quick start

**Requires VNPay sandbox and Cloudflare R2 configuration**, plus the [.NET 10 SDK specified in global.json](global.json), Node.js 24 LTS, and Docker Compose. Follow the [setup and environment guide](docs/development/setup.md) to fill in `.env` before starting the API.

```powershell
git clone https://github.com/NguyenNguyen0210/TutorHub.git
cd TutorHub
Copy-Item .env.example .env
# Fill in .env using docs/development/setup.md, then:
docker compose up -d postgres redis
```

After installing the EF Core 10 CLI as described in [setup](docs/development/setup.md), apply migrations and start the API:

```powershell
dotnet restore backend/TutorHub.sln
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet ef database update --project backend/src/TutorHub.Infrastructure --startup-project backend/src/TutorHub.Api
dotnet run --project backend/src/TutorHub.Api --launch-profile http
```

In a separate terminal:

```powershell
cd frontend
npm ci
npm run dev
```

Web: <http://localhost:5173> · API: <http://localhost:5129> · Swagger (Development): <http://localhost:5129/swagger>

The frontend runs separately from Compose. The Development-only payment simulator can exercise the VNPay callback flow, but does not remove startup configuration requirements. See [API documentation](docs/design/api-spec.md) and [production deployment](docs/operations/deployment.md).

## Testing & CI

Backend tests cover domain rules, application handlers, infrastructure behavior, architecture dependency rules, and API/database integration, including payment concurrency and authentication. API integration tests use PostgreSQL and Redis.

[GitHub Actions](.github/workflows/ci.yml) builds the backend with `TreatWarningsAsErrors=true`, runs backend tests, and runs frontend lint, Node and Chrome regression tests, and the production build on pushes and pull requests to `main`.

See [test commands and database setup](docs/development/testing.md).

## Known limitations & roadmap

- **Local onboarding:** add a self-contained demo mode with repeatable sample data and local storage/payment adapters.
- **Journey verification:** bring shared browser E2E tests into CI for student checkout and tutor scheduling.
- **Financial safeguards:** extend database-level protections beyond transaction and audit records; wallet, ledger, withdrawal, and top-up guards currently rely on EF Core and can be bypassed by raw SQL.

## Documentation

Browse the full [Documentation Hub](docs/README.md):
- **Requirements**: [PRD](docs/requirements/prd.md) · [Functional Requirements](docs/requirements/functional-requirements.md) · [User Stories](docs/requirements/user-stories.md) · [Glossary](docs/requirements/glossary.md)
- **Design & ADRs**: [Architecture](docs/design/architecture.md) · [Database Design](docs/design/database-design.md) · [API Spec](docs/design/api-spec.md) · [UI/UX](docs/design/ui-ux.md) · [Threat Model](docs/design/threat-model.md) · [ADRs](docs/adr/0001-clean-architecture.md)
- **Development**: [Setup](docs/development/setup.md) · [Coding Standards](docs/development/coding-standards.md) · [Testing](docs/development/testing.md) · [Git Workflow](docs/development/git-workflow.md)
- **Operations**: [Deployment](docs/operations/deployment.md) · [Monitoring](docs/operations/monitoring.md) · [Runbook](docs/operations/runbook.md) · [Backup & Restore](docs/operations/backup-restore.md)
- **End Users**: [User Guide](docs/user/user-guide.md) · [FAQ](docs/user/faq.md)

## License & author

Developed by [Nguyen Nguyen](https://github.com/NguyenNguyen0210).

Licensed under the [MIT License](LICENSE).
