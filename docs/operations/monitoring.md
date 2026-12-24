# Monitoring & Logging

[Docs Hub](../README.md) | [Deployment Guide](deployment.md) | [ADR-0007](../adr/0007-structured-logging.md)

## Structured Logging (Serilog)

The API writes one event per line to stdout. Text is the default on Render and locally. Timestamps use UTC. Both text and JSON use plain output without ANSI colors. Set environment variables on the API process and restart it to change the output.

| Variable | Default | Purpose |
| --- | --- | --- |
| `Logging__ConsoleFormat` | `Text` | Choose `Json` for structured log ingestion. |
| `Logging__MinimumLevel` | `Information` (TutorHub uses `Debug` in Development) | Override application verbosity with a Serilog level. Framework overrides remain in effect. |
| `Logging__IncludeStackTrace` | `true` in Development, otherwise `false` | Show up to 32 application frames instead of the first location. |
| `Logging__SlowRequestThresholdMs` | `1000` | Positive HTTP duration threshold in milliseconds. |

Text includes level, category, component, message and available context. Categories are `HTTP`, `JOB`, `DB`, `REDIS` and `APP`. Filter by component for a specific handler or feature. JSON includes `@t`, `@l`, `@m`, `Category`, `Component`, `SourceContext` and selected scalar fields. Use `CorrelationId` for HTTP requests, `JobName` for workers and business IDs for financial operations. Never put user input in template literals. The console formatter omits raw exception messages, SQL and unapproved property values.

### Startup and background workers

After host startup the API checks database and Redis connectivity and reads EF migration history. A pending migration warning names the next migration. This diagnostic has a 15-second cancellation budget and never applies migrations. It does not change readiness. Applied IDs alone cannot detect manual schema drift.

Worker batches report processed counts and duration. Empty batches use Debug. A failed loop reports the initial exception, then summarizes consecutive identical failures at most once per five minutes and reports recovery on the next completed batch. Individual item failures keep their own logs. SQLSTATE `42703` indicates an undefined column. Check the connected database, schema and migration history.

### End-to-End Correlation
1. Frontend `frontend/src/shared/api/api.js` attaches `X-Correlation-ID: corr-<uuid>` on every Axios request.
2. `CorrelationIdMiddleware` reads or generates `X-Correlation-ID`, sets `HttpContext.TraceIdentifier`, echoes the header in CORS-exposed responses, and pushes `CorrelationId` into Serilog `LogContext` **before** request logging and `GlobalExceptionHandler`.
3. `AuditLogService` and `MailKitEmailSender` propagate the same `CorrelationId` to `AuditLogs` and outbound email headers.

### Request and use-case levels

- HTTP summaries use the route template or `(unmatched)`. Successful probes use Debug, failed probes and server errors use Error. HTTP 401, 403, 429 and slow requests use Warning. Other responses use Information.
- The exception handler records handled client exceptions at Warning without their message or stack and server exceptions at Error. The response contract is unchanged.
- MediatR records the use case at Debug and warns after 1,000 ms.

## Health Probes

| Endpoint | Purpose | Checks |
| --- | --- | --- |
| `GET /health/live` | Process liveness | None (fast 200 OK) |
| `GET /health/ready` | Readiness for traffic | `database` (`CanConnectAsync`) + `redis` (`PingAsync`, 2s timeout) |

Readiness returns HTTP 200 with `Degraded` when only Redis fails. PostgreSQL failure returns HTTP 503 with `Unhealthy` even when Redis is also down. Monitor the response status field to detect Redis outages.
