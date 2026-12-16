# Threat Model & Security Controls

[Docs Hub](../README.md) | [Security Policy](../../SECURITY.md)

This document maps TutorHub's primary attack surfaces to the concrete controls implemented in the codebase.

| Threat / Surface | Mitigation Implemented | Code Location |
| --- | --- | --- |
| **Stolen / Revoked JWTs & Passive SignalR Listeners** | `JwtBearerEvents.OnTokenValidated` queries `Users` (`AsNoTracking`) for `AccountStatus.Active` and matching `TokenVersion` on every HTTP request. `ActiveAccountHubFilter` revalidates JWT `exp`, status, and `TokenVersion` on connect, per invocation, and every 5 seconds via `PeriodicTimer`. | `AuthenticationExtensions.cs`, `ActiveAccountHubFilter.cs` |
| **Brute-Force Login & OTP Guessing** | BCrypt (work factor 12); `User.RegisterFailedLogin` locks after `Auth:MaxFailedAttempts` (5) for `Auth:LockoutMinutes` (15); Redis Lua `VerifyOtpScript` limits OTP verification to 5 attempts and deletes on match/exhaustion. | `BcryptPasswordHasher.cs`, `User.cs`, `PasswordResetOtpStore.cs` |
| **Refresh Token Theft / Replay** | Raw 64-byte CSPRNG tokens are never stored; only keyed `HMACSHA256(RefreshTokenOptions.Pepper, rawToken)` hashes are persisted with `RevokedAt` concurrency tokens for rotation. | `RefreshTokenHasher.cs`, `RefreshToken.cs` |
| **OAuth CSRF / Code Interception** | Google OIDC uses PKCE (`Pkce.cs`), `prompt=select_account`, explicit `email_verified` verification, and single-use Redis `SET NX` + atomic `GETDEL` state tokens. | `GoogleAuthProvider.cs`, `DistributedExternalAuthStateStore.cs` |
| **VNPay IPN Forgery & Replay** | `VnPayPaymentGateway.VerifyAndParseCallback` verifies HMAC-SHA512 over sorted `vnp_*` parameters, validates `TmnCode` and `CurrCode == VND`, and runs inside idempotent/locked booking & top-up handlers. | `VnPayPaymentGateway.cs`, `HandlePaymentWebhookCommandHandler.cs` |
| **Duplicate Financial Requests** | `[Idempotent]` / `[Idempotent(RequireKey = true)]` computes SHA-256 fingerprint (`Method \| Path \| UserId \| SHA256(Body)`) via `DbIdempotencyStore` (409 in-flight, 422 payload mismatch, cached replay). | `IdempotentAttribute.cs`, `DbIdempotencyStore.cs` |
| **Double-Spend / Race Conditions on Wallets & Sessions** | `ITransactionLock` (`PostgresTransactionLock`) acquires sorted `pg_advisory_xact_lock` + `SELECT ... FOR UPDATE`; DB `CK_Wallet_NonNegativeBalances` enforces `>= 0`. | `PostgresAdvisoryLock.cs`, `WalletConfiguration.cs` |
| **Malicious File Uploads** | `FileSignatureValidator` inspects magic bytes (JPEG, PNG, PDF, WEBP, GIF, MP4 ISO BMFF, TXT) alongside centralized `UploadLimits` (10 MB chat/evidence, 100 MB demo video). | `FileSignatureValidator.cs`, `UploadLimits.cs` |
| **Sensitive Data Exposure in Logs** | `LoggingBehavior<,>` only logs `UseCase` name and duration (never `{@Request}`/`{@Response}`); `ForgotPasswordLoggingTests` verifies OTPs are never logged; `GlobalExceptionHandler` hides inner exception details outside Development. | `LoggingBehavior.cs`, `GlobalExceptionHandler.cs` |
| **Dev Endpoints in Production** | `[DevelopmentOnly]` resource filter returns `404 NotFound` outside `Development`; Swagger UI is only enabled in `Development`. | `DevelopmentOnlyAttribute.cs`, `SwaggerExtensions.cs` |
