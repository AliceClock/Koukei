using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Data.Migrations;

public partial class SourceIdentityInvariants : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("CREATE TEMP TABLE KoukeiSourceValidation (InvalidCount INTEGER CHECK (InvalidCount = 0));");
        foreach (var table in SqliteSourceIdentityInvariants.Tables)
            migrationBuilder.Sql($"INSERT INTO KoukeiSourceValidation SELECT COUNT(*) FROM {table} WHERE {SqliteSourceIdentityInvariants.InvalidRule("", table == "CreditExternalIdentities")};");
        migrationBuilder.Sql("DROP TABLE KoukeiSourceValidation;");
        migrationBuilder.Sql(SqliteSourceIdentityInvariants.CreateSql);
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(SqliteSourceIdentityInvariants.DropSql);
}
