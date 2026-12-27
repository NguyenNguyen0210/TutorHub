# Local setup and configuration

[Back to TutorHub](../../README.md) | [Docs Hub](../README.md) | [Deployment](../operations/deployment.md) | [API reference](../design/api-spec.md) | [Testing](testing.md)

## Local setup

### Prerequisites

- .NET SDK 10.0.116 or a compatible 10.0.1xx patch as specified in [global.json](../../global.json).
- Node.js 24 LTS and npm for Vite 7. Use `npm ci` from `frontend/` to match the lockfile.
- Docker Compose, or an existing local PostgreSQL 16 and Redis 7 instance.
- Valid VNPay and AWS S3 object storage configuration for API startup (optional `ObjectStorage__ServiceUrl` supports MinIO/LocalStack); use VNPay sandbox for development payments.

The commands below use **PowerShell**. Run them from the repository root unless another directory is specified.

### 1. Clone and configure

```powershell
git clone https://github.com/NguyenNguyen0210/TutorHub.git
cd TutorHub
Copy-Item .env.example .env
```

Update `.env` with your local connection details and integration credentials. In Development, its dotenv loader reads the local file without overriding existing process environment variables.

See [Configuration](#backend) for the required backend settings before continuing.

### 2. Start PostgreSQL and Redis

```powershell
docker compose up -d postgres redis
```

Default PostgreSQL settings are database/user/password `tutorhub`, exposed on host port `5433`. Redis is exposed on `6379`. If you customize database credentials, keep the API connection string consistent with the PostgreSQL volume's existing credentials.

### 3. Apply migrations

```powershell
dotnet restore backend/TutorHub.sln
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet ef database update --project backend/src/TutorHub.Infrastructure --startup-project backend/src/TutorHub.Api
```

This creates the schema in the local database (`dotnet tool install --global dotnet-ef --version 10.0.16` once if the EF CLI is missing). The Compose API service applies the same migrations on startup through `Database__MigrateOnStartup`.

### 4. Run the API

```powershell
dotnet run --project backend/src/TutorHub.Api --launch-profile http
```

### 5. Run the frontend

In a separate terminal:

```powershell
cd frontend
npm ci
npm run dev
```

| Service | Local URL |
| --- | --- |
| Web application | <http://localhost:5173> |
| API | <http://localhost:5129> |
| Swagger UI — Development only | <http://localhost:5129/swagger> |
| Readiness for PostgreSQL and Redis | <http://localhost:5129/health/ready> |
| Liveness | <http://localhost:5129/health/live> |

## Backend

The [local environment template](../../.env.example) documents backend settings. The API uses .NET configuration paths with double underscores (`Jwt__Secret`); the [production template](../../.env.production.example) uses Compose variable names that are mapped to those API settings.

| Configuration | Purpose |
| --- | --- |
| `ConnectionStrings__DefaultConnection` | PostgreSQL connection; the template uses `localhost:5433`. |
| `ConnectionStrings__Redis` | Redis connection; the local default is `localhost:6379`. |
| `Jwt__Secret`, `RefreshToken__Pepper` | Separate random values of at least 32 characters each. |
| `VnPay__TmnCode`, `VnPay__HashSecret`, `VnPay__BaseUrl` | VNPay merchant credentials and sandbox gateway URL. |
| `VnPay__ReturnUrl` | Use `http://localhost:5173/payment/return` for the frontend payment result page. |
| `ObjectStorage__Provider`, `ObjectStorage__BucketName`, `ObjectStorage__Region` | Object storage provider (default `AwsS3`), S3 bucket name, and AWS region (default `ap-southeast-1`). |
| `ObjectStorage__AccessKeyId`, `ObjectStorage__SecretAccessKey` | IAM user credentials for S3. Leave both empty on AWS EC2/ECS/EKS to authenticate via IAM Role (default credentials chain). |
| `ObjectStorage__ServiceUrl` | Optional custom endpoint for local S3 emulators (e.g., MinIO `http://localhost:9000`); leave empty for standard AWS S3. |
| `PlatformFee__Rate` | Platform fee as a decimal fraction (default `0.10`). |
| `Cors__AllowedOrigins` | Comma-separated list of frontend origins. For example, `http://localhost:5173,http://localhost:4173`. |
| `Smtp__*` | Resend via MailKit SMTP; leaving the host empty enables log-only delivery in Development. |
| `ExternalAuth__Google__ClientId` | Optional Google sign-in Client ID used to verify ID token audience; leave empty to disable. Must match `VITE_GOOGLE_CLIENT_ID` on the frontend. |

Keep credentials in local environment files or deployment secrets; `VITE_*` variables are exposed to the browser.

### Object storage: AWS S3 bucket setup

Keep **Block all public access** enabled (TutorHub serves files via short-lived presigned URLs). On your S3 bucket:

1. **CORS** (required for browser direct uploads via presigned `PUT` URLs): allow your frontend origins (`http://localhost:5173` and production domain) with methods `GET`, `PUT`, `HEAD`, allowed headers `["*"]`, and exposed header `ETag`.
2. **Lifecycle rule**: expire objects under prefix `staging/` after `1` day to clean up abandoned direct uploads.
3. **IAM least-privilege policy**: grant `s3:ListBucket` on `arn:aws:s3:::<bucket>` (required so missing keys return `404 NotFound` instead of `403 Forbidden`) and `s3:GetObject`, `s3:PutObject`, `s3:DeleteObject` on `arn:aws:s3:::<bucket>/*`.

To copy existing objects from Cloudflare R2 to AWS S3 with full key/size verification, run `scripts/migrate-r2-to-s3.ps1 -DryRun` first and then `scripts/migrate-r2-to-s3.ps1`.

CORS requires at least one explicit HTTP or HTTPS origin at startup. Use the `Cors:AllowedOrigins` array in appsettings or a comma-separated value in `Cors__AllowedOrigins`. The environment variable replaces the appsettings array. Use origins without a trailing slash, such as `http://localhost:5173`. Development origins are defined in `appsettings.Development.json`.

### Email delivery: Resend over SMTP

Email still uses `IEmailSender` and MailKit, including the existing notification delivery job and retries. No Resend SDK or HTTP email endpoint is used. Verify the sending domain `tutorhub.id.vn` in Resend, then create an API key with permission to send from that domain.

```dotenv
Smtp__Host=smtp.resend.com
Smtp__Port=465
Smtp__UseSsl=true
Smtp__UserName=resend
Smtp__Password=
Smtp__FromAddress=no-reply@tutorhub.id.vn
Smtp__FromDisplayName=TutorHub
```

Set `Smtp__Password` to the actual Resend API key in the local `.env` or deployment secret settings. It is not a Gmail App Password or the password of the sender mailbox. Do not commit the key or expose it in frontend variables. Restart the API after updating configuration.

For production Compose, use `SMTP_HOST`, `SMTP_PORT`, `SMTP_USESSL`, `SMTP_USERNAME`, `SMTP_PASSWORD`, `SMTP_FROM_ADDRESS`, and `SMTP_FROM_DISPLAY_NAME` from `.env.production.example`. For a host running .NET directly, use the `Smtp__*` names above.

Port `465` (or `2465`) uses implicit SSL/TLS with `UseSsl=true`. If the hosting environment requires STARTTLS, use port `587` (or `25`/`2587`) with `UseSsl=false`; MailKit requires the TLS upgrade before authenticating. Resend-specific credential and TLS settings are validated at startup. See [Resend SMTP documentation](https://resend.com/docs/send-with-smtp).

Development can explicitly leave `Smtp__Host` empty to use the log-only sender. Production requires a real SMTP configuration. SMTP acceptance confirms handoff to Resend; delivery to the recipient should be checked in the Resend dashboard.

## Frontend

The frontend defaults to the API on port `5129` and derives `/hubs/realtime` from `VITE_API_BASE_URL`. To change endpoints, create `frontend/.env.local`:

```dotenv
VITE_API_BASE_URL=http://localhost:5129/api/v1
# Optional override if the SignalR hub is served from a different origin:
# VITE_REALTIME_HUB_URL=http://localhost:5129/hubs/realtime
# Optional Sign in with Google (must match backend ExternalAuth__Google__ClientId; leave empty to hide).
# Also register http://localhost:5173/auth/google/callback in Google Cloud Console Authorized redirect URIs:
# VITE_GOOGLE_CLIENT_ID=
```

Restart Vite after changing environment variables. When changing the frontend address, update CORS and the VNPay return URL as well.
