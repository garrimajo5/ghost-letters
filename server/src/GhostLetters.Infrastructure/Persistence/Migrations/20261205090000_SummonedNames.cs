using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GhostLetters.Infrastructure.Persistence.Migrations;

[DbContext(typeof(GhostLettersDbContext))]
[Migration("20261205090000_SummonedNames")]
public sealed class SummonedNames : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE users SET nickname = substr(nickname, 5)
        WHERE is_bot AND nickname LIKE 'Бот %' AND id BETWEEN
            'c36a5e11-7519-40ef-909c-000000000001' AND 'c36a5e11-7519-40ef-909c-000000000010';
        UPDATE users SET gender = 'female' WHERE id = 'c36a5e11-7519-40ef-909c-000000000007';
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE users SET nickname = 'Бот ' || nickname
        WHERE is_bot AND nickname NOT LIKE 'Бот %' AND id BETWEEN
            'c36a5e11-7519-40ef-909c-000000000001' AND 'c36a5e11-7519-40ef-909c-000000000010';
        UPDATE users SET gender = 'male' WHERE id = 'c36a5e11-7519-40ef-909c-000000000007';
        """);
}
