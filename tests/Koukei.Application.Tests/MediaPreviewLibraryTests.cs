using Microsoft.EntityFrameworkCore;
using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Local;
using Koukei.Metadata.Matching;
using Koukei.Metadata.Merging;
using Koukei.Metadata.Providers;
using Koukei.Application.Workspaces;

using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

/// <summary>
/// The add window's preview library: analysed media is written to a separate database, edited there with the
/// library's own services, and only reaches the library when it is added.
/// </summary>
public sealed class MediaPreviewLibraryTests
{
    /// <summary>The library's services without online providers, as the add window builds them for each database.</summary>
    internal static ServiceProvider CreateServices(string directory)
    {
        var services = new ServiceCollection().AddKoukeiApplication(ApplicationOptions.ForDirectory(directory));
        services.AddSingleton<MetadataProviderRegistry>();
        services.AddSingleton<MetadataCandidateScorer>();
        services.AddSingleton<MetadataMergePlanner>();
        services.AddSingleton<IMetadataCredentialProvider, NoCredentials>();
        services.AddSingleton<LocalImageDiscovery>();
        services.AddSingleton(_ => new HttpClient());
        services.AddSingleton<IMetadataImageStore>(provider => new MetadataImageStore(provider.GetRequiredService<HttpClient>(), Path.Combine(directory, "Images")));
        services.AddSingleton<NfoMetadataWriter>();
        return services.BuildServiceProvider();
    }

    private sealed class NoCredentials : IMetadataCredentialProvider
    {
        public ValueTask<string?> GetCredentialAsync(string providerKey, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<string?>(null);
    }

    private static MediaImportCommitRequest Episode(string path, string title, int episode, Guid? existingSeries = null, Guid? newSeries = null) => new()
    {
        DetectedKind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.TvEpisode, Title = title,
        ExistingCollectionId = existingSeries, NewCollectionDraftId = newSeries, CollectionName = "Show",
        ParentIndexNumber = 1, IndexNumber = episode,
        File = new MediaFileProbeResult { Path = path, Duration = TimeSpan.FromMinutes(20) }
    };

    private static async Task<MediaImportCommitResult> CreateAsync(IServiceProvider services, MediaImportCommitRequest request, CancellationToken token)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>().CreateMediaAsync(
            await MediaImportConfirmation.ConfirmAsync(scope.ServiceProvider.GetRequiredService<IMediaImportBus>(), request, token), token);
    }

    /// <summary>Writes a request to the preview the way the add window does: prepare, create, record.</summary>
    private static async Task<Guid> WriteAsync(MediaPreviewLibrary preview, MediaImportCommitRequest request, CancellationToken token)
    {
        var prepared = await preview.PrepareAsync(request, token);
        Assert.NotNull(prepared);
        var result = await CreateAsync(preview.Services, prepared, token);
        Assert.True(result.Status == MediaImportCommitStatus.Imported, $"{result.ErrorCode}: {result.ErrorMessage}");
        await preview.RecordAsync(request, result, token);
        return result.MediaItemId!.Value;
    }

