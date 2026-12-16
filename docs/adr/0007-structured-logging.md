# ADR-0007: Structured Logging & Correlation

**Status** Accepted

TutorHub needs readable terminal logs, structured ingestion and a way to trace requests across handlers and workers without exposing credentials or customer data.

## Decision

Use `ILogger<T>` in Application and Infrastructure. Keep Serilog and console formatting in the API. Bootstrap logging covers startup failures. The default text output and optional JSON output share a property allowlist. Use constant message templates and pass business IDs as structured parameters.

Run correlation middleware before request logging and exception handling. Report HTTP route templates, use-case duration and worker failures. Summarize repeated worker errors without changing retry intervals. Keep audit records and financial ledgers independent of console logging.

## Consequences

Console output omits raw provider diagnostics, SQL and unapproved properties. Operators can enable application stack frames or select JSON for ingestion. See the [monitoring guide](../operations/monitoring.md) for configuration and severity rules.
