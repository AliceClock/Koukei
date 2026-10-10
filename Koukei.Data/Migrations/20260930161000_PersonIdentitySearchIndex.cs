using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Data.Migrations;

public partial class PersonIdentitySearchIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(SqliteSearchIndex.PersonIdentityIndexSql);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP INDEX \"IX_People_NormalizedName_Id\";");
}
