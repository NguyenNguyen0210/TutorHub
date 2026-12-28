# Coding Standards

[Docs Hub](../README.md) | [Architecture](../design/architecture.md)

## Backend (.NET 10)

### Project & Compiler Rules
* **Central settings** ([Directory.Build.props](../../backend/Directory.Build.props)): `net10.0`, `LangVersion 12.0`, `ImplicitUsings=enable`, `Nullable=enable`, **`TreatWarningsAsErrors=true`** across all `src/` and `tests/` projects.
* Application shares imports for authentication, persistence, time and common exceptions. Import other namespaces locally. Use `Wallet`, `Withdrawal` and `WalletTransaction` as the entity types for both roles.
* **NuGet versions**: Managed centrally in [Directory.Packages.props](../../backend/Directory.Packages.props). Never add `Version="..."` to `<PackageReference>` in `.csproj` files.

### Vertical Slice & CQRS Conventions (`TutorHub.Application`)
* Group slices by **business capability** under `Features/<Capability>/` (never create top-level role folders like `Features/Admin/`).
* Place each use case in its own folder without intermediate `Commands/` or `Queries/` folders:
  * `<UseCase>Command.cs` / `<UseCase>Query.cs`
  * `<UseCase>CommandHandler.cs` / `<UseCase>QueryHandler.cs`
  * `<UseCase>CommandValidator.cs` / `<UseCase>QueryValidator.cs` (when validation is needed)
* Place every HTTP JSON request body model in `TutorHub.Api/Contracts/<Feature>/` (namespace `TutorHub.Api.Contracts.<Feature>`, one `record` per file, standard `*Request` suffix). Never declare request/DTO types inside `Controllers/` and never bind Application `Command`/`Query`/`Input` types directly from `[FromBody]` — enforced by `TutorHub.ArchitectureTests`.
* Keep one public type per file in `TutorHub.Application/Features/` (DTOs in `Features/<Capability>/DTOs/` or slice folders, commands/queries/validators/handlers in separate files).
* Register straightforward options and application services directly in `ApplicationServiceCollectionExtensions.cs`; keep separate feature DI extension files only when options require custom binding or legacy compatibility (`AuthExtensions.cs`, `ReviewExtensions.cs`, `StudentWalletExtensions.cs`).

### Concurrency & Logging Rules
* Inject `ITransactionLock` (`Abstractions/Concurrency/ITransactionLock.cs`) in Application handlers; never reference `PostgresTransactionLock` directly from `Application`.
* Always inject `Microsoft.Extensions.Logging.ILogger<T>` in `Application` and `Infrastructure`; never reference `Serilog` outside `TutorHub.Api`.
* Use structured message templates (`"Order {OrderId} created"`), **never** string interpolation (`$"..."`).
* Never log `{@Request}`, `{@Response}`, passwords, OTPs, tokens, or connection strings.
* Let unexpected exceptions propagate to `GlobalExceptionHandler` instead of `catch { LogError; throw; }`. Log failures at an infrastructure boundary when it handles the exception locally.

### Notifications

* Use `NotificationService.CreateAsync` to prepare in-app notifications with the business change. Pass the returned messages to `SendAsync` after the final commit.
* Keep email templates and channel policy shared. See [ADR-0008](../adr/0008-direct-notifications.md).

## Frontend (React 18 + Vite)

* Organize `frontend/src/` into:
  * `app/` — `App.jsx`, router/guards (`routes/`), layouts (`layouts/`), static pages.
  * `features/<capability>/` — `api/` (`*.service.js`), `components/`, `hooks/`, `pages/`, `store/`, `utils/`.
  * `shared/` — `api/` (`api.js`, `idempotency.js`, `signalrConnection.js`), `components/` (`ui/`, `common/`, `layout/`, `feedback/`), `hooks/`, `config/`, `lib/`, `utils/`, `styles/`.
* Service filenames use `<name>.service.js` (e.g., `wishlist.service.js`).
* Keep `npm run lint` and `npm test` (`node --test test/*.test.mjs`) passing with zero errors.
