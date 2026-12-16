using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorHub.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HardenAdminGovernanceSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AuditLogs_Users_UserId",
                table: "AuditLogs");

            migrationBuilder.DropIndex(
                name: "IX_Reports_BookingId",
                table: "Reports");

            migrationBuilder.DropIndex(
                name: "IX_Disputes_OriginalTransactionId",
                table: "Disputes");

            migrationBuilder.CreateIndex(
                name: "IX_Reports_BookingId_ReporterUserId",
                table: "Reports",
                columns: new[] { "BookingId", "ReporterUserId" },
                unique: true,
                filter: "\"Status\" = 'Open' AND \"BookingId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Reports_ReporterUserId_ReportedUserId_Direct",
                table: "Reports",
                columns: new[] { "ReporterUserId", "ReportedUserId" },
                unique: true,
                filter: "\"Status\" = 'Open' AND \"ReportType\" = 'UserConduct' AND \"BookingId\" IS NULL AND \"ReportedUserId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Disputes_FinancialResolutionSessionId",
                table: "Disputes",
                column: "SessionId",
                unique: true,
                filter: "\"AffectsFinancialResolution\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "IX_Disputes_SessionId",
                table: "Disputes",
                column: "SessionId");

            migrationBuilder.AddForeignKey(
                name: "FK_AuditLogs_Users_UserId",
                table: "AuditLogs",
                column: "UserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AuditLogs_Users_UserId",
                table: "AuditLogs");

            migrationBuilder.DropIndex(
                name: "IX_Reports_BookingId_ReporterUserId",
                table: "Reports");

            migrationBuilder.DropIndex(
                name: "IX_Reports_ReporterUserId_ReportedUserId_Direct",
                table: "Reports");

            migrationBuilder.DropIndex(
                name: "IX_Disputes_FinancialResolutionSessionId",
                table: "Disputes");

            migrationBuilder.DropIndex(
                name: "IX_Disputes_SessionId",
                table: "Disputes");

            migrationBuilder.CreateIndex(
                name: "IX_Reports_BookingId",
                table: "Reports",
                column: "BookingId");

            migrationBuilder.CreateIndex(
                name: "IX_Disputes_OriginalTransactionId",
                table: "Disputes",
                column: "OriginalTransactionId",
                unique: true,
                filter: "\"AffectsFinancialResolution\" = TRUE");

            migrationBuilder.AddForeignKey(
                name: "FK_AuditLogs_Users_UserId",
                table: "AuditLogs",
                column: "UserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
