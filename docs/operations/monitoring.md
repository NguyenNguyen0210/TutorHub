# Monitoring & Logging

[Docs Hub](../README.md) | [Deployment Guide](deployment.md) | [ADR-0007](../adr/0007-structured-logging.md)

## Structured Logging (Serilog)

TutorHub writes all logs to **stdout (Console)** following the 12-factor container model:
* **Development**: Human-readable ANSI colored output (`[{Timestamp:HH:mm:ss} {Level:u3}] [{CorrelationId}] {Message:lj}`). `TutorHub.*` logs at `Debug`; framework namespaces (`Microsoft`, `Microsoft.EntityFrameworkCore`, `System`) are capped at `Warning` (with `Microsoft.Hosting.Lifetime` at `Information`).
* **Production / Staging**: Compact JSON (**CLEF** via `RenderedCompactJsonFormatter`) enriched with `Application`, `EnvironmentName`, `MachineName`, `CorrelationId`, and `Activity.Current` `@tr`/`@sp` trace IDs.

### End-to-End Correlation
1. Frontend `frontend/src/shared/api/api.js` attaches `X-Correlation-ID: corr-<uuid>` on every Axios request.
2. `CorrelationIdMiddleware` reads or generates `X-Correlation-ID`, sets `HttpContext.TraceIdentifier`, echoes the header in CORS-exposed responses, and pushes `CorrelationId` into Serilog `LogContext` **before** request logging and `GlobalExceptionHandler`.
3. `AuditLogService` and `MailKitEmailSender` propagate the same `CorrelationId` to `AuditLogs` and outbound email headers.

### Request & Use-Case Log Levels
* **HTTP Request Logging** (`RequestLoggingExtensions.cs`):
  * `5xx` or unhandled exception -> `Error`
  * `/health*` with `< 400` -> `Debug`
  * Elapsed `> 1000 ms` -> `Warning`
  * Normal requests -> `Information` (enriched with `CorrelationId`, `Endpoint`, `UserId`, `UserRole`)
* **MediatR `LoggingBehavior<,>`**:
  * Adds `UseCase` scope, logs `Debug` on start/completion, and logs `Warning` if execution exceeds `1000 ms`.
* **Exception Classification** (`GlobalExceptionHandler.cs`):
  * `5xx` -> `LogError` with exception stack trace.
  * `4xx` (`AppException`, `Domain` `InvalidOperationException`, `ArgumentException`) -> `LogWarning` without stack trace.

## Health Probes

| Endpoint | Purpose | Checks |
| --- | --- | --- |
| `GET /health/live` | Process liveness | None (fast 200 OK) |
| `GET /health/ready` | Readiness for traffic | `database` (`CanConnectAsync`) + `redis` (`PingAsync`, 2s timeout) |
| `GET /health` | Alias for readiness | Same as `/health/ready` |
