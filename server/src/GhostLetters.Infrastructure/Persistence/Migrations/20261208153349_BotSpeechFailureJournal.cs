using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace GhostLetters.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BotSpeechFailureJournal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bot_speech_log",
                schema: "public",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    game_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    round = table.Column<int>(type: "integer", nullable: false),
                    turn_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    stage = table.Column<string>(type: "text", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bot_speech_log", x => x.id);
                    table.ForeignKey(
                        name: "fk_bot_speech_log_games_game_id",
                        column: x => x.game_id,
                        principalSchema: "public",
                        principalTable: "games",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bot_speech_log_game_id_id",
                schema: "public",
                table: "bot_speech_log",
                columns: new[] { "game_id", "id" });

            migrationBuilder.Sql("""
                INSERT INTO public.bot_speech_log (created_at, game_id, bot_id, round, turn_id, attempt, stage, reason, action)
                SELECT created_at, game_id, author_id, round, id, 0, 'archive',
                       coalesce(nullif(split_part(bot_text_source, ':', 2), ''), 'reason_not_recorded'), 'fallback'
                FROM public.chat_messages
                WHERE author_id IS NOT NULL AND (bot_text_source = 'fallback' OR bot_text_source LIKE 'fallback:%')
                ORDER BY created_at, id
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bot_speech_log",
                schema: "public");
        }
    }
}
