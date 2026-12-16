using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorHub.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MergeTutorApplicationActiveUniqueIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DO $$
DECLARE
    dup_count integer;
BEGIN
    SELECT COUNT(*) INTO dup_count
    FROM (
        SELECT ""UserId""
        FROM ""TutorApplications""
        WHERE ""Status"" IN ('Pending', 'Approved')
        GROUP BY ""UserId""
        HAVING COUNT(*) > 1
    ) duplicates;

    IF dup_count > 0 THEN
        RAISE EXCEPTION 'Cannot create UX_TutorApplications_OneActivePerUser: % user(s) have multiple Pending/Approved TutorApplications. Resolve duplicates manually before retrying migration.', dup_count;
    END IF;
END $$;");

            migrationBuilder.DropIndex(
                name: "UX_TutorApplications_OneApprovedPerUser",
                table: "TutorApplications");

            migrationBuilder.DropIndex(
                name: "UX_TutorApplications_OnePendingPerUser",
                table: "TutorApplications");

            migrationBuilder.CreateIndex(
                name: "UX_TutorApplications_OneActivePerUser",
                table: "TutorApplications",
                column: "UserId",
                unique: true,
                filter: "\"Status\" IN ('Pending', 'Approved')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_TutorApplications_OneActivePerUser",
                table: "TutorApplications");

            migrationBuilder.CreateIndex(
                name: "UX_TutorApplications_OneApprovedPerUser",
                table: "TutorApplications",
                column: "UserId",
                unique: true,
                filter: "\"Status\" = 'Approved'");

            migrationBuilder.CreateIndex(
                name: "UX_TutorApplications_OnePendingPerUser",
                table: "TutorApplications",
                column: "UserId",
                unique: true,
                filter: "\"Status\" = 'Pending'");
        }
    }
}
