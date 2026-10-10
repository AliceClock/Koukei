using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Data.Migrations;

public partial class CreditRoleNormalization : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("CREATE TEMP TABLE KoukeiCreditRoleValidation (InvalidCount INTEGER CHECK (InvalidCount = 0));");
        migrationBuilder.Sql($"INSERT INTO KoukeiCreditRoleValidation SELECT COUNT(*) FROM ItemPeople WHERE {SqliteCreditRoleInvariant.InvalidRule("")};");
        migrationBuilder.Sql("DROP TABLE KoukeiCreditRoleValidation;");
        migrationBuilder.Sql(SqliteCreditRoleInvariant.CreateSql);
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(SqliteCreditRoleInvariant.DropSql);
}
