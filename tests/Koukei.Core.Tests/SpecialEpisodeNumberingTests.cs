using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

public sealed class SpecialEpisodeNumberingTests
{
    [Fact]
    public async Task Migration_preserves_existing_identity_numbers_and_backfills_season_zero()
    {
        using var directory = new TempDirectory();
        var path = directory.GetPath("upgrade.db");
        await using var db = SqliteTestDatabase.CreateContext(path);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261014070731_SevenCategoryBaseline");
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO MediaItems (Id,Name,ItemKind,Revision,DateCreated,IsLocked,IdentificationStatus,MetadataStatus,OrganizationStatus,IndexNumber,ParentIndexNumber)
            VALUES ({id},'Original',104,1,0,0,0,0,0,1,0)
            """);
        await db.Database.MigrateAsync();
        var item = await db.TvEpisodes.AsNoTracking().SingleAsync();
        Assert.Equal(id, item.Id);
        Assert.Equal("Original", item.Name);
        Assert.Equal(1, item.IndexNumber);
        Assert.Equal(0, item.ParentIndexNumber);
        Assert.Equal("special", item.EpisodeType);
        Assert.Null(item.EpisodeNumberText);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.True((await SqliteTestDatabase.VerifySchemaAsync(path)).IsValid);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, "OVA1")]
    [InlineData(null, "12.5")]
    [InlineData(null, "01A")]
    public async Task Direct_import_preserves_special_identity_and_reuses_season_zero(int? number, string? label)
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        using var directory = new TempDirectory();
        var series = new TvSeries { Name = "Show" };
        db.Add(series); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaImportService(db);
        var request = new DirectMediaImportRequest
        {
            ExistingCollectionId = series.Id, ParentIndexNumber = 0, IndexNumber = number,
            EpisodeNumberText = label, EpisodeType = "ova", AirsAfterSeasonNumber = 1, AirsAfterEpisodeNumber = 12,
            Probe = new() { Media = new() { Kind = MediaItemKind.TvEpisode, Name = "Special" },
                File = new() { Path = directory.GetPath("first.mkv"), Extension = ".mkv" } }
        };
        var result = await service.CommitPreparedAsync(request);
        Assert.Equal(DirectMediaImportCommitStatus.Imported, result.Status);
        var second = await service.CommitPreparedAsync(request with { Probe = new()
        { Media = request.Probe.Media, File = new() { Path = directory.GetPath("second.mkv"), Extension = ".mkv" } } });
        Assert.Equal(DirectMediaImportCommitStatus.Imported, second.Status);
        Assert.Single(await db.TvSeasons.ToArrayAsync());
        var saved = await db.TvEpisodes.AsNoTracking().SingleAsync(item => item.Id == result.MediaItemId);
        Assert.Equal(number, saved.IndexNumber); Assert.Equal(label, saved.EpisodeNumberText);
        Assert.Equal("ova", saved.EpisodeType); Assert.Equal(12, saved.AirsAfterEpisodeNumber);
    }

    [Fact]
    public async Task Anchored_specials_sort_between_regular_episodes_across_single_item_pages()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var series = new TvSeries { Name = "Show" };
        var normal = new TvSeason { Name = "Season 1", IndexNumber = 1, Membership = MediaMembership.ForParent(series) };
        var specials = new TvSeason { Name = "Specials", IndexNumber = 0, Membership = MediaMembership.ForParent(series) };
        TvEpisode Regular(int n) => new() { Name = $"Episode {n}", IndexNumber = n, ParentIndexNumber = 1, Membership = MediaMembership.ForParent(normal) };
        TvEpisode Special(string label, int? before = null, int? after = null) => new()
        {
            Name = label, EpisodeNumberText = label, EpisodeType = "special", ParentIndexNumber = 0,
            Membership = MediaMembership.ForParent(specials),
            AirsBeforeSeasonNumber = before is null ? null : 1, AirsBeforeEpisodeNumber = before,
            AirsAfterSeasonNumber = after is null ? null : 1, AirsAfterEpisodeNumber = after
        };
        var e12 = Regular(12); var e13 = Regular(13);
        var before = Special("SP1", before: 12); var middle = Special("12.5", after: 12);
        var middle2 = Special("12.75", after: 12); var after = Special("OAD1", after: 13);
        var prologue = Special("Prologue"); prologue.AirsBeforeSeasonNumber = 1;
        var epilogue = Special("Epilogue"); epilogue.AirsAfterSeasonNumber = 1;
        db.AddRange(epilogue, after, middle2, e13, before, e12, middle, prologue);
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Guid[] expected = [prologue.Id, before.Id, e12.Id, middle.Id, middle2.Id, e13.Id, after.Id, epilogue.Id];
        var service = new MediaCollectionService(db);
        var full = await service.GetItemsAsync(new() { CollectionId = series.Id });
        Assert.Equal(expected, full.Items.Select(item => item.Id));
        Assert.Equal("12.5", full.Items.Single(item => item.Id == middle.Id).EpisodeNumberText);
        string? cursor = null; var actual = new List<Guid>();
        do
        {
            var page = await service.GetItemsAsync(new() { CollectionId = series.Id, Take = 1, Cursor = cursor });
            actual.Add(Assert.Single(page.Items).Id); cursor = page.NextCursor;
        } while (cursor is not null);
        Assert.Equal(expected, actual);
        Assert.Equal(new[] { e12.Id, e13.Id }, (await service.GetItemsAsync(new() { CollectionId = normal.Id })).Items.Select(item => item.Id));
    }

    [Fact]
    public async Task Single_season_order_uses_membership_even_when_denormalized_parent_number_is_missing()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var series = new TvSeries { Name = "Show" };
        var season = new TvSeason { Name = "Season 1", IndexNumber = 1, Membership = MediaMembership.ForParent(series) };
        var one = new TvEpisode { Name = "One", IndexNumber = 1, Membership = MediaMembership.ForParent(season) };
        var two = new TvEpisode { Name = "Two", IndexNumber = 2, ParentIndexNumber = 1, Membership = MediaMembership.ForParent(season) };
        var middle = new TvEpisode { Name = "1.5", EpisodeNumberText = "1.5", AirsAfterSeasonNumber = 1,
            AirsAfterEpisodeNumber = 1, Membership = MediaMembership.ForParent(season) };
        db.AddRange(two, middle, one); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var result = await new MediaCollectionService(db).GetItemsAsync(new() { CollectionId = season.Id });
        Assert.Equal(new[] { one.Id, middle.Id, two.Id }, result.Items.Select(item => item.Id));
    }

    [Theory]
    [InlineData("AirsBeforeEpisodeNumber = 2")]
    [InlineData("AirsAfterSeasonNumber = -1")]
    [InlineData("AirsBeforeSeasonNumber = 1, AirsAfterSeasonNumber = 2")]
    [InlineData("EpisodeType = 'invalid'")]
    [InlineData("EpisodeNumberText = ' '")]
    [InlineData("IndexNumber = -1")]
    [InlineData("IndexNumber = 1.5")]
    [InlineData("AirsAfterSeasonNumber = 2147483648")]
    public async Task Raw_sql_cannot_bypass_numbering_constraints(string assignment)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var item = new TvEpisode { Name = "Special", IndexNumber = 0, ParentIndexNumber = 0 };
        db.Add(item); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        // Every assignment is a constant from the theory, never user input.
        var error = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(
            $"UPDATE MediaItems SET {assignment} WHERE ItemKind = 104"));
        Assert.Contains("Invalid episode numbering", error.Message);
    }

    [Fact]
    public async Task Metadata_fields_round_trip_respect_locks_and_can_be_cleared_atomically()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var episode = new TvEpisode { Name = "Special", IndexNumber = 0, ParentIndexNumber = 0 };
        db.Add(episode); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var store = new MetadataStore(db);
        var original = (await store.GetItemSnapshotAsync(episode.Id))!;
        await store.ApplyItemMetadataAsync(new()
        {
            ItemId = episode.Id, ExpectedRevision = original.Revision,
            EpisodeNumberText = MetadataValue<string?>.From("12.5"), EpisodeType = MetadataValue<string?>.From("recap"),
            AirsAfterSeasonNumber = MetadataValue<int?>.From(1), AirsAfterEpisodeNumber = MetadataValue<int?>.From(12),
            FieldsToLock = [MetadataField.EpisodeNumberText]
        });
        var saved = (await store.GetItemSnapshotAsync(episode.Id))!;
        Assert.Equal("12.5", saved.EpisodeNumberText); Assert.Equal("recap", saved.EpisodeType);
        Assert.Equal(12, saved.AirsAfterEpisodeNumber); Assert.True(saved.Revision > original.Revision);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ApplyItemMetadataAsync(new()
        { ItemId = episode.Id, ExpectedRevision = saved.Revision, EpisodeNumberText = MetadataValue<string?>.From("SP2") }));
        await store.ApplyItemMetadataAsync(new()
        {
            ItemId = episode.Id, ExpectedRevision = saved.Revision,
            AirsAfterSeasonNumber = MetadataValue<int?>.From(null), AirsAfterEpisodeNumber = MetadataValue<int?>.From(null),
            EpisodeNumberText = MetadataValue<string?>.From(null), FieldsToUnlock = [MetadataField.EpisodeNumberText]
        });
        var cleared = (await store.GetItemSnapshotAsync(episode.Id))!;
        Assert.Null(cleared.EpisodeNumberText); Assert.Null(cleared.AirsAfterSeasonNumber); Assert.Null(cleared.AirsAfterEpisodeNumber);
        Assert.Equal("recap", cleared.EpisodeType);
    }

    [Fact]
    public async Task Reclassification_and_undo_restore_all_episode_numbering_fields()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var episode = new TvEpisode
        {
            Name = "Recap", IndexNumber = 1, ParentIndexNumber = 0,
            EpisodeNumberText = "12.5", EpisodeType = "recap", AirsAfterSeasonNumber = 1, AirsAfterEpisodeNumber = 12
        }.WithMediaFile(@"C:\shows\recap.mkv");
        db.Add(episode); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        var input = Assert.Single((await service.GetSuggestionInputsAsync(new() { ItemIds = [episode.Id] })).Items);
        var request = new MediaOrganizationPreviewRequest
        {
            Assignments = [new() { ItemId = episode.Id, ExpectedRevision = input.Revision, TargetKind = MediaItemKind.Movie }]
        };
        var preview = await service.PreviewAsync(request);
        Assert.Equal(1, preview.ValidCount);
        var result = await service.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken });
        Assert.Equal(1, result.CommittedCount);
        Assert.True(await db.Movies.AnyAsync(item => item.Id == episode.Id));
        var undo = await service.UndoPreparedAsync(new() { OperationId = result.OperationId!.Value });
        Assert.Equal(1, undo.CommittedCount);
        var restored = await db.TvEpisodes.AsNoTracking().SingleAsync(item => item.Id == episode.Id);
        Assert.Equal("12.5", restored.EpisodeNumberText); Assert.Equal("recap", restored.EpisodeType);
        Assert.Equal(1, restored.AirsAfterSeasonNumber); Assert.Equal(12, restored.AirsAfterEpisodeNumber);
        Assert.Equal(1, restored.IndexNumber); Assert.Equal(0, restored.ParentIndexNumber);
    }

    [Fact]
    public async Task Schema_verification_rejects_invalid_rows_even_when_triggers_have_been_restored()
    {
        using var directory = new TempDirectory(); var path = directory.GetPath("invalid-episode.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        db.Add(new TvEpisode { Name = "Special" }); await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER EpisodeNumbering_1; UPDATE MediaItems SET EpisodeType='invalid' WHERE ItemKind=104;");
        // Reinstall precisely the expected trigger; checking its definition alone is insufficient.
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER EpisodeNumbering_0;");
        await db.Database.ExecuteSqlRawAsync(SqliteEpisodeNumberingConstraints.CreateSql);
        var verification = await SqliteTestDatabase.VerifySchemaAsync(path);
        Assert.False(verification.IsValid);
        Assert.Contains("Invalid episode numbering values", verification.InvalidDefinitions);
    }
}
