# ADR-0007: Structured Logging & Correlation

- **Status:** Accepted
- **Context:** TutorHub runs ASP.NET Core 8 with MediatR CQRS, background jobs, and a React frontend. Previously, `UseExceptionHandler()` ran before `CorrelationIdMiddleware` (dropping `CorrelationId` from `LogContext` on errors), 4xx business errors logged as `Error`, and handlers had no unified use-case timing/scope.
- **Decision:**
  1. Keep `ILogger<T>` as the abstraction in `Application` and `Infrastructure`, with Serilog configured exclusively in `TutorHub.Api/Logging/`.
  2. Use a Console-only sink (`AnsiConsoleTheme.Code` in Development, `RenderedCompactJsonFormatter` CLEF JSON in Production).
  3. Initialize a two-stage bootstrap logger in `Program.cs` (`CreateBootstrapLogger()` + `try/catch/finally Log.CloseAndFlush()`, ignoring `HostAbortedException` for EF tooling).
  4. Place `CorrelationIdMiddleware` first in the pipeline, followed by `RequestLoggingExtensions` (dynamic `GetLevel`: 5xx -> `Error`, `/health` <400 -> `Debug`, `>1000 ms` -> `Warning`, others -> `Information`) and `UseExceptionHandler()`.
  5. Add MediatR `LoggingBehavior<,>` (`UseCase` scope, `Debug` start/end, `Warning` if `>1000 ms`, never destructuring `{@Request}`/`{@Response}`).
  6. Classify `GlobalExceptionHandler` logs: `5xx` -> `LogError(ex, ...)`, `4xx` -> `LogWarning(...)` without stack trace.
- **Consequences:**
  - Every HTTP request, use case, exception, audit log, and outbound email shares a traceable `CorrelationId` without leaking PII/secrets or flooding Production logs with 4xx/health-check noise.
