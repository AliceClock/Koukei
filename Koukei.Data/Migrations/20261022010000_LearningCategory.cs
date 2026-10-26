using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Koukei.Data.Migrations;

/// <summary>
/// Adds the learning category and classifies works that hold other items like their members,
/// so library tabs can list a series, season, album or show as one card.
/// </summary>
public partial class LearningCategory : Migration
{
    // Seasons before the collections above them, so a series reads its seasons' values.
    private static readonly int[] CollectionKinds = [105, 103, 106, 13, 15, 17];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(SqliteClassificationInvariants.DropSql);
        migrationBuilder.Sql(SqliteClassificationInvariants.CreateSql);
        // An unclassified collection takes the most common value among its direct members.
        foreach (var kind in CollectionKinds)
        {
            migrationBuilder.Sql($"""
                UPDATE MediaItems SET PrimaryCategory = (
                    SELECT member.PrimaryCategory FROM MediaMembership AS edge JOIN MediaItems AS member ON member.Id = edge.ChildId
                    WHERE edge.ParentId = MediaItems.Id AND member.PrimaryCategory IS NOT NULL
                    GROUP BY member.PrimaryCategory ORDER BY COUNT(*) DESC, member.PrimaryCategory LIMIT 1), PrimaryCategoryOrigin = 1
                WHERE ItemKind = {kind} AND PrimaryCategory IS NULL AND EXISTS (
                    SELECT 1 FROM MediaMembership AS edge JOIN MediaItems AS member ON member.Id = edge.ChildId
                    WHERE edge.ParentId = MediaItems.Id AND member.PrimaryCategory IS NOT NULL);
                UPDATE MediaItems SET ContentForm = (
                    SELECT member.ContentForm FROM MediaMembership AS edge JOIN MediaItems AS member ON member.Id = edge.ChildId
                    WHERE edge.ParentId = MediaItems.Id AND member.ContentForm IS NOT NULL
                    GROUP BY member.ContentForm ORDER BY COUNT(*) DESC, member.ContentForm LIMIT 1)
                WHERE ItemKind = {kind} AND ContentForm IS NULL;
                """);
        }
        // Empty or unclassified collections get what a new one of their kind gets.
        // MovieSeries 103, TvSeason 105, TvSeries 106, MusicAlbum 13, AudioBookSeries 15, Radio 17.
        migrationBuilder.Sql("""
            UPDATE MediaItems SET PrimaryCategory = CASE ItemKind WHEN 13 THEN 'music' WHEN 15 THEN 'voice_sound' WHEN 17 THEN 'radio_podcasts' ELSE 'film_tv' END,
                PrimaryCategoryOrigin = 1
            WHERE ItemKind IN (103, 105, 106, 13, 15, 17) AND PrimaryCategory IS NULL;
            UPDATE MediaItems SET ContentForm = CASE ItemKind WHEN 103 THEN 'movie' WHEN 13 THEN 'music_track' WHEN 15 THEN 'audiobook'
                WHEN 17 THEN 'radio_episode' ELSE 'episode' END
            WHERE ItemKind IN (103, 105, 106, 13, 15, 17) AND ContentForm IS NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("UPDATE MediaItems SET PrimaryCategory = NULL, PrimaryCategoryOrigin = NULL WHERE PrimaryCategory = 'learning';");
        migrationBuilder.Sql(SqliteClassificationInvariants.DropSql);
        migrationBuilder.Sql(SqliteClassificationInvariants.SevenCategoryCreateSql);
    }
}
