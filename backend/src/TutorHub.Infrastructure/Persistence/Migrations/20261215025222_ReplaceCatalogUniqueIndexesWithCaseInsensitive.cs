using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorHub.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReplaceCatalogUniqueIndexesWithCaseInsensitive : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Pre-flight duplicate check: abort cleanly without mutating or deleting any data
            // if case-insensitive duplicate active names already exist.
            migrationBuilder.Sql("""
                DO $$
                DECLARE
                    dup_category text;
                    dup_subject text;
                BEGIN
                    SELECT LOWER("Name") INTO dup_category
                    FROM "Categories"
                    WHERE "IsDeleted" = false
                    GROUP BY LOWER("Name")
                    HAVING COUNT(*) > 1
                    LIMIT 1;

                    IF dup_category IS NOT NULL THEN
                        RAISE EXCEPTION 'Cannot create UX_Categories_ActiveName: duplicate active category name (case-insensitive): %', dup_category;
                    END IF;

                    SELECT LOWER("Name") INTO dup_subject
                    FROM "Subjects"
                    WHERE "IsDeleted" = false
                    GROUP BY "CategoryId", LOWER("Name")
                    HAVING COUNT(*) > 1
                    LIMIT 1;

                    IF dup_subject IS NOT NULL THEN
                        RAISE EXCEPTION 'Cannot create UX_Subjects_ActiveName: duplicate active subject name in same category (case-insensitive): %', dup_subject;
                    END IF;
                END $$;
                """);

            migrationBuilder.DropIndex(
                name: "IX_Subjects_Name_CategoryId",
                table: "Subjects");

            migrationBuilder.DropIndex(
                name: "IX_Categories_Name",
                table: "Categories");

            migrationBuilder.Sql("""
                CREATE UNIQUE INDEX "UX_Categories_ActiveName"
                    ON "Categories" (LOWER("Name"))
                    WHERE "IsDeleted" = false;

                CREATE UNIQUE INDEX "UX_Subjects_ActiveName"
                    ON "Subjects" ("CategoryId", LOWER("Name"))
                    WHERE "IsDeleted" = false;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX IF EXISTS "UX_Subjects_ActiveName";
                DROP INDEX IF EXISTS "UX_Categories_ActiveName";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Subjects_Name_CategoryId",
                table: "Subjects",
                columns: new[] { "Name", "CategoryId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_Categories_Name",
                table: "Categories",
                column: "Name",
                unique: true,
                filter: "\"IsDeleted\" = false");
        }
    }
}
