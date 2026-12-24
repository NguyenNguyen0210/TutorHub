using Microsoft.EntityFrameworkCore.Migrations;

namespace TutorHub.Infrastructure.Persistence.Migrations;

public partial class AddIdempotencyResult : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ResultId", table: "IdempotencyRecords", type: "uuid", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "ResultId", table: "IdempotencyRecords");
    }
}
