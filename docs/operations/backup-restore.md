# Backup & Restore

[Docs Hub](../README.md) | [Deployment](deployment.md) | [Runbook](runbook.md)

## PostgreSQL Backup (`pg_dump`)

### Docker Compose (Production)

```bash
docker exec tutorhub-postgres-prod pg_dump -U "$POSTGRES_USER" -d "${POSTGRES_DB:-tutorhub}" -Fc > "tutorhub_$(date +%Y%m%d_%H%M%S).dump"
```

### Docker Compose (Local Dev)

```powershell
docker exec tutorhub-postgres pg_dump -U tutorhub -d tutorhub -Fc > tutorhub_local.dump
```

## PostgreSQL Restore (`pg_restore`)

> **Warning:** Stop the API container (`docker compose stop api`) before restoring so background jobs (`AutoPayoutJob`, `SessionReminderJob`) and active requests do not write to a partially restored database.

```bash
docker exec -i tutorhub-postgres-prod pg_restore -U "$POSTGRES_USER" -d "${POSTGRES_DB:-tutorhub}" --clean --if-exists < tutorhub_backup.dump
```

## Migration Safety

* Migrations live in `backend/src/TutorHub.Infrastructure/Persistence/Migrations/`.
* Always take a `pg_dump` snapshot before applying schema migrations to production.
* `Database__MigrateOnStartup=true` is enabled in Docker Compose; for zero-downtime or manual control, set it to `false` and run `dotnet ef database update` during a maintenance window.

## Redis & Object Storage
* **Redis**: Stores password reset codes, reset tokens and request limits. After a Redis data loss, users may need to request new codes. PostgreSQL retains the financial and business records.
* **Object Storage**: Stores avatars, service covers, demo videos, and dispute evidence (S3-compatible bucket such as Cloudflare R2, MinIO, or AWS S3). Configure a bucket lifecycle rule on prefix `staging/` to expire abandoned direct uploads, allow `PUT` CORS from frontend origins for demo videos, and enable bucket versioning or periodic `rclone sync` to a secondary bucket for disaster recovery.
