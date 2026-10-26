using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Koukei.Data.Migrations
{
    /// <inheritdoc />
    public partial class SevenCategoryBaseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MediaClass",
                table: "MediaVersions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ContentForm",
                table: "MediaItems",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PrimaryCategory",
                table: "MediaItems",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PrimaryCategoryOrigin",
                table: "MediaItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.Sql(SqliteClassificationInvariants.SevenCategoryCreateSql);

            migrationBuilder.CreateIndex(
                name: "IX_MediaItems_PrimaryCategory_DateCreated",
                table: "MediaItems",
                columns: new[] { "PrimaryCategory", "DateCreated" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MediaItems_PrimaryCategory_DateCreated",
                table: "MediaItems");

            migrationBuilder.DropColumn(
                name: "MediaClass",
                table: "MediaVersions");

            migrationBuilder.DropColumn(
                name: "ContentForm",
                table: "MediaItems");

            migrationBuilder.DropColumn(
                name: "PrimaryCategory",
                table: "MediaItems");

            migrationBuilder.DropColumn(
                name: "PrimaryCategoryOrigin",
                table: "MediaItems");
        }
    }
}
