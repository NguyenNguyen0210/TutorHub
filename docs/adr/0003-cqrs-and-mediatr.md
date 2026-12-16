# ADR-0003: CQRS and MediatR Pipeline

- **Status:** Accepted
- **Context:** Use cases require consistent validation, structured use-case logging, and thin HTTP controllers.
- **Decision:** Model each use case as a MediatR `IRequest<TResponse>` (Command or Query) dispatched from thin controllers via `ISender`. Cross-cutting pipeline behaviors run in order: `LoggingBehavior<,>` (adds `UseCase` log scope and slow-execution warning without destructuring sensitive payloads) followed by `ValidationBehavior<,>` (runs FluentValidation validators in parallel).
- **Consequences:**
  - Eliminates repetitive validation/logging boilerplate in handlers and controllers.
  - Avoids intermediate `Commands/` and `Queries/` subfolders where slices already express read/write intent.
