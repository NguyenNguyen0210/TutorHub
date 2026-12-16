using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorHub.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReplaceUsersEmailIndexWithCaseInsensitive : Migration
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
        SELECT LOWER(BTRIM(""Email""))
        FROM ""Users""
        GROUP BY LOWER(BTRIM(""Email""))
        HAVING COUNT(*) > 1
    ) duplicates;

    IF dup_count > 0 THEN
        RAISE EXCEPTION 'Cannot create UX_Users_NormalizedEmail: % case-insensitive duplicate email(s) exist in Users. Resolve duplicates manually before retrying migration.', dup_count;
    END IF;
END $$;");

            migrationBuilder.Sql(@"
UPDATE ""Users""
SET ""Email"" = LOWER(BTRIM(""Email""))
WHERE ""Email"" <> LOWER(BTRIM(""Email""));");

            migrationBuilder.DropIndex(
                name: "IX_Users_Email",
                table: "Users");

            migrationBuilder.Sql(@"
CREATE UNIQUE INDEX ""UX_Users_NormalizedEmail""
ON ""Users"" (LOWER(""Email""));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP INDEX IF EXISTS ""UX_Users_NormalizedEmail"";");

            migrationBuilder.CreateIndex(
                name: "IX_Users_Email",
                table: "Users",
                column: "Email",
                unique: true);
        }
    }
}
