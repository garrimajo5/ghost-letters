using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GhostLetters.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SummonedPlayerMemory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ai_memory",
                schema: "public",
                table: "game_players",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ai_memory_version",
                schema: "public",
                table: "game_players",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ai_memory",
                schema: "public",
                table: "game_players");

            migrationBuilder.DropColumn(
                name: "ai_memory_version",
                schema: "public",
                table: "game_players");
        }
    }
}
