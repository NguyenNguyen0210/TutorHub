# Threat Model & Security Controls

[Docs Hub](../README.md) | [Security Policy](../../SECURITY.md)

This document maps TutorHub's primary attack surfaces to the concrete controls implemented in the codebase.

| Threat / Surface | Mitigation Implemented | Code Location |
| --- | --- | --- |
| **Stolen JWTs and passive SignalR listeners** | HTTP verifies signed identity and expiry locally (5-minute access token). A JWT can retain access until expiry after a ban or role change; revoking refresh tokens prevents renewal. SignalR verifies active account status once during hub authentication (`OnTokenValidated` on `/hubs`) and closes connections automatically at JWT expiry (`CloseOnAuthenticationExpiration = true`). | AuthenticationExtensions.cs, RealtimeExtensions.cs |
| **Brute-Force Login & OTP Guessing** | BCrypt (work factor 12); `RedisLoginLockoutStore` locks after `Auth:MaxFailedAttempts` (5) for `Auth:LockoutMinutes` (15) via atomic Redis `INCR`/`SET NX` with TTL; `PasswordResetOtpStore` limits OTP verification to 5 attempts and deletes on match/exhaustion via atomic Redis commands. | `BcryptPasswordHasher.cs`, `RedisLoginLockoutStore.cs`, `PasswordResetOtpStore.cs` |
| **Refresh Token Theft / Replay** | Raw 64-byte CSPRNG tokens are never stored; only keyed `HMACSHA256(RefreshTokenOptions.Pepper, rawToken)` hashes are persisted with `RevokedAt` concurrency tokens for rotation. | `RefreshTokenHasher.cs`, `RefreshToken.cs` |
| **Invalid Google credentials** | Google Identity Services returns an ID token. The backend validates its signature and audience and requires a verified email. | `GoogleTokenVerifier.cs` |
| **VNPay IPN Forgery & Replay** | `VnPayPaymentGateway.VerifyAndParseCallback` verifies HMAC-SHA512 over sorted `vnp_*` parameters, validates `TmnCode` and `CurrCode == VND`, and runs inside idempotent booking & top-up handlers backed by unique indexes. | `VnPayPaymentGateway.cs`, `HandlePaymentWebhookCommandHandler.cs` |
| **Invalid Wallet Balances & Duplicate Settlement** | DB `CK_Wallet_NonNegativeBalances` enforces `>= 0`; unique indexes (`IX_Enrollments_BookingId`, `IX_Transactions_PaymentGatewayRef`, `IX_Transactions_SessionId`), terminal state checks, optimistic concurrency tokens (`Withdrawal.Status`, `Dispute` `xmin`), and `ExpectedAvailableBalance` guard prevent duplicate settlement/stale adjustments. Explicit row locks are currently omitted (see [ADR-0004](../adr/0004-postgresql-concurrency.md)). | `WalletConfiguration.cs`, `AppDbContext.cs` |
| **Malicious File Uploads** | `FileSignatureValidator` inspects magic bytes (JPEG, PNG, PDF, WEBP, GIF, MP4 ISO BMFF, TXT) alongside centralized `UploadLimits` (10 MB dispute evidence, 100 MB demo video). | `FileSignatureValidator.cs`, `UploadLimits.cs` |
| **Sensitive Data Exposure in Logs** | `LoggingBehavior<,>` only logs `UseCase` name and duration (never `{@Request}`/`{@Response}`); `ForgotPasswordLoggingTests` verifies OTPs are never logged; `GlobalExceptionHandler` hides inner exception details outside Development. | `LoggingBehavior.cs`, `GlobalExceptionHandler.cs` |
| **Swagger exposure** | Swagger UI is enabled only in Development. | `SwaggerExtensions.cs` |

## HTTP access token boundaries

- Login, Google sign-in, account linking and refresh check the account before issuing credentials.
- The HTTP bearer handler validates the signature, issuer, audience, lifetime and user identifier locally. An already issued JWT keeps its original expiration, including tokens issued before the five-minute default took effect.
- Under the [stateless HTTP authentication policy](../requirements/functional-requirements.md), MVC trusts the signed identity and role until expiry for reads and writes. This includes wallet access and password changes. A ban or role change therefore takes effect for HTTP authorization when the existing token expires.
- Resetting a password or revoking a refresh token does not revoke an existing access token.
- Resource ownership, admin policies and financial transaction checks still apply. Anonymous payment callbacks use gateway verification independently of bearer authentication.
