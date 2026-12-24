using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorHub.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DropConversationLastMessageColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Conversations_Student",
                table: "Conversations");

            migrationBuilder.DropIndex(
                name: "IX_Conversations_Tutor",
                table: "Conversations");

            migrationBuilder.DropColumn(
                name: "LastMessageAt",
                table: "Conversations");

            migrationBuilder.DropColumn(
                name: "LastMessageId",
                table: "Conversations");

            migrationBuilder.DropColumn(
                name: "LastMessagePreview",
                table: "Conversations");

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_Student",
                table: "Conversations",
                columns: new[] { "StudentProfileId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_Tutor",
                table: "Conversations",
                columns: new[] { "TutorProfileId", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Conversations_Student",
                table: "Conversations");

            migrationBuilder.DropIndex(
                name: "IX_Conversations_Tutor",
                table: "Conversations");

            migrationBuilder.AddColumn<DateTime>(
                name: "LastMessageAt",
                table: "Conversations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LastMessageId",
                table: "Conversations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastMessagePreview",
                table: "Conversations",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_Student",
                table: "Conversations",
                columns: new[] { "StudentProfileId", "LastMessageAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_Tutor",
                table: "Conversations",
                columns: new[] { "TutorProfileId", "LastMessageAt", "Id" });
        }
    }
}
