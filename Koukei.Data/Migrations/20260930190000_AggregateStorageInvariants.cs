using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Data.Migrations;

public partial class AggregateStorageInvariants : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Abort on malformed existing state; do not silently reset versions or reorder records.
        migrationBuilder.Sql("CREATE TEMP TABLE KoukeiAggregateValidation (InvalidCount INTEGER CHECK (InvalidCount = 0));");
        foreach (var (table, field, rule) in SqliteAggregateInvariants.Rules)
            migrationBuilder.Sql($"INSERT INTO KoukeiAggregateValidation SELECT COUNT(*) FROM {table} WHERE {rule.Replace("NEW.", "")};");
        migrationBuilder.Sql("DROP TABLE KoukeiAggregateValidation;");
        migrationBuilder.Sql(SqliteAggregateInvariants.CreateSql);
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(SqliteAggregateInvariants.DropSql);
}