    [Fact]
    public async Task DurableReceiptRecoversCommitBeforePreviewCheckpointWithoutReplayingIt()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("receipt-recovery");
        await using var library = CreateServices(Path.Combine(temp.Path, "library"));
        using (var scope = library.CreateScope()) await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var path = Path.Combine(temp.Path, "movie.mkv"); await File.WriteAllBytesAsync(path, [0], token);
        var directory = Path.Combine(temp.Path, "preview");
        string checkpoint; Guid added;
        await using (var preview = await MediaPreviewLibrary.OpenAsync(directory, library, CreateServices, token)) {
            await WriteAsync(preview, new() { DetectedKind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.Movie,
                Title = "Movie", File = new() { Path = path } }, token);
            checkpoint = await File.ReadAllTextAsync(Path.Combine(directory, "preview.json"), token);
            added = Assert.Single((await preview.CommitAsync(null, null, token)).AddedItemIds);
        }
        // Simulate the older preview checkpoint surviving after the formal transaction committed.
        await File.WriteAllTextAsync(Path.Combine(directory, "preview.json"), checkpoint, token);
        await using var recovered = await MediaPreviewLibrary.OpenAsync(directory, library, CreateServices, token);
        Assert.False(recovered.HasItems);
        Assert.Equal(added, Assert.Single(recovered.AddedItemIds));
        Assert.Empty((await recovered.CommitAsync(null, null, token)).AddedItemIds);
        using var formal = library.CreateScope();
        Assert.Single((await formal.ServiceProvider.GetRequiredService<IMediaFileBus>().GetPlaybackItemsByPathsAsync([path], token)));
    }

    [Fact]
    public async Task StaleGroupingRevisionRejectsMetadataBeforeSaving()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("management-transaction");
        await using var library = CreateServices(temp.Path);
        using (var init = library.CreateScope()) await init.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var path = Path.Combine(temp.Path, "movie.mkv"); await File.WriteAllBytesAsync(path, [0], token);
        var result = await CreateAsync(library, new() { DetectedKind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.Movie,
            Title = "Original", File = new() { Path = path } }, token);
        using (var scope = library.CreateScope()) {
            var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
            var editor = (await metadata.GetItemEditorAsync(result.MediaItemId!.Value, token))!;
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IMediaManagementService>().SaveAsync(
                new() { Item = editor with { Name = "Changed" }, ChangedFields = new HashSet<MetadataField> { MetadataField.Name } },
                new() { Assignments = [new() { ItemId = editor.ItemId, ExpectedRevision = "stale", TargetCategory = MediaLibraryCategory.TvEpisode }] }, token));
        }
        using var read = library.CreateScope();
        Assert.Equal("Original", (await read.ServiceProvider.GetRequiredService<IMetadataScraperBus>().GetItemEditorAsync(result.MediaItemId!.Value, token))!.Name);
    }

    [Fact]
    public async Task GroupingWriteFailureRollsBackMetadataAndAllowsRetryWithoutPublishing()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("management-rollback");
        await using var library = CreateServices(temp.Path);
        using (var init = library.CreateScope()) await init.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var path = Path.Combine(temp.Path, "movie.mkv"); await File.WriteAllBytesAsync(path, [0], token);
        var imported = await CreateAsync(library, new() { DetectedKind = MediaLibraryItemKind.Video,
            Category = MediaLibraryCategory.Movie, Title = "Original", File = new() { Path = path } }, token);
        var id = imported.MediaItemId!.Value;
        var changes = library.GetRequiredService<MediaContentChangeNotifier>();
        var revision = changes.Revision;
        var notifications = 0;
        changes.Changed += (_, _) => notifications++;
        string itemRevision;
        MetadataEditRequest edit;
        MediaOrganizationPreviewRequest grouping;
        using (var scope = library.CreateScope()) {
            var organization = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
            var item = (await organization.GetItemAsync(id, token))!;
            itemRevision = item.Revision;
            var editor = (await scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>().GetItemEditorAsync(id, token))!;
            edit = new() { Item = editor with { Name = "Changed" }, ChangedFields = new HashSet<MetadataField> { MetadataField.Name } };
            grouping = new() { Assignments = [new() { ItemId = id, ExpectedRevision = item.Revision,
                TargetCategory = MediaLibraryCategory.Movie, Resolution = MediaOrganizationResolutionKind.KeepIndependent }] };
            Assert.All((await organization.PreviewAsync(grouping, token)).Items, item => Assert.True(item.IsValid));
            var db = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_management BEFORE INSERT ON MediaOrganizationOperations BEGIN SELECT RAISE(ABORT, 'management rollback fixture'); END", token);
            var failure = await Assert.ThrowsAsync<DbUpdateException>(() => scope.ServiceProvider.GetRequiredService<IMediaManagementService>().SaveAsync(edit, grouping, token));
            Assert.Contains("management rollback fixture", failure.ToString());
        }
        using (var scope = library.CreateScope()) {
            Assert.Equal("Original", (await scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>().GetItemEditorAsync(id, token))!.Name);
            Assert.Equal(itemRevision, (await scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>().GetItemAsync(id, token))!.Revision);
            var db = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
            Assert.Empty(await db.MediaOrganizationOperations.ToListAsync(token));
            Assert.Equal(revision, changes.Revision);
            Assert.Equal(0, notifications);
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_management", token);
        }
        using (var scope = library.CreateScope()) {
            var saved = await scope.ServiceProvider.GetRequiredService<IMediaManagementService>().SaveAsync(edit, grouping, token);
            Assert.Equal("Changed", saved.Metadata.Name);
            Assert.Equal(1, saved.Organization!.CommittedCount);
        }
        using (var scope = library.CreateScope()) {
            Assert.Equal("Changed", (await scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>().GetItemEditorAsync(id, token))!.Name);
            Assert.Single(await scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>().MediaOrganizationOperations.ToListAsync(token));
        }
        Assert.Equal(revision + 1, changes.Revision);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task Preview_edits_reach_the_library_only_when_added()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("preview-library");
        await using var library = CreateServices(Path.Combine(temp.Path, "library"));
        await using (var scope = library.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var firstPath = Path.Combine(temp.Path, "Show S01E01.mkv");
        var secondPath = Path.Combine(temp.Path, "Show S01E02.mkv");
        await File.WriteAllBytesAsync(firstPath, [0], token);
        await File.WriteAllBytesAsync(secondPath, [0], token);
        var series = Guid.NewGuid();
        var seeded = await CreateAsync(library, Episode(firstPath, "Episode 1", 1, newSeries: series), token);
        Assert.True(seeded.Status == MediaImportCommitStatus.Imported, $"{seeded.ErrorCode}: {seeded.ErrorMessage}");

        var directory = Path.Combine(temp.Path, "preview");
        Guid previewId;
        await using (var preview = await MediaPreviewLibrary.OpenAsync(directory, library, CreateServices, token))
        {
            // A real series is mirrored under its own ID, so the commit can find it again.
            var prepared = await preview.PrepareAsync(Episode(secondPath, "Episode 2", 2, existingSeries: series), token);
            Assert.Null(prepared!.ExistingCollectionId);
            Assert.Equal(series, prepared.NewCollectionDraftId);
            previewId = await WriteAsync(preview, Episode(secondPath, "Episode 2", 2, existingSeries: series), token);

            await using var scope = preview.Services.CreateAsyncScope();
            var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
            var editor = (await metadata.GetItemEditorAsync(previewId, token))!;
            await metadata.SaveItemEditorAsync(new MetadataEditRequest
            {
                Item = editor with { Name = "Pilot", Overview = "Edited in the preview" },
                ChangedFields = new HashSet<MetadataField> { MetadataField.Name, MetadataField.Overview }
            }, token);
        }

        // Nothing reached the library yet.
        await using (var scope = library.CreateAsyncScope())
            Assert.Null(await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().GetByPathAsync(secondPath, cancellationToken: token));

        // The preview survives closing the window: reopening finds the same items and original requests.
        await using (var preview = await MediaPreviewLibrary.OpenAsync(directory, library, CreateServices, token))
        {
            Assert.Equal(1, preview.Count);
            var result = await preview.CommitAsync(null, null, token);
            Assert.Empty(result.FailedPreviewIds);
            Assert.Empty(result.Warnings);
            var added = Assert.Single(result.AddedItemIds);
            Assert.Equal([added], result.NewItemIds);
            Assert.Equal(0, preview.Count);

            await using var scope = library.CreateAsyncScope();
            var detail = (await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(added, token))!;
            Assert.Equal("Pilot", detail.Name);
            Assert.Equal("Edited in the preview", detail.Overview);
            Assert.Equal(MediaLibraryCategory.TvEpisode, detail.Category);
            Assert.Equal(2, detail.IndexNumber);
            Assert.Equal("Show", detail.SeriesName);
            var members = await scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>().GetAsync(series, token);
            Assert.Equal(2, members!.ItemCount);

            await using var previewScope = preview.Services.CreateAsyncScope();
            Assert.Null(await previewScope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(previewId, token));
        }
        Assert.True(File.Exists(secondPath));
    }

    [Fact]
    public async Task Album_tracks_keep_their_album_and_its_local_credits()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("preview-album");
        await using var library = CreateServices(Path.Combine(temp.Path, "library"));
        await using (var scope = library.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var media = Path.Combine(temp.Path, "media");
        Directory.CreateDirectory(media);
        await File.WriteAllTextAsync(Path.Combine(media, "album.nfo"),
            "<album><title>Local album</title><albumartist>Ensemble</albumartist><year>1999</year></album>", token);
        var album = Guid.NewGuid();
        MediaImportCommitRequest Track(int number)
        {
            var path = Path.Combine(media, $"{number}.flac");
            File.WriteAllBytes(path, [0]);
            return new()
            {
                DetectedKind = MediaLibraryItemKind.Audio, Category = MediaLibraryCategory.Music, Title = $"Song {number}",
                NewAlbumDraftId = album, NewAlbumName = "Local album", NewAlbumArtist = "Ensemble", NewAlbumYear = 1999,
                ParentIndexNumber = 2, IndexNumber = number, ProductionYear = 2001,
                File = new MediaFileProbeResult { Path = path, Duration = TimeSpan.FromMinutes(3) }
            };
        }
        await using var preview = await MediaPreviewLibrary.OpenAsync(Path.Combine(temp.Path, "preview"), library, CreateServices, token);
        await WriteAsync(preview, Track(1), token);
        await WriteAsync(preview, Track(2), token);

        var result = await preview.CommitAsync(null, null, token);
        Assert.Empty(result.Warnings);
        Assert.Equal(2, result.AddedItemIds.Count);
        await using var check = library.CreateAsyncScope();
        var detail = await check.ServiceProvider.GetRequiredService<IMediaCollectionBus>().GetAsync(album, token);
        Assert.NotNull(detail);
        Assert.Equal("Local album", detail.Name);
        Assert.Equal(1999, detail.ProductionYear);
        Assert.Equal(2, detail.ItemCount);
        foreach (var id in result.AddedItemIds)
        {
            var track = (await check.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(id, token))!;
            Assert.Equal(2, track.ParentIndexNumber);
            Assert.Equal(2001, track.ProductionYear);
        }
        var db = check.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
        Assert.Equal([1, 2], db.MusicTracks.Where(track => result.AddedItemIds.Contains(track.Id)).Select(track => track.TrackNumber).AsEnumerable().Order().ToArray());
        var people = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
            db.MusicAlbums.Where(value => value.Id == album).SelectMany(value => value.RelatedPeople).Select(link => link.Person.Name), token);
        Assert.Equal(["Ensemble"], people);
    }

    [Fact]
    public async Task Items_split_or_merged_in_the_preview_are_added_as_they_are_now()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("preview-split");
        await using var library = CreateServices(Path.Combine(temp.Path, "library"));
        await using (var scope = library.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        MediaImportCommitRequest Clip(string name)
        {
            var path = Path.Combine(temp.Path, name + ".mkv");
            File.WriteAllBytes(path, [0]);
            return new() { DetectedKind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.OtherVideo, Title = name, File = new() { Path = path } };
        }
        await using var preview = await MediaPreviewLibrary.OpenAsync(Path.Combine(temp.Path, "preview"), library, CreateServices, token);
        var first = await WriteAsync(preview, Clip("Clip"), token);
        var second = await WriteAsync(preview, Clip("Clip 4K"), token);
        var third = await WriteAsync(preview, Clip("Clip HDR"), token);

        // In the preview: merge both other clips into the first, then split the 4K one off again as a new item.
        await using (var scope = preview.Services.CreateAsyncScope())
        {
            var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            var items = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
            async Task Merge(Guid source)
            {
                var target = (await items.GetDetailAsync(first, token))!;
                var from = (await items.GetDetailAsync(source, token))!;
                await files.MergeVersionsAsync(first, target.Revision, source, from.Revision, token);
                var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [source] };
                await lifecycle.DeleteAsync(request, (await lifecycle.PreviewDeleteAsync(request, token)).Token, token);
            }
            await Merge(second);
            await Merge(third);
            var merged = (await items.GetDetailAsync(first, token))!;
            var version = merged.Files.Single(file => file.Path.EndsWith("Clip 4K.mkv", StringComparison.Ordinal)).VersionId!.Value;
            await files.SplitVersionAsync(first, version, merged.Revision, token);
        }
        await preview.SyncItemsAsync(token);
        Assert.Equal(2, preview.Count);

        var result = await preview.CommitAsync(null, null, token);
        Assert.True(result.Warnings.Count == 0, string.Join(" | ", result.Warnings));
        Assert.Equal(2, result.AddedItemIds.Count);
        Assert.Equal(0, preview.Count);
        await using var check = library.CreateAsyncScope();
        var details = new List<MediaItemDetail>();
        foreach (var id in result.AddedItemIds)
            details.Add((await check.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(id, token))!);
        Assert.Contains(details, item => item.Name == "Clip" && item.Files.Count(file => file.Role == MediaFileRole.Playable) == 2);
        Assert.Contains(details, item => item.Name == "Clip 4K" && item.Files.Count(file => file.Role == MediaFileRole.Playable) == 1);
    }

    [Fact]
    public async Task Versions_of_library_media_go_with_the_last_items_added()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("preview-direct");
        await using var library = CreateServices(Path.Combine(temp.Path, "library"));
        await using (var scope = library.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        MediaImportCommitRequest Movie(string name)
        {
            var path = Path.Combine(temp.Path, name + ".mkv");
            File.WriteAllBytes(path, [0]);
            return new() { DetectedKind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.Movie, Title = name, File = new() { Path = path } };
        }
        var existing = (await CreateAsync(library, Movie("Film"), token)).MediaItemId!.Value;
        await using var preview = await MediaPreviewLibrary.OpenAsync(Path.Combine(temp.Path, "preview"), library, CreateServices, token);
        var one = await WriteAsync(preview, Movie("One"), token);
        var two = await WriteAsync(preview, Movie("Two"), token);
        Assert.Null(await preview.PrepareAsync(Movie("Film 4K") with
        {
            DuplicateResolution = MediaImportDuplicateResolution.AttachAsVersion, ExistingMediaItemId = existing
        }, token));

        await preview.CommitAsync([one], null, token);
        Assert.Equal(1, preview.PendingVersionCount);
        var last = await preview.CommitAsync([two], null, token);
        Assert.True(preview.PendingVersionCount == 0, string.Join(" | ", last.Warnings));
        await using var check = library.CreateAsyncScope();
        var film = (await check.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(existing, token))!;
        Assert.Equal(2, film.Files.Count(file => file.Role == MediaFileRole.Playable));
    }

    [Fact]
    public async Task SeriesAndSeasonMetadataSurviveCommitAndUnchangedImportCanBeUndone()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("preview-season");
        await using var library = CreateServices(Path.Combine(temp.Path, "library"));
        await using (var scope = library.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var path = Path.Combine(temp.Path, "Season S01E01.mkv");
        await File.WriteAllBytesAsync(path, [0], token);
        await using var preview = await MediaPreviewLibrary.OpenAsync(Path.Combine(temp.Path, "preview"), library, CreateServices, token);
        var seriesId = Guid.NewGuid();
        var id = await WriteAsync(preview, Episode(path, "Pilot", 1, newSeries: seriesId), token);
        await using (var scope = preview.Services.CreateAsyncScope()) {
            var detail = (await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(id, token))!;
            var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
            var seriesEditor = (await metadata.GetItemEditorAsync(seriesId, token))!;
            await metadata.SaveItemEditorAsync(new MetadataEditRequest { Item = seriesEditor with { Overview = "Written in the preview" }, ChangedFields = new HashSet<MetadataField> { MetadataField.Overview } }, token);
            var editor = (await metadata.GetItemEditorAsync(detail.SeasonId!.Value, token))!;
            await metadata.SaveItemEditorAsync(new MetadataEditRequest { Item = editor with { Overview = "Season notes" }, ChangedFields = new HashSet<MetadataField> { MetadataField.Overview } }, token);
        }
        var result = await preview.CommitAsync(null, null, token);
        Assert.Empty(result.Warnings);
        var added = Assert.Single(result.AddedItemIds);
        await using (var scope = library.CreateAsyncScope()) {
            var detail = (await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(added, token))!;
            var editor = (await scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>().GetItemEditorAsync(detail.SeasonId!.Value, token))!;
            Assert.Equal("Season notes", editor.Overview);
            var series = await scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>().GetAsync(seriesId, token);
            Assert.Equal("Written in the preview", series!.Overview);
        }
        Assert.Equal(1, await preview.UndoAsync([added], token));
        Assert.Equal(1, preview.Count);
        Assert.True(File.Exists(path));
        await using var check = library.CreateAsyncScope();
        Assert.Null(await check.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(added, token));
    }

    [Fact]
    public async Task Undo_preserves_an_item_edited_after_the_import()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("preview-undo");
        await using var library = CreateServices(Path.Combine(temp.Path, "library"));
        await using (var scope = library.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var path = Path.Combine(temp.Path, "Fresh S01E01.mkv");
        await File.WriteAllBytesAsync(path, [0], token);
        var series = Guid.NewGuid();
        await using var preview = await MediaPreviewLibrary.OpenAsync(Path.Combine(temp.Path, "preview"), library, CreateServices, token);
        await WriteAsync(preview, Episode(path, "Pilot", 1, newSeries: series) with { CollectionName = "Fresh show" }, token);

        var result = await preview.CommitAsync(null, null, token);
        var added = Assert.Single(result.AddedItemIds);
        await using (var scope = library.CreateAsyncScope())
        {
            var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
            var editor = (await metadata.GetItemEditorAsync(added, token))!;
            await metadata.SaveItemEditorAsync(new MetadataEditRequest
            {
                Item = editor with { Overview = "Edited after adding" },
                ChangedFields = new HashSet<MetadataField> { MetadataField.Overview }
            }, token);
        }
        Assert.Equal(0, preview.Count);

        Assert.Equal(0, await preview.UndoAsync([added], token));
        Assert.Equal(0, preview.Count);
        await using var check = library.CreateAsyncScope();
        var preserved = await check.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(added, token);
        Assert.NotNull(preserved);
        Assert.Equal("Edited after adding", preserved.Overview);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Episodes_without_a_series_wait_ungrouped_and_are_flagged()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("preview-incomplete");
        await using var library = CreateServices(Path.Combine(temp.Path, "library"));
        await using (var scope = library.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var path = Path.Combine(temp.Path, "unknown.mkv");
        await File.WriteAllBytesAsync(path, [0], token);
        var directory = Path.Combine(temp.Path, "preview");
        var preview = await MediaPreviewLibrary.OpenAsync(directory, library, CreateServices, token);

        var request = Episode(path, "Unknown", 1) with { CollectionName = null, ParentIndexNumber = null };
        var prepared = await preview.PrepareAsync(request, token);
        Assert.Equal(MediaLibraryCategory.OtherVideo, prepared!.Category);
        var id = await WriteAsync(preview, request, token);
        Assert.NotNull(preview.MissingInformation(id, MediaLibraryCategory.OtherVideo, (_, fallback) => fallback));
        // Once it is given a category of its own here, it no longer needs information.
        Assert.Null(preview.MissingInformation(id, MediaLibraryCategory.Movie, (_, fallback) => fallback));

        // Discarding removes the preview but never the media files.
        await preview.DiscardAsync();
        Assert.False(Directory.Exists(directory));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Files_already_in_the_library_are_not_written_to_the_preview()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("preview-existing");
        await using var library = CreateServices(Path.Combine(temp.Path, "library"));
        await using (var scope = library.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        await using var preview = await MediaPreviewLibrary.OpenAsync(Path.Combine(temp.Path, "preview"), library, CreateServices, token);
        var probe = new MediaFileProbeResult { Path = Path.Combine(temp.Path, "a.mkv") };
        var reuse = new MediaImportCommitRequest
        {
            DetectedKind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.Movie, Title = "A", File = probe,
            DuplicateResolution = MediaImportDuplicateResolution.UseExisting, ExistingMediaItemId = Guid.NewGuid()
        };
        Assert.Null(await preview.PrepareAsync(reuse, token));
        // A new version of a library item waits for the commit and is written as it is.
        var version = reuse with { DuplicateResolution = MediaImportDuplicateResolution.AttachAsVersion };
        Assert.Null(await preview.PrepareAsync(version, token));
        Assert.Equal(2, preview.PendingVersionCount);
        Assert.False(preview.HasItems);
    }
}
