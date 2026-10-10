using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class DirectImportNotificationTests
{
    [Fact]
    public async Task Direct_and_lifecycle_imports_share_one_commit_notification_and_skip_repeats_and_outer_rollbacks()
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("direct-import-notifications");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        MediaImportCommitRequest Request(string name) => new() { Title = name, DetectedKind = MediaLibraryItemKind.Video,
            Category = MediaLibraryCategory.Movie, File = new() { Path = Path.Combine(directory.Path, name + ".mkv") } };
        var first = await imports.CommitPreparedAsync(Request("Direct"), token);
        Assert.True(first.HasChanges); Assert.Equal(baseline + 1, changes.Revision);
        var repeat = await lifecycle.CreatePreparedMediaAsync(imports, Request("Direct"), token);
        Assert.False(repeat.HasChanges); Assert.Equal(MediaImportCommitStatus.Existing, repeat.Status);
        Assert.Equal(baseline + 1, changes.Revision);
        Assert.True((await lifecycle.CreatePreparedMediaAsync(imports, Request("Lifecycle"), token)).HasChanges);
        Assert.Equal(baseline + 2, changes.Revision);
        await using (var transaction = await db.Database.BeginTransactionAsync(token))
        {
            Assert.True((await lifecycle.CreatePreparedMediaAsync(imports, Request("Outer"), token)).HasChanges);
            Assert.Equal(baseline + 2, changes.Revision); await transaction.RollbackAsync(token);
        }
        Assert.Equal(2, await db.MediaItems.CountAsync(token)); Assert.Equal(2, await db.MediaFiles.CountAsync(token));
        Assert.Equal(baseline + 2, changes.Revision);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectMedia BEFORE INSERT ON MediaItems WHEN NEW.Name = 'Failure' BEGIN SELECT RAISE(ABORT, 'Injected failure'); END;", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => imports.CommitPreparedAsync(Request("Failure"), token));
        Assert.Equal(baseline + 2, changes.Revision); Assert.Equal(2, await db.MediaFiles.CountAsync(token));
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Explicit_target_without_library_rejects_missing_and_stale_revision_without_notification(bool version)
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("import-target-version");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Target" }; db.Add(movie);
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        MediaImportCommitRequest Request(long? revision) => new() { Title = "Version", DetectedKind = MediaLibraryItemKind.Video,
            Category = MediaLibraryCategory.Movie, File = new() { Path = Path.Combine(directory.Path, "movie.mkv") },
            ExistingMediaItemId = movie.Id, ExpectedItemRevision = revision,
            DuplicateResolution = version ? MediaImportDuplicateResolution.AttachAsVersion : MediaImportDuplicateResolution.UseExisting };
        Assert.Equal(MediaImportCommitStatus.Failed, (await imports.CommitPreparedAsync(Request(null), token)).Status);
        await db.MediaItems.Where(x => x.Id == movie.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1), token);
        var stale = await imports.CommitPreparedAsync(Request(movie.Revision), token);
        Assert.Equal(MediaImportCommitStatus.Failed, stale.Status); Assert.Equal("duplicate.target-conflict", stale.ErrorCode);
        Assert.Equal(baseline, changes.Revision); Assert.Empty(await db.MediaFiles.ToListAsync(token));
        var revision = await db.MediaItems.Select(x => x.Revision).SingleAsync(token);
        var saved = await imports.CommitPreparedAsync(Request(revision), token);
        Assert.Equal(version ? MediaImportCommitStatus.Imported : MediaImportCommitStatus.Existing, saved.Status);
        Assert.Equal(version, saved.HasChanges); Assert.Equal(baseline + (version ? 1 : 0), changes.Revision);
        Assert.Empty(await db.LibraryMemberships.ToListAsync(token));
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Playlist_import_conflicts_failures_and_outer_commits_do_not_publish_early(bool borrow)
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("import-playlist-version");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var playlist = new Koukei.Data.Entities.Playlist { Name = "List" }; db.Add(playlist);
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        MediaImportCommitRequest Request(long? revision) => new() { Title = "Movie", DetectedKind = MediaLibraryItemKind.Video,
            Category = MediaLibraryCategory.Movie, File = new() { Path = Path.Combine(directory.Path, "movie.mkv") },
            PlaylistId = playlist.Id, ExpectedPlaylistRevision = revision };
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        Assert.Equal("playlist.conflict", (await imports.CommitPreparedAsync(Request(null), token)).ErrorCode);
        await db.Playlists.Where(x => x.Id == playlist.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1), token);
        Assert.Equal("playlist.conflict", (await imports.CommitPreparedAsync(Request(playlist.Revision), token)).ErrorCode);
        Assert.Equal(baseline, changes.Revision);
        var revision = await db.Playlists.Select(x => x.Revision).SingleAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectImportList BEFORE INSERT ON PlaylistItems BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => imports.CommitPreparedAsync(Request(revision), token));
        Assert.Equal(baseline, changes.Revision); Assert.Equal(revision, await db.Playlists.Select(x => x.Revision).SingleAsync(token));
        Assert.Empty(await db.MediaFiles.ToListAsync(token)); Assert.Empty(await db.MediaItems.ToListAsync(token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectImportList", token);
        var saved = await imports.CommitPreparedAsync(Request(revision), token); Assert.True(saved.HasChanges);
        Assert.Equal(baseline + (borrow ? 0 : 1), changes.Revision);
        Assert.Equal(revision + 1, await db.Playlists.Select(x => x.Revision).SingleAsync(token));
        var repeated = await imports.CommitPreparedAsync(Request(revision + 1), token); Assert.False(repeated.HasChanges);
        Assert.Equal(baseline + (borrow ? 0 : 1), changes.Revision); Assert.Single(await db.PlaylistItems.ToListAsync(token));
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Empty(await db.MediaFiles.ToListAsync(token)); Assert.Empty(await db.PlaylistItems.ToListAsync(token));
            Assert.Equal(playlist.Revision, await db.Playlists.Select(x => x.Revision).SingleAsync(token));
        }
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Related_import_preserves_owner_versions_and_notification_boundary(bool reuse)
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("import-related-version");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var owner = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Owner" };
        var video = new Koukei.Data.Entities.Video.Video { Name = "Video" };
        db.Add(owner); if (reuse) db.Add(video); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        MediaImportCommitRequest Request(long? ownerRevision) => new() { Title = "Extra", DetectedKind = MediaLibraryItemKind.Video,
            Category = MediaLibraryCategory.OtherVideo, File = new() { Path = Path.Combine(directory.Path, "extra.mkv") },
            RelatedOwnerItemId = owner.Id, ExpectedRelatedOwnerRevision = ownerRevision,
            ExistingMediaItemId = reuse ? video.Id : null, ExpectedItemRevision = reuse ? video.Revision : null,
            DuplicateResolution = reuse ? MediaImportDuplicateResolution.UseExisting : MediaImportDuplicateResolution.CreateNew,
            RelatedVideoKind = MediaRelatedVideoKind.BehindTheScenes };
        Assert.Equal("related-video.owner-conflict", (await imports.CommitPreparedAsync(Request(null), token)).ErrorCode);
        await db.MediaItems.Where(x => x.Id == owner.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1), token);
        Assert.Equal("related-video.owner-conflict", (await imports.CommitPreparedAsync(Request(owner.Revision), token)).ErrorCode);
        Assert.Equal(baseline, changes.Revision); Assert.Empty(await db.MediaRelatedVideos.ToListAsync(token));
        var fresh = await db.MediaItems.Where(x => x.Id == owner.Id).Select(x => x.Revision).SingleAsync(token);
        var count = await db.MediaItems.CountAsync(token); var request = Request(fresh);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectImportedRelation BEFORE INSERT ON MediaRelatedVideos BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => imports.CommitPreparedAsync(request, token));
        Assert.Equal(baseline, changes.Revision); Assert.Equal(count, await db.MediaItems.CountAsync(token));
        Assert.Equal(fresh, await db.MediaItems.Where(x => x.Id == owner.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.Empty(await db.MediaFiles.ToListAsync(token)); Assert.Empty(await db.MediaRelatedVideos.ToListAsync(token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectImportedRelation", token);
        await using (var outer = await db.Database.BeginTransactionAsync(token))
        {
            Assert.True((await imports.CommitPreparedAsync(request, token)).HasChanges); Assert.Equal(baseline, changes.Revision);
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
        }
        var saved = await imports.CommitPreparedAsync(request, token); Assert.True(saved.HasChanges);
        Assert.Equal(reuse ? MediaImportCommitStatus.Existing : MediaImportCommitStatus.Imported, saved.Status);
        Assert.Equal(baseline + 1, changes.Revision);
        var relation = await db.MediaRelatedVideos.SingleAsync(token); Assert.Equal(owner.Id, relation.OwnerItemId);
        Assert.Equal(saved.MediaItemId, relation.VideoItemId);
        Assert.True(await db.MediaItems.Where(x => x.Id == owner.Id).Select(x => x.Revision).SingleAsync(token) > fresh);
    }
    [Fact]
    public async Task Target_snapshot_bus_exposes_categories_ancestors_and_versions_without_writing_or_notifying()
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("import-target-snapshot");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var oldSeries = new Koukei.Data.Entities.Video.TV.TvSeries { Name = "Same" };
        var newSeries = new Koukei.Data.Entities.Video.TV.TvSeries { Name = "Same" };
        var oldSeason = new Koukei.Data.Entities.Video.TV.TvSeason { Name = "Season", IndexNumber = 1,
            Membership = Koukei.Data.Entities.MediaMembership.ForParent(oldSeries) };
        var newSeason = new Koukei.Data.Entities.Video.TV.TvSeason { Name = "Season", IndexNumber = 1,
            Membership = Koukei.Data.Entities.MediaMembership.ForParent(newSeries) };
        var episode = new Koukei.Data.Entities.Video.TV.TvEpisode { Name = "Episode",
            Membership = Koukei.Data.Entities.MediaMembership.ForParent(oldSeason) };
        var library = new Koukei.Data.Entities.MediaLibrary { Name = "Library" };
        var playlist = new Koukei.Data.Entities.Playlist { Name = "List" };
        db.AddRange(oldSeries, newSeries, oldSeason, newSeason, episode, library, playlist);
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        var missing = Guid.NewGuid();
        var request = new MediaImportCommitRequest { Title = "Episode", DetectedKind = MediaLibraryItemKind.Video,
            Category = MediaLibraryCategory.TvEpisode, File = new() { Path = Path.Combine(directory.Path, "episode.mkv") },
            ExistingMediaItemId = episode.Id, ExistingCollectionId = newSeries.Id, ParentIndexNumber = 1,
            RelatedOwnerItemId = missing, LibraryId = library.Id, PlaylistId = playlist.Id };
        var snapshot = await imports.ReadTargetSnapshotAsync(request, token);
        Assert.Equal(5, snapshot.Media.Count); Assert.Equal(missing, Assert.Single(snapshot.MissingExplicitMediaIds));
        Assert.Equal(MediaLibraryCategory.TvEpisode, snapshot.Media.Single(x => x.Id == newSeries.Id).Category);
        Assert.Equal(MediaCollectionKind.TvSeries, snapshot.Media.Single(x => x.Id == newSeries.Id).CollectionKind);
        Assert.Equal(MediaLibraryCategory.TvEpisode, snapshot.Media.Single(x => x.Id == newSeason.Id).Category);
        Assert.Equal(MediaCollectionKind.TvSeason, snapshot.Media.Single(x => x.Id == newSeason.Id).CollectionKind);
        Assert.Equal(oldSeason.Id, snapshot.Media.Single(x => x.Id == episode.Id).ParentId);
        Assert.Equal(library.Revision, snapshot.LibraryRevision); Assert.Equal(playlist.Revision, snapshot.PlaylistRevision);
        Assert.Equal(baseline, changes.Revision); Assert.Empty(await db.MediaFiles.ToListAsync(token));
        await using var outer = await db.Database.BeginTransactionAsync(token);
        var draft = new Koukei.Data.Entities.MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        await imports.ReadTargetSnapshotAsync(request, token);
        Assert.Same(outer, db.Database.CurrentTransaction); Assert.Equal(EntityState.Added, db.Entry(draft).State);
        Assert.Equal(baseline, changes.Revision);
    }
    [Fact]
    public async Task Explicit_season_identity_survives_snapshot_and_import_without_reusing_another_series()
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("import-season-identity");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var series = new Koukei.Data.Entities.Video.TV.TvSeries { Name = "Same" };
        var other = new Koukei.Data.Entities.Video.TV.TvSeries { Name = "Same" };
        var season = new Koukei.Data.Entities.Video.TV.TvSeason { Name = "Same", IndexNumber = 1,
            Membership = Koukei.Data.Entities.MediaMembership.ForParent(series) };
        var foreign = new Koukei.Data.Entities.Video.TV.TvSeason { Name = "Same", IndexNumber = 1,
            Membership = Koukei.Data.Entities.MediaMembership.ForParent(other) };
        db.AddRange(series, other, season, foreign); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        MediaImportCommitRequest Request(Guid id) => new() { Title = "Episode", DetectedKind = MediaLibraryItemKind.Video,
            Category = MediaLibraryCategory.TvEpisode, File = new() { Path = Path.Combine(directory.Path, "episode.mkv") },
            ExistingCollectionId = series.Id, ExistingSeasonId = id, ParentIndexNumber = 1, IndexNumber = 1 };
        Assert.Equal("season.target-conflict", (await imports.CommitPreparedAsync(Request(foreign.Id), token)).ErrorCode);
        Assert.Equal(baseline, changes.Revision); Assert.Empty(await db.MediaFiles.ToListAsync(token));
        var snapshot = await imports.ReadTargetSnapshotAsync(Request(season.Id), token);
        Assert.Equal(new[] { series.Id, season.Id }.Order(), snapshot.Media.Select(x => x.Id));
        Assert.Equal(MediaCollectionKind.TvSeason, snapshot.Media.Single(x => x.Id == season.Id).CollectionKind);
        var saved = await imports.CommitPreparedAsync(Request(season.Id), token);
        Assert.Equal(MediaImportCommitStatus.Imported, saved.Status); Assert.Equal(baseline + 1, changes.Revision);
        Assert.Equal(season.Id, (await db.TvEpisodes.SingleAsync(token)).Membership!.ParentId);
        Assert.Equal(2, await db.TvSeasons.CountAsync(token));
    }
    [Fact]
    public async Task Bus_requires_original_complete_target_snapshot_and_does_not_refresh_stale_confirmation()
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("confirmed-import-targets");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var album = new Koukei.Data.Entities.Audio.Music.MusicAlbum { Name = "Album" }; db.Add(album);
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        var request = new MediaImportCommitRequest { Title = "Track", DetectedKind = MediaLibraryItemKind.Audio,
            Category = MediaLibraryCategory.Music, ExistingAlbumId = album.Id,
            File = new() { Path = Path.Combine(directory.Path, "song.flac") } };
        Assert.Equal("import.targets-required", (await imports.CommitAsync(request, token)).ErrorCode);
        var confirmed = request with { ExpectedTargets = await imports.ReadTargetSnapshotAsync(request, token) };
        Assert.Equal(MediaCollectionKind.MusicAlbum, confirmed.ExpectedTargets.Media.Single().CollectionKind);
        await db.MediaItems.Where(x => x.Id == album.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1), token);
        Assert.Equal("import.targets-conflict", (await imports.CommitAsync(confirmed, token)).ErrorCode);
        Assert.Equal(baseline, changes.Revision); Assert.Empty(await db.MediaFiles.ToListAsync(token));
        var fresh = request with { ExpectedTargets = await imports.ReadTargetSnapshotAsync(request, token) };
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectConfirmedBus BEFORE INSERT ON MediaMembership BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => imports.CommitAsync(fresh, token));
        Assert.Equal(baseline, changes.Revision); Assert.Single(await db.MediaItems.ToListAsync(token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectConfirmedBus", token);
        Assert.True((await imports.CommitAsync(fresh, token)).HasChanges); Assert.Equal(baseline + 1, changes.Revision);
    }

    [Fact]
    public async Task Snapshot_preserves_type_of_file_owner_outside_import_categories()
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("import-other-type");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var file = new Koukei.Data.Entities.MediaFile { Path = Path.Combine(directory.Path, "source.jpg") };
        var photo = new Koukei.Data.Entities.Image.Photo.Photo { Name = "Photo" }; photo.SetDefaultFileId(file.Id);
        db.AddRange(photo, file); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var request = new MediaImportCommitRequest { Title = "Movie", DetectedKind = MediaLibraryItemKind.Video,
            Category = MediaLibraryCategory.Movie, File = new() { Path = file.Path } };
        var snapshot = await imports.ReadTargetSnapshotAsync(request, token);
        Assert.Equal(photo.Id, Assert.Single(snapshot.Media).Id); Assert.Equal(MediaLibraryCategory.Unknown, snapshot.Media.Single().Category);
        Assert.Equal("duplicate.category-conflict", (await imports.CommitAsync(request with { ExpectedTargets = snapshot }, token)).ErrorCode);
        Assert.Single(await db.MediaItems.ToListAsync(token)); Assert.Single(await db.MediaFiles.ToListAsync(token));
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Inventory_fingerprint_round_trips_and_rejects_changed_unassigned_main_or_attachment(bool attachmentChanged)
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("import-file-inventory");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var file = new Koukei.Data.Entities.MediaFile { Path = Path.Combine(directory.Path, "movie.mkv") };
        var attachment = new Koukei.Data.Entities.MediaFile { Path = Path.Combine(directory.Path, "movie.srt") };
        db.AddRange(file, attachment); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        var request = new MediaImportCommitRequest { Title = "Movie", DetectedKind = MediaLibraryItemKind.Video,
            Category = MediaLibraryCategory.Movie, File = new() { Path = file.Path,
                Attachments = [new() { Path = attachment.Path, Role = MediaFileRole.Subtitle }] } };
        var confirmed = request with { ExpectedTargets = await imports.ReadTargetSnapshotAsync(request, token) };
        Assert.Empty(confirmed.ExpectedTargets.Media); Assert.Equal(64, confirmed.ExpectedTargets.InventoryFingerprint.Length);
        if (attachmentChanged) await db.MediaFiles.Where(x => x.Id == attachment.Id).ExecuteUpdateAsync(x => x
            .SetProperty(y => y.Availability, Koukei.Data.Enums.MediaFileAvailability.Missing), token);
        else await db.MediaFiles.Where(x => x.Id == file.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.ContentRevision, y => y.ContentRevision + 1), token);
        Assert.Equal("import.targets-conflict", (await imports.CommitAsync(confirmed, token)).ErrorCode);
        Assert.Equal(baseline, changes.Revision); Assert.Empty(await db.MediaItems.ToListAsync(token));
        var fresh = request with { ExpectedTargets = await imports.ReadTargetSnapshotAsync(request, token) };
        Assert.NotEqual(confirmed.ExpectedTargets.InventoryFingerprint, fresh.ExpectedTargets.InventoryFingerprint);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectInventoryBus BEFORE INSERT ON MediaItems BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => imports.CommitAsync(fresh, token));
        Assert.Equal(baseline, changes.Revision); Assert.Empty(await db.MediaItems.ToListAsync(token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectInventoryBus", token);
        Assert.True((await imports.CommitAsync(fresh, token)).HasChanges); Assert.Equal(baseline + 1, changes.Revision);
        Assert.Equal(file.Id, (await db.VersionParts.SingleAsync(token)).FileId);
        Assert.Equal(attachment.Id, (await db.FileAttachments.SingleAsync(token)).AttachmentFileId);
    }
    [Fact]
    public async Task Formal_library_versions_round_trip_without_explicit_library_and_stale_save_does_not_notify()
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("import-formal-libraries");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var collection = new Koukei.Data.Entities.Video.Movie.MovieSeries { Name = "Collection" };
        var library = new Koukei.Data.Entities.MediaLibrary { Name = "Library" };
        db.AddRange(collection, library);
        db.Add(new Koukei.Data.Entities.LibraryMembership { ItemId = collection.Id, LibraryId = library.Id });
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        var request = new MediaImportCommitRequest { Title = "Movie", DetectedKind = MediaLibraryItemKind.Video,
            Category = MediaLibraryCategory.Movie, ExistingCollectionId = collection.Id,
            File = new() { Path = Path.Combine(directory.Path, "movie.mkv") } };
        var snapshot = await imports.ReadTargetSnapshotAsync(request, token);
        Assert.Null(snapshot.LibraryRevision); Assert.Equal(library.Id, Assert.Single(snapshot.Libraries).Id);
        await db.MediaLibraries.Where(x => x.Id == library.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1), token);
        var failed = await imports.CommitAsync(request with { ExpectedTargets = snapshot }, token);
        Assert.Equal("import.targets-conflict", failed.ErrorCode); Assert.Equal(baseline, changes.Revision);
        Assert.Single(await db.MediaItems.ToArrayAsync(token)); Assert.Empty(await db.MediaFiles.ToArrayAsync(token));
        var confirmed = request with { ExpectedTargets = await imports.ReadTargetSnapshotAsync(request, token) };
        Assert.True((await imports.CommitAsync(confirmed, token)).HasChanges);
        Assert.Equal(baseline + 1, changes.Revision);
        Assert.False(await db.LibraryMemberships.AnyAsync(x => x.ItemId != collection.Id, token));
    }
}
