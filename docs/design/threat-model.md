# Threat Model & Security Controls

[Docs Hub](../README.md) | [Security Policy](../../SECURITY.md)

This document maps TutorHub's primary attack surfaces to the concrete controls implemented in the codebase.

| Threat / Surface | Mitigation Implemented | Code Location |
| --- | --- | --- |
| **Stolen JWTs and passive SignalR listeners** | HTTP verifies signed identity and expiry locally. Ordinary reads can continue after a ban or password change until expiry (five minutes for newly issued tokens). Sensitive operations check current account status and role. Revoking refresh tokens prevents renewal. SignalR rechecks active status and expiry on connect, invocation and every five seconds. | AuthenticationExtensions.cs, SensitiveOperationFilter.cs, ActiveAccountHubFilter.cs |
| **Brute-Force Login & OTP Guessing** | BCrypt (work factor 12); `User.RegisterFailedLogin` locks after `Auth:MaxFailedAttempts` (5) for `Auth:LockoutMinutes` (15); Redis Lua `VerifyOtpScript` limits OTP verification to 5 attempts and deletes on match/exhaustion. | `BcryptPasswordHasher.cs`, `User.cs`, `PasswordResetOtpStore.cs` |
| **Refresh Token Theft / Replay** | Raw 64-byte CSPRNG tokens are never stored; only keyed `HMACSHA256(RefreshTokenOptions.Pepper, rawToken)` hashes are persisted with `RevokedAt` concurrency tokens for rotation. | `RefreshTokenHasher.cs`, `RefreshToken.cs` |
| **Invalid Google credentials** | Google Identity Services returns an ID token. The backend validates its signature and audience and requires a verified email. | `GoogleTokenVerifier.cs` |
| **VNPay IPN Forgery & Replay** | `VnPayPaymentGateway.VerifyAndParseCallback` verifies HMAC-SHA512 over sorted `vnp_*` parameters, validates `TmnCode` and `CurrCode == VND`, and runs inside idempotent/locked booking & top-up handlers. | `VnPayPaymentGateway.cs`, `HandlePaymentWebhookCommandHandler.cs` |
| **Duplicate Financial Requests** | `[Idempotent]` / `[Idempotent(RequireKey = true)]` computes SHA-256 fingerprint (`Method \| Path \| UserId \| SHA256(Body)`) via `DbIdempotencyStore` (409 in-flight, 422 payload mismatch, cached replay). | `IdempotentAttribute.cs`, `DbIdempotencyStore.cs` |
| **Double-Spend / Race Conditions on Wallets & Sessions** | `ITransactionLock` (`PostgresTransactionLock`) acquires deterministic row-level `SELECT ... FOR UPDATE` / `FOR NO KEY UPDATE` locks; DB `CK_Wallet_NonNegativeBalances` enforces `>= 0`. | `PostgresTransactionLock.cs`, `WalletConfiguration.cs` |
| **Malicious File Uploads** | `FileSignatureValidator` inspects magic bytes (JPEG, PNG, PDF, WEBP, GIF, MP4 ISO BMFF, TXT) alongside centralized `UploadLimits` (10 MB chat/evidence, 100 MB demo video). | `FileSignatureValidator.cs`, `UploadLimits.cs` |
| **Sensitive Data Exposure in Logs** | `LoggingBehavior<,>` only logs `UseCase` name and duration (never `{@Request}`/`{@Response}`); `ForgotPasswordLoggingTests` verifies OTPs are never logged; `GlobalExceptionHandler` hides inner exception details outside Development. | `LoggingBehavior.cs`, `GlobalExceptionHandler.cs` |
| **Dev Endpoints in Production** | `[DevelopmentOnly]` resource filter returns `404 NotFound` outside `Development`; Swagger UI is only enabled in `Development`. | `DevelopmentOnlyAttribute.cs`, `SwaggerExtensions.cs` |

## HTTP access token boundaries

- Login, Google sign-in, account linking and refresh check the account before issuing credentials.
- The HTTP bearer handler validates the signature, issuer, audience, lifetime and user identifier locally. An already issued JWT keeps its original expiration, including tokens issued before the five-minute default took effect.
- The MVC authorization filter checks the current account and role for protected mutations except wishlist and notification updates. It also checks admin requests and protected wallet, transaction, payment, dispute, media and conversation reads. A suspended or banned account fails these checks with HTTP 403.
- Other reads and the two low-risk update categories can continue until expiration. Resetting a password or revoking a refresh token does not revoke an existing access token, even for sensitive operations if the account remains active and its role has not changed.
- Resource ownership, admin policies and financial transaction checks still apply. Anonymous payment callbacks use gateway verification independently of bearer authentication.
