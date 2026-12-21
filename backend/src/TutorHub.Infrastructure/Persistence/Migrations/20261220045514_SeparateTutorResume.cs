using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorHub.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SeparateTutorResume : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TutorCertifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Score = table.Column<string>(type: "text", nullable: true),
                    IssuedAt = table.Column<DateOnly>(type: "date", nullable: true),
                    ExpiresAt = table.Column<DateOnly>(type: "date", nullable: true),
                    TutorProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Institution = table.Column<string>(type: "text", nullable: true),
                    EvidenceMediaId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReplacesId = table.Column<Guid>(type: "uuid", nullable: true),
                    SubmittedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    ReviewedByAdminId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RejectionReason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TutorCertifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TutorCertifications_Media_EvidenceMediaId",
                        column: x => x.EvidenceMediaId,
                        principalTable: "Media",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TutorCertifications_TutorCertifications_ReplacesId",
                        column: x => x.ReplacesId,
                        principalTable: "TutorCertifications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TutorCertifications_TutorProfiles_TutorProfileId",
                        column: x => x.TutorProfileId,
                        principalTable: "TutorProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_TutorCertifications_Users_ReviewedByAdminId",
                        column: x => x.ReviewedByAdminId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TutorEducations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DegreeLevel = table.Column<string>(type: "text", nullable: true),
                    Major = table.Column<string>(type: "text", nullable: true),
                    StudyStatus = table.Column<string>(type: "text", nullable: true),
                    StartYear = table.Column<int>(type: "integer", nullable: true),
                    EndYear = table.Column<int>(type: "integer", nullable: true),
                    TutorProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Institution = table.Column<string>(type: "text", nullable: true),
                    EvidenceMediaId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReplacesId = table.Column<Guid>(type: "uuid", nullable: true),
                    SubmittedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    ReviewedByAdminId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RejectionReason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TutorEducations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TutorEducations_Media_EvidenceMediaId",
                        column: x => x.EvidenceMediaId,
                        principalTable: "Media",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TutorEducations_TutorEducations_ReplacesId",
                        column: x => x.ReplacesId,
                        principalTable: "TutorEducations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TutorEducations_TutorProfiles_TutorProfileId",
                        column: x => x.TutorProfileId,
                        principalTable: "TutorProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_TutorEducations_Users_ReviewedByAdminId",
                        column: x => x.ReviewedByAdminId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TutorExperiences",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TutorProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                    Organization = table.Column<string>(type: "text", nullable: false),
                    Position = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: true),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TutorExperiences", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TutorExperiences_TutorProfiles_TutorProfileId",
                        column: x => x.TutorProfileId,
                        principalTable: "TutorProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TutorCertifications_EvidenceMediaId",
                table: "TutorCertifications",
                column: "EvidenceMediaId");

            migrationBuilder.CreateIndex(
                name: "IX_TutorCertifications_ReplacesId",
                table: "TutorCertifications",
                column: "ReplacesId",
                unique: true,
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_TutorCertifications_ReviewedByAdminId",
                table: "TutorCertifications",
                column: "ReviewedByAdminId");

            migrationBuilder.CreateIndex(
                name: "IX_TutorCertifications_Status_SubmittedAt",
                table: "TutorCertifications",
                columns: new[] { "Status", "SubmittedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_TutorCertifications_TutorProfileId_Status",
                table: "TutorCertifications",
                columns: new[] { "TutorProfileId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_TutorEducations_EvidenceMediaId",
                table: "TutorEducations",
                column: "EvidenceMediaId");

            migrationBuilder.CreateIndex(
                name: "IX_TutorEducations_ReplacesId",
                table: "TutorEducations",
                column: "ReplacesId",
                unique: true,
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_TutorEducations_ReviewedByAdminId",
                table: "TutorEducations",
                column: "ReviewedByAdminId");

            migrationBuilder.CreateIndex(
                name: "IX_TutorEducations_Status_SubmittedAt",
                table: "TutorEducations",
                columns: new[] { "Status", "SubmittedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_TutorEducations_TutorProfileId_Status",
                table: "TutorEducations",
                columns: new[] { "TutorProfileId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_TutorExperiences_TutorProfileId",
                table: "TutorExperiences",
                column: "TutorProfileId");

            migrationBuilder.Sql("""
                INSERT INTO "TutorEducations"
                    ("Id", "TutorProfileId", "Title", "Status", "SubmittedAt", "ReviewedAt", "ReviewedByAdminId", "Institution", "DegreeLevel", "Major")
                SELECT a."Id", p."Id", a."Education", 'Approved', a."SubmittedAt", a."ReviewedAt", a."ReviewedByAdminId", a."University", a."DegreeLevel", a."Major"
                FROM "TutorApplications" a JOIN "TutorProfiles" p ON p."UserId" = a."UserId"
                WHERE a."Status" = 'Approved' AND NULLIF(btrim(a."Education"), '') IS NOT NULL;
                """);

            migrationBuilder.Sql("""
                INSERT INTO "TutorCertifications"
                    ("Id", "TutorProfileId", "Title", "Status", "SubmittedAt", "ReviewedAt", "ReviewedByAdminId")
                SELECT a."Id", p."Id", a."Certifications", 'Approved', a."SubmittedAt", a."ReviewedAt", a."ReviewedByAdminId"
                FROM "TutorApplications" a JOIN "TutorProfiles" p ON p."UserId" = a."UserId"
                WHERE a."Status" = 'Approved' AND NULLIF(btrim(a."Certifications"), '') IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TutorCertifications");

            migrationBuilder.DropTable(
                name: "TutorEducations");

            migrationBuilder.DropTable(
                name: "TutorExperiences");
        }
    }
}
