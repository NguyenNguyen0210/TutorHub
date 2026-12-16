# Security Policy

## Supported Versions

| Version | Supported |
| --- | --- |
| `main` (current) | Yes |

## Reporting a Vulnerability

If you discover a security vulnerability in **TutorHub**, please **do not** open a public GitHub issue.

Instead, report it privately to the maintainer:
- **GitHub Security Advisories**: Use the repository's **Security -> Advisories -> Report a vulnerability** flow if enabled.
- **Direct Contact**: Reach out to [Nguyen Nguyen](https://github.com/NguyenNguyen0210) with:
  - A clear description of the vulnerability and its potential impact.
  - Step-by-step reproduction instructions or a proof-of-concept.
  - Any affected endpoints, components, or configuration files.

You can expect an acknowledgment within **48 hours** and a remediation plan once the issue is confirmed.

## Implemented Security Controls

For technical details on TutorHub's security architecture, see the [Threat Model](docs/design/threat-model.md). Key controls include:
- **Authentication & Immediate Revocation**: HMAC-SHA256 JWT access tokens (`ClockSkew = Zero`), rotating HMAC-SHA256-peppered refresh tokens, BCrypt (work factor 12) passwords, brute-force lockout, and per-request + 5-second SignalR `TokenVersion` / `AccountStatus` checks.
- **Payment & Financial Integrity**: VNPay HMAC-SHA512 signature verification, `[Idempotent]` SHA-256 request fingerprinting, PostgreSQL advisory/row locks, and append-only database triggers on `Transactions` and `AuditLogs`.
- **Upload & Log Safety**: Magic-byte signature inspection (`FileSignatureValidator`), centralized `UploadLimits`, `[DevelopmentOnly]` 404 guards, and non-destructuring `LoggingBehavior` to prevent leaking credentials or OTPs.

## Credential handling

Keep real credentials in local environment variables or the deployment secret store. Use synthetic values in fixtures and examples. CI scans the checkout and incoming commits with Gitleaks. To check staged files locally, run `gitleaks git --pre-commit --staged --redact=100` from the repository root.

If a credential enters Git, stop publication and revoke or rotate it at the provider. Replace affected deployment secrets, check access logs and verify the old credential is disabled. Report only the provider, file and commit privately. Removing a file cannot invalidate a key. Coordinate any history rewrite separately with the repository owner and collaborators.
