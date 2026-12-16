using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorHub.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BackfillMissingUserWallets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Safe, idempotent backfill: provisions zero-balance wallets for existing students
            // and approved tutors that predate eager wallet creation, without touching existing
            // wallets or transaction history.
            migrationBuilder.Sql("""
                INSERT INTO "Wallets" (
                    "Id",
                    "UserId",
                    "StudentProfileId",
                    "TutorProfileId",
                    "AvailableBalance",
                    "PendingBalance",
                    "WithdrawingBalance",
                    "CreatedAt",
                    "UpdatedAt"
                )
                SELECT
                    gen_random_uuid(),
                    u."Id",
                    sp."Id",
                    tp."Id",
                    0,
                    0,
                    0,
                    NOW() AT TIME ZONE 'UTC',
                    NOW() AT TIME ZONE 'UTC'
                FROM "Users" u
                LEFT JOIN "StudentProfiles" sp ON sp."UserId" = u."Id"
                LEFT JOIN "TutorProfiles" tp ON tp."UserId" = u."Id"
                WHERE (sp."Id" IS NOT NULL OR tp."Id" IS NOT NULL)
                  AND NOT EXISTS (SELECT 1 FROM "Wallets" w WHERE w."UserId" = u."Id")
                ON CONFLICT ("UserId") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Intentionally no-op: rolling back must never delete user wallets or ledger history.
        }
    }
}
