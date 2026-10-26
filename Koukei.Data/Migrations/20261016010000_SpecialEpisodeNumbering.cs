using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Koukei.Data.Migrations;

public partial class SpecialEpisodeNumbering : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "EpisodeNumberText", table: "MediaItems", type: "TEXT", maxLength: 64, nullable: true);
        migrationBuilder.AddColumn<string>(name: "EpisodeType", table: "MediaItems", type: "TEXT", maxLength: 16, nullable: true);
        migrationBuilder.AddColumn<int>(name: "AirsBeforeSeasonNumber", table: "MediaItems", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<int>(name: "AirsBeforeEpisodeNumber", table: "MediaItems", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<int>(name: "AirsAfterSeasonNumber", table: "MediaItems", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<int>(name: "AirsAfterEpisodeNumber", table: "MediaItems", type: "INTEGER", nullable: true);
        migrationBuilder.Sql("UPDATE MediaItems SET EpisodeType = 'special' WHERE ItemKind = 104 AND ParentIndexNumber = 0;");
        migrationBuilder.Sql(SqliteEpisodeNumberingConstraints.CreateSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TRIGGER IF EXISTS EpisodeNumbering_0; DROP TRIGGER IF EXISTS EpisodeNumbering_1;");
        migrationBuilder.DropColumn(name: "EpisodeNumberText", table: "MediaItems");
        migrationBuilder.DropColumn(name: "EpisodeType", table: "MediaItems");
        migrationBuilder.DropColumn(name: "AirsBeforeSeasonNumber", table: "MediaItems");
        migrationBuilder.DropColumn(name: "AirsBeforeEpisodeNumber", table: "MediaItems");
        migrationBuilder.DropColumn(name: "AirsAfterSeasonNumber", table: "MediaItems");
        migrationBuilder.DropColumn(name: "AirsAfterEpisodeNumber", table: "MediaItems");
    }
}
