using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class PrimaryMediaClassificationTests
{
    private static GenericMediaEntry Entry(string? category = null, string? form = null) => new()
    {
        Name = "One work", PrimaryCategory = category, ContentForm = form,
        PrimaryCategoryOrigin = category is null ? null : PrimaryCategoryOrigin.User
    };

    private static MediaVersion Version(MediaType medium, bool preferred = false)
    {
        var file = new MediaFile { Path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + (medium == MediaType.Audio ? ".flac" : ".mkv")), FileName = "edition", Availability = MediaFileAvailability.Unmanaged };
        return new() { MediaClass = medium, IsDefault = preferred, Parts = [new() { File = file, FileId = file.Id }] };
    }

    [Theory]
    [InlineData("film_tv")]
    [InlineData("sports")]
    [InlineData("performances")]
    [InlineData("music")]
    [InlineData("radio_podcasts")]
    [InlineData("voice_sound")]
    [InlineData("general")]
    public async Task Classification_is_independent_of_medium_and_preserves_work_and_versions(string category)
    {
        await using var db = await TestDatabase.CreateFromTemplateAsync();
        var item = Entry(); item.Versions = [Version(MediaType.Audio, true), Version(MediaType.Video)];
        db.Context.UserMediaStates.Add(new() { Item = item, IsFavorite = true, PlayCount = 7, LastPlayedAt = DateTimeOffset.UtcNow });
        var playlist = new Playlist { Name = "Preserved list", Items = [new() { Item = item }] };
        db.Context.Add(playlist); await db.Context.SaveChangesAsync();
        var ids = item.Versions.Select(v => v.Id).Order().ToArray();
        var revision = item.Revision;
        await new MediaLibraryService(db.Context).AssignPrimaryCategoriesAsync([new(item.Id, category)], new Dictionary<Guid, long> { [item.Id] = revision });
        var saved = await db.Context.MediaItems.SingleAsync(i => i.Id == item.Id);
        Assert.Equal(category, saved.PrimaryCategory); Assert.Equal(PrimaryCategoryOrigin.User, saved.PrimaryCategoryOrigin);
        Assert.Equal("One work", saved.Name); Assert.Equal(ids, saved.Versions.Select(v => v.Id).Order());
        Assert.Equal(2, await db.Context.MediaFiles.CountAsync());
        var state = await db.Context.UserMediaStates.SingleAsync();
        Assert.True(state.IsFavorite); Assert.Equal(7, state.PlayCount); Assert.NotNull(state.LastPlayedAt);
        Assert.Equal(playlist.Id, (await db.Context.PlaylistItems.SingleAsync()).PlaylistId);
    }

    [Fact]
    public async Task Audio_video_filters_deduplicate_work_and_project_the_matching_version()
    {
        await using var db = await TestDatabase.CreateFromTemplateAsync();
        var item = Entry("radio_podcasts", "podcast_episode");
        var audio = Version(MediaType.Audio, true); var video = Version(MediaType.Video);
        item.Versions = [audio, video]; db.Context.Add(item); await db.Context.SaveChangesAsync();
        var library = new MediaLibraryService(db.Context);
        foreach (var medium in new[] { MediaType.Audio, MediaType.Video })
        {
            var query = new MediaLibraryQuery { PrimaryCategory = "radio_podcasts", MediaClass = medium };
            var page = await library.SearchAsync(query);
            Assert.Equal(1, page.TotalCount); Assert.Equal(medium, Assert.Single(page.Items).MediaClass);
            var playback = Assert.Single(await library.GetPlaybackItemsAsync(query));
            Assert.Equal(medium, playback.MediaClass);
            Assert.Equal(medium == MediaType.Audio ? audio.Id : video.Id, playback.VersionId);
        }
        Assert.Single((await library.SearchAsync(new() { PrimaryCategory = "radio_podcasts" })).Items);
    }

    [Fact]
    public async Task General_is_explicit_and_pending_is_separate()
    {
        await using var db = await TestDatabase.CreateFromTemplateAsync();
        var pending = Entry(); pending.Versions.Add(Version(MediaType.Video, true));
        var general = Entry("general"); general.Versions.Add(Version(MediaType.Audio, true));
        db.Context.AddRange(pending, general); await db.Context.SaveChangesAsync();
        var library = new MediaLibraryService(db.Context);
        Assert.Equal(pending.Id, Assert.Single((await library.SearchAsync(new() { OnlyUnclassified = true })).Items).Id);
        Assert.Equal(general.Id, Assert.Single((await library.SearchAsync(new() { PrimaryCategory = "general" })).Items).Id);
    }

    [Fact]
    public async Task Stale_batch_rolls_back_earlier_classification_changes()
    {
        await using var db = await TestDatabase.CreateFromTemplateAsync();
        var first = Entry("music"); var second = Entry("sports");
        db.Context.AddRange(first, second); await db.Context.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => new MediaLibraryService(db.Context).AssignPrimaryCategoriesAsync(
            [new(first.Id, "general"), new(second.Id, "general")],
            new Dictionary<Guid, long> { [first.Id] = first.Revision, [second.Id] = second.Revision + 1 }));
        Assert.Equal("music", await db.Context.MediaItems.Where(i => i.Id == first.Id).Select(i => i.PrimaryCategory).SingleAsync());
    }

    [Fact]
    public async Task Cursor_cannot_be_reused_across_primary_categories()
    {
        await using var db = await TestDatabase.CreateFromTemplateAsync();
        db.Context.AddRange(Entry("music"), Entry("music")); await db.Context.SaveChangesAsync();
        var library = new MediaLibraryService(db.Context);
        var first = await library.SearchAsync(new() { PrimaryCategory = "music", Take = 1 });
        Assert.NotNull(first.NextCursor);
        await Assert.ThrowsAsync<ArgumentException>(() => library.SearchAsync(new() { PrimaryCategory = "sports", Cursor = first.NextCursor }));
    }

    [Fact]
    public async Task Rejecting_old_library_does_not_change_its_bytes()
    {
        var path = Path.Combine(Path.GetTempPath(), "koukei-old-" + Guid.NewGuid() + ".db");
        try
        {
            await using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                await connection.OpenAsync(); await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE OldContent (Title TEXT); INSERT INTO OldContent VALUES ('Preserve me')";
                await command.ExecuteNonQueryAsync();
            }
            var before = await File.ReadAllBytesAsync(path);
            await Assert.ThrowsAsync<DatabaseRebuildRequiredException>(() => DatabaseSchemaCompatibility.EnsureAsync(path));
            Assert.Equal(before, await File.ReadAllBytesAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Other_versions_do_not_inherit_default_version_progress()
    {
        await using var db = await TestDatabase.CreateFromTemplateAsync();
        var item = Entry("radio_podcasts", "podcast_episode");
        var audio = Version(MediaType.Audio, true); var video = Version(MediaType.Video);
        audio.UserState = new() { PartId = audio.Parts.Single().Id, PlaybackPositionTicks = TimeSpan.FromMinutes(7).Ticks };
        item.Versions = [audio, video]; db.Context.Add(item); await db.Context.SaveChangesAsync();
        var library = new MediaLibraryService(db.Context);
        Assert.Equal(TimeSpan.FromMinutes(7).Ticks, Assert.Single((await library.SearchAsync(new() { MediaClass = MediaType.Audio })).Items).PlaybackPositionTicks);
        Assert.Null(Assert.Single((await library.SearchAsync(new() { MediaClass = MediaType.Video })).Items).PlaybackPositionTicks);
    }

    [Fact]
    public async Task Independent_organization_does_not_confirm_a_pending_category()
    {
        await using var db = await TestDatabase.CreateFromTemplateAsync();
        var item = Entry(); item.Versions.Add(Version(MediaType.Audio, true));
        db.Context.Add(item);
        db.Context.MediaOrganizationResolutions.Add(new() { Item = item, Kind = MediaOrganizationResolutionKind.KeepIndependent });
        await db.Context.SaveChangesAsync();
        var page = await new MediaOrganizationService(db.Context).SearchInboxAsync(new() { OnlyUnclassified = true, IncludeAllPlayable = true });
        Assert.Equal(item.Id, Assert.Single(page.Items).ItemId);
        var summary = await new MediaOrganizationService(db.Context).GetInboxSummaryAsync(new() { OnlyUnclassified = true, IncludeAllPlayable = true });
        Assert.Equal(1, summary.FamilyCounts[MediaOrganizationFamily.Audio]);
    }
}
