using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GhostLetters.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SummonedPersonaVoice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "voice",
                schema: "public",
                table: "summoned_personas",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "voice_role",
                schema: "public",
                table: "summoned_personas",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "voice",
                schema: "public",
                table: "summoned_personas");

            migrationBuilder.DropColumn(
                name: "voice_role",
                schema: "public",
                table: "summoned_personas");
        }
    }
}
