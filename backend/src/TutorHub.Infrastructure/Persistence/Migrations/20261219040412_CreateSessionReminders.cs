using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorHub.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CreateSessionReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Reminders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    DueAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ProcessedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Reminders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Reminders_Sessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "Sessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Preserve overdue reminders that are still useful. A null deadline may already have been sent.
            migrationBuilder.Sql("""
                INSERT INTO "Reminders" ("Id", "SessionId", "Type", "DueAt", "Status", "CreatedAt")
                SELECT gen_random_uuid(), s."Id",
                    CASE s."Status" WHEN 'Scheduled' THEN 'SessionStartingSoon' ELSE 'GracePeriodClosingSoon' END,
                    s."NextReminderAt", 'Pending', now()
                FROM "Sessions" s
                WHERE s."NextReminderAt" IS NOT NULL AND (
                    (s."Status" = 'Scheduled' AND s."StartAt" > now()
                        AND s."NextReminderAt" = s."StartAt" - interval '24 hours')
                    OR (s."Status" = 'AwaitingPayout' AND s."GracePeriodEndsAt" > now()
                        AND s."NextReminderAt" = s."GracePeriodEndsAt" - interval '2 hours'
                        AND NOT s."HasIssueReport" AND NOT s."IsPayoutReleased" AND s."PayoutBlockedReason" IS NULL
                        AND NOT EXISTS (SELECT 1 FROM "Disputes" d WHERE d."SessionId" = s."Id"
                            AND d."Status" NOT IN ('Resolved', 'Dismissed'))));
                """);

            migrationBuilder.DropIndex(
                name: "IX_Sessions_NextReminderAt",
                table: "Sessions");

            migrationBuilder.DropColumn(
                name: "NextReminderAt",
                table: "Sessions");

            migrationBuilder.CreateIndex(
                name: "IX_Reminders_DueAt_Id",
                table: "Reminders",
                columns: new[] { "DueAt", "Id" },
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_Reminders_SessionId_Type_Status",
                table: "Reminders",
                columns: new[] { "SessionId", "Type", "Status" },
                unique: true,
                filter: "\"Status\" = 'Pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "NextReminderAt",
                table: "Sessions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE "Sessions" s SET "NextReminderAt" = r."DueAt"
                FROM "Reminders" r
                WHERE r."SessionId" = s."Id" AND r."Status" = 'Pending'
                    AND ((r."Type" = 'SessionStartingSoon' AND s."Status" = 'Scheduled')
                        OR (r."Type" = 'GracePeriodClosingSoon' AND s."Status" = 'AwaitingPayout'));
                """);

            migrationBuilder.DropTable(
                name: "Reminders");

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_NextReminderAt",
                table: "Sessions",
                column: "NextReminderAt",
                filter: "\"NextReminderAt\" IS NOT NULL");
        }
    }
}
