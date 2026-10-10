using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Dtos;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Koukei.Data;

namespace Koukei.Core.Tests;

public sealed class VersionFileLookupTests
{
    [Fact]
    public async Task Metadata_sidecars_require_an_unambiguous_file_and_do_not_write_physical_ownership()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var movie = new Movie { Name = "Film" }.WithMediaFile("part-one.mkv");
        db.Add(movie); await db.SaveChangesAsync();
        var files = new MediaFileService(db);
        var firstId = movie.GetDefaultFileId()!.Value;
        var second = await files.RegisterFileFixtureAsync(movie.Id, "part-two.mkv", movie.Revision, new());
        var revision = await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => files.RegisterFileFixtureAsync(movie.Id, "ambiguous.nfo", revision,
            new() { Role = MediaFileRole.Metadata }));
        Assert.False(await db.MediaFiles.AnyAsync(x => x.FileName == "ambiguous.nfo"));
        var sidecar = await files.RegisterFileFixtureAsync(movie.Id, "selected.nfo", revision,
            new() { Role = MediaFileRole.Metadata, OwnerFileId = firstId });
        var link = await db.FileAttachments.SingleAsync();
        Assert.Equal(firstId, link.OwnerFileId);
        Assert.Equal(sidecar.Id, link.AttachmentFileId);
        Assert.Equal(MediaFileRole.Metadata, link.Role);

        Assert.False(await db.FileAttachments.AnyAsync(x => x.OwnerFileId == second.Id));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => files.AttachFileAsync(movie.Id, sidecar.Id, revision,
            new MediaFileAttachOptions { Role = MediaFileRole.Other, OwnerFileId = second.Id }));
        Assert.Single(await db.FileAttachments.ToListAsync());
    }

    [Fact]
    public async Task Playback_uses_direct_inclusions_and_does_not_pick_a_library_for_shared_work()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var first = new MediaLibrary { Name = "First" };
        var second = new MediaLibrary { Name = "Second" };
        var movie = new Movie { Name = "Shared", LibraryMemberships = [new() { Library = first }] }
            .WithMediaFile("shared-playback.mkv");
        db.AddRange(movie, second); await db.SaveChangesAsync();
        var files = new MediaFileService(db);
        var versionId = movie.Versions.Single().Id;
        db.ChangeTracker.Clear();
        Assert.Equal(first.Id, Assert.Single(await files.GetVersionPlaybackAsync(movie.Id, versionId)).LibraryId);
        db.LibraryMemberships.Add(new() { ItemId = movie.Id, LibraryId = second.Id });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Null(Assert.Single(await files.GetVersionPlaybackAsync(movie.Id, versionId)).LibraryId);
        Assert.Null(Assert.Single(await files.GetPlaybackItemsByPathsAsync(["shared-playback.mkv"])).LibraryId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removing_resume_part_is_atomic_and_keeps_remaining_files_and_attachments(bool outerTransaction)
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("detach-resume.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        MediaFile File(string name) => new() { Path = temp.GetPath(name)
             };
        var first = File("first.mkv");
        var second = File("second.mkv");
        var subtitle = File("first.srt");
        first.AttachmentLinks.Add(new() { AttachmentFile = subtitle, Role = MediaFileRole.Subtitle });
        var version = MediaVersion.ForFile(first.Id);
        var resumePart = version.Parts.Single();
        version.Parts.Add(new() { FileId = second.Id, SortOrder = 1 });
        version.UserState = new() { PartId = resumePart.Id, PlaybackPositionTicks = 123, PlayCount = 2 };
        var movie = new Movie { Name = "Movie", Versions = [version] };
        db.AddRange(first, second, movie);
        await db.SaveChangesAsync();
        var revision = movie.Revision;
        db.ChangeTracker.Clear();
        await using var transaction = outerTransaction ? await db.Database.BeginTransactionAsync() : null;
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER RejectPartDelete BEFORE DELETE ON VersionParts
            BEGIN SELECT RAISE(ABORT, 'injected delete failure'); END;
            """);
        var service = new MediaFileService(db);
        await Assert.ThrowsAsync<DbUpdateException>(() => service.DetachVersionPartAsync(movie.Id, first.Id,
            resumePart.Id, revision));
        Assert.Equal(2, await db.VersionParts.CountAsync());
        Assert.Equal(123, (await db.UserMediaVersionStates.AsNoTracking().SingleAsync()).PlaybackPositionTicks);
        Assert.Equal(revision, (await db.Movies.AsNoTracking().SingleAsync()).Revision);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectPartDelete;");
        await service.DetachVersionPartAsync(movie.Id, first.Id, resumePart.Id, revision);
        if (transaction is not null) await transaction.CommitAsync();
        db.ChangeTracker.Clear();
        var saved = await db.Movies.SingleAsync();
        Assert.Equal(version.Id, Assert.Single(saved.Versions).Id);
        Assert.Equal(second.Id, saved.GetPlaybackPart()!.FileId);
        Assert.Empty(await db.UserMediaVersionStates.ToListAsync());
        Assert.Equal(3, await db.MediaFiles.CountAsync());
        Assert.Single(await db.FileAttachments.ToListAsync());
        Assert.Equal(revision + 1, saved.Revision);
    }

    [Fact]
    public async Task Shared_file_edit_requires_and_only_changes_the_selected_version()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("edit-version.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var file = new MediaFile { Path = temp.GetPath("shared.mkv")
             };
        var first = MediaVersion.ForFile(file.Id);
        first.Name = "Original";
        var second = MediaVersion.ForFile(file.Id, false);
        second.Name = "Alternate";
        var movie = new Movie { Name = "Movie", Versions = [first, second] };
        db.AddRange(file, movie);
        await db.SaveChangesAsync();
        var revision = movie.Revision;
        var partId = second.Parts.Single().Id;
        var service = new MediaFileService(db);
        foreach (var invalid in new MediaFileAttachOptions[]
        {
            new() { Role = (MediaFileRole)999 }, new() { Source = (MediaFileAssociationSource)999 },
            new() { Confidence = (MediaOrganizationConfidence)999 }, new() { PartIndex = -1 },
            new() { VersionId = Guid.Empty }, new() { Role = MediaFileRole.Metadata, PartIndex = 0 }
        })
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => service.AttachFileAsync(movie.Id, file.Id, revision, invalid));
            Assert.False(db.ChangeTracker.HasChanges());
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AttachFileAsync(movie.Id, file.Id,
            revision, new MediaFileAttachOptions { VersionLabel = "Ambiguous" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AttachFileAsync(movie.Id, file.Id,
            revision, new MediaFileAttachOptions { VersionId = Guid.NewGuid(), VersionLabel = "Invalid" }));
        Assert.False(db.ChangeTracker.HasChanges());
        await service.AttachFileAsync(movie.Id, file.Id, revision,
            new MediaFileAttachOptions { VersionId = second.Id, VersionLabel = "Selected", PartIndex = 3 });
        db.ChangeTracker.Clear();
        var saved = await db.Movies.SingleAsync(item => item.Id == movie.Id);
        Assert.Equal(revision + 1, saved.Revision);
        Assert.Equal("Original", saved.Versions.Single(version => version.Id == first.Id).Name);
        var selected = saved.Versions.Single(version => version.Id == second.Id);
        Assert.Equal("Selected", selected.Name);
        Assert.Equal(partId, selected.Parts.Single().Id);
        Assert.Equal(3, selected.Parts.Single().SortOrder);
        Assert.Equal(2, saved.Versions.Count);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.AttachFileAsync(movie.Id, file.Id,
            revision, new MediaFileAttachOptions { VersionId = second.Id }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DetachVersionPartAsync(movie.Id, file.Id,
            Guid.NewGuid(), saved.Revision));
        Assert.Equal(2, await db.VersionParts.CountAsync());
        var detachedRevision = await service.DetachVersionPartAsync(movie.Id, file.Id, partId, saved.Revision);
        db.ChangeTracker.Clear();
        var remaining = await db.Movies.SingleAsync(item => item.Id == movie.Id);
        Assert.Equal(saved.Revision + 1, detachedRevision);
        Assert.Equal(first.Id, Assert.Single(remaining.Versions).Id);
        Assert.True(remaining.Versions.Single().IsDefault);
        Assert.Equal(file.Id, remaining.Versions.Single().Parts.Single().FileId);
        Assert.True(await db.MediaFiles.AnyAsync(value => value.Id == file.Id));
    }

    [Fact]
    public async Task Reprobe_preserves_multiple_versions_and_manual_file_participation()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("reprobe-versions.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var file = new MediaFile { Path = temp.GetPath("shared.mkv")
             };
        var first = MediaVersion.ForFile(file.Id);
        first.Name = "Original";
        first.Edition = "Theatrical";
        var second = MediaVersion.ForFile(file.Id, false);
        second.Name = "Alternate";
        second.Edition = "Archive";
        var index = 0;
        foreach (var version in new[] { first, second })
        {
            var part = Assert.Single(version.Parts);
            part.SortOrder = ++index;
            part.AssociationSource = MediaFileAssociationSource.User;
            part.AssociationConfidence = MediaOrganizationConfidence.Exact;
        }
        var movie = new Movie { Name = "Manual title", Versions = [first, second] };
        db.AddRange(file, movie);
        await db.SaveChangesAsync();
        var expected = movie.Versions.OrderBy(version => version.Id).Select(version =>
            (version.Id, version.Name, version.Edition, version.IsDefault,
                Part: version.Parts.Single().Id, version.Parts.Single().SortOrder)).ToArray();
        var service = new MediaFileService(db);
        await service.CompleteProbeFixtureAsync(file.Id, new()
        {
            MediaItemId = movie.Id,
            Media = new() { Kind = MediaItemKind.Movie, Name = "Probe title" },
            File = new() { Path = file.Path, FileSize = 123 }
        });
        db.ChangeTracker.Clear();
        var saved = await db.Movies.SingleAsync(item => item.Id == movie.Id);
        Assert.Equal(expected, saved.Versions.OrderBy(version => version.Id).Select(version =>
            (version.Id, version.Name, version.Edition, version.IsDefault,
                Part: version.Parts.Single().Id, version.Parts.Single().SortOrder)).ToArray());
        Assert.All(saved.Versions.SelectMany(version => version.Parts), part =>
        {
            Assert.Equal(MediaFileAssociationSource.User, part.AssociationSource);
            Assert.Equal(MediaOrganizationConfidence.Exact, part.AssociationConfidence);
        });
        Assert.Equal("Manual title", saved.Name);
        Assert.Equal(123, (await db.MediaFiles.SingleAsync()).FileSize);

    }

    [Fact]
    public async Task Shared_file_probe_requires_an_explicit_canonical_owner()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("probe-owner.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var file = new MediaFile { Path = temp.GetPath("shared.mkv")  };
        var first = new Movie { Name = "First", Versions = [MediaVersion.ForFile(file.Id)] };
        var second = new Movie { Name = "Second", Versions = [MediaVersion.ForFile(file.Id)] };
        db.AddRange(file, first, second); await db.SaveChangesAsync();
        var preflight = Assert.Single(await new MediaImportService(db).PreflightPathsAsync([file.Path, file.Path]));
        Assert.Equal(file.Id, preflight.MediaFileId);
        Assert.Null(preflight.MediaItemId);
        Assert.Equal(MediaFileRole.Playable, preflight.Role);
        var service = new MediaFileService(db);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnsureProvisionalMediaAsync(file.Id));
        MediaProbeRequest Probe(Guid? owner) => new()
        {
            MediaItemId = owner,
            Media = new() { Kind = MediaItemKind.Movie, Name = "Probe" },
            File = new() { Path = file.Path, FileSize = 100 }
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CompleteProbeFixtureAsync(file.Id, Probe(null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CompleteProbeFixtureAsync(file.Id, Probe(Guid.NewGuid())));
        Assert.Null((await db.MediaFiles.SingleAsync()).FileSize);
        Assert.False(db.ChangeTracker.HasChanges());
        var selected = await service.CompleteProbeFixtureAsync(file.Id, Probe(second.Id));
        Assert.Equal(second.Id, selected.Id);

        Assert.Equal(2, await db.MediaItems.CountAsync());
        Assert.Equal(2, await db.VersionParts.CountAsync(part => part.FileId == file.Id));
        Assert.Equal("First", await db.MediaItems.Where(item => item.Id == first.Id).Select(item => item.Name).SingleAsync());
    }

    private sealed class FileMaterializations : IMaterializationInterceptor
    {
        public List<Guid> Ids { get; } = [];
        public object InitializedInstance(MaterializationInterceptionData data, object entity)
        {
            if (entity is MediaFile file) Ids.Add(file.Id);
            return entity;
        }
    }

    [Fact]
    public async Task Explicit_playback_materializes_only_the_requested_version_or_part_files()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("bounded-playback.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        var files = Enumerable.Range(0, 3).Select(index => new MediaFile
        { Path = temp.GetPath($"{index}.mkv")  }).ToArray();
        var version = MediaVersion.ForFile(files[0].Id);
        files[0].MetadataSnapshot = new() { PayloadJson = "{\"title\":\"Embedded\"}" };
        version.Parts.Add(new() { FileId = files[1].Id, SortOrder = 1 });
        var movie = new Movie { Name = "Movie", Versions = [version, MediaVersion.ForFile(files[2].Id, false)] };
        await using (var seed = SqliteTestDatabase.CreateContext(path))
        {
            seed.Add(movie); seed.AddRange(files); await seed.SaveChangesAsync();
        }
        var observed = new FileMaterializations();
        var options = new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(SqliteTestDatabase.CreateConnectionString(path))
            .AddInterceptors(observed).Options;
        await using var db = new KoukeiDbContext(options);
        var service = new MediaFileService(db);
        var inventory = await service.SearchAsync(new() { Take = 1 });
        Assert.Single(inventory.Items);
        // Cursor pagination reads one extra file to detect continuation without recounting.
        Assert.Equal(2, observed.Ids.Count);
        Assert.NotNull(inventory.NextCursor);
        Assert.Null(inventory.Items[0].MetadataSnapshot);
        observed.Ids.Clear();
        Assert.Equal(2, (await service.GetVersionPlaybackAsync(movie.Id, version.Id)).Count);
        Assert.Equal(new[] { files[0].Id, files[1].Id }.Order(), observed.Ids.Order());
        observed.Ids.Clear();
        var selected = version.Parts.Single(part => part.FileId == files[1].Id);
        Assert.Equal(files[1].Id, (await service.GetPartPlaybackAsync(movie.Id, selected.Id)).MediaFileId);
        Assert.Equal(files[1].Id, Assert.Single(observed.Ids));
        Assert.NotNull((await service.GetAsync(files[0].Id, includeDetails: true))!.MetadataSnapshot);
    }

    [Fact]
    public async Task File_metadata_promotion_targets_one_owner_checks_revision_and_respects_protection()
    {
        using var temp = new TempDirectory(); var databasePath = temp.GetPath("promotion.db");
        await SqliteTestDatabase.EnsureReadyAsync(databasePath);
        await using var db = SqliteTestDatabase.CreateContext(databasePath);
        var path = temp.GetPath("shared.mkv");
        var file = new MediaFile { Path = path  };
        var first = new Movie { Name = "First", Versions = [MediaVersion.ForFile(file.Id)] };
        var second = new Movie { Name = "Second", Versions = [MediaVersion.ForFile(file.Id)] };
        first.MetadataFieldLocks.Add(new() { Field = MetadataField.Name });
        first.MetadataFieldSources.Add(new() { Field = MetadataField.Overview, SourceKind = MetadataSourceKind.User });
        first.Overview = "Manual";
        db.AddRange(file, first, second); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaFileService(db);
        var request = new PromoteFileMetadataRequest { MediaItemId = first.Id, ExpectedRevision = first.Revision,
            Name = "Tag title", Overview = "Tag overview", ProductionYear = 2020, FillMissingOnly = false };
        await service.PromoteMetadataAsync(file.Id, request);
        db.ChangeTracker.Clear();
        var saved = await db.Movies.SingleAsync(value => value.Id == first.Id);
        Assert.Equal("First", saved.Name); Assert.Equal("Manual", saved.Overview);
        Assert.Equal(2020, saved.ProductionYear); Assert.Equal(first.Revision + 1, saved.Revision);
        Assert.Null((await db.Movies.SingleAsync(value => value.Id == second.Id)).ProductionYear);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.PromoteMetadataAsync(file.Id, request));
        Assert.Equal(2020, (await db.Movies.AsNoTracking().SingleAsync(value => value.Id == first.Id)).ProductionYear);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PromoteMetadataAsync(Guid.NewGuid(),
            new() { MediaItemId = second.Id, ExpectedRevision = second.Revision, Name = "Invalid" }));
        Assert.Equal("Second", (await db.Movies.AsNoTracking().SingleAsync(value => value.Id == second.Id)).Name);
    }

    [Fact]
    public async Task Inventory_filters_use_version_and_attachment_relationships()
    {
        using var temp = new TempDirectory();
        var databasePath = temp.GetPath("inventory.db");
        await SqliteTestDatabase.EnsureReadyAsync(databasePath);
        await using var db = SqliteTestDatabase.CreateContext(databasePath);
        MediaFile File(string name) => new() { Path = temp.GetPath(name)
            , Availability = MediaFileAvailability.Unmanaged };
        var main = File("movie.mkv"); var subtitle = File("movie.srt"); var unassigned = File("loose.mkv");
        var movie = new Movie { Name = "Movie", Versions = [MediaVersion.ForFile(main.Id)] };
        main.AttachmentLinks.Add(new() { AttachmentFile = subtitle, Role = MediaFileRole.Subtitle });
        db.AddRange(movie, main, unassigned);
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaFileService(db);
        var loose = await service.SearchAsync(new MediaFileQuery { OnlyUnassigned = true });
        Assert.Equal(1, loose.TotalCount);
        Assert.Equal(unassigned.Id, Assert.Single(loose.Items).Id);
        var attention = await service.SearchAsync(new() { NeedsAttention = true, Take = 1 });
        Assert.Equal(1, attention.TotalCount);
        Assert.Equal(attention.TotalCount, await service.CountAsync(new() { NeedsAttention = true }));
        Assert.Equal(unassigned.Id, Assert.Single(attention.Items).Id);
        await service.SetProbeStatusAsync(subtitle.Id, MediaFileProbeStatus.Failed);
        attention = await service.SearchAsync(new() { NeedsAttention = true, Take = 1 });
        Assert.Equal(2, attention.TotalCount);
        Assert.Equal(attention.TotalCount, await service.CountAsync(new() { NeedsAttention = true }));
        Assert.Single(attention.Items);
        var owned = await service.SearchAsync(new MediaFileQuery { MediaItemId = movie.Id });
        Assert.Equal(2, owned.TotalCount);
        Assert.Equal(new[] { main.Id, subtitle.Id }.Order(), owned.Items.Select(file => file.Id).Order());
        Assert.Equal(main.Id, Assert.Single((await service.SearchAsync(new MediaFileQuery
            { MediaItemId = movie.Id, Role = MediaFileRole.Playable })).Items).Id);
        Assert.Equal(subtitle.Id, Assert.Single((await service.SearchAsync(new MediaFileQuery
            { MediaItemId = movie.Id, Role = MediaFileRole.Subtitle })).Items).Id);
        Assert.Empty((await service.SearchAsync(new MediaFileQuery
            { Role = MediaFileRole.Playable, OnlyUnassigned = true })).Items);

        var secondMain = File("second.mkv");
        var secondMovie = new Movie { Name = "Second", Versions = [MediaVersion.ForFile(secondMain.Id)] };
        secondMain.AttachmentLinks.Add(new() { AttachmentFileId = subtitle.Id, Role = MediaFileRole.Other });
        db.AddRange(secondMovie, secondMain); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Empty((await service.SearchAsync(new MediaFileQuery
            { MediaItemId = secondMovie.Id, Role = MediaFileRole.Subtitle })).Items);
        Assert.Equal(subtitle.Id, Assert.Single((await service.SearchAsync(new MediaFileQuery
            { MediaItemId = secondMovie.Id, Role = MediaFileRole.Other })).Items).Id);
    }

    [Fact]
    public async Task Shared_file_lookup_uses_versions_without_a_physical_file_owner_or_role()
    {
        using var temp = new TempDirectory();
        var databasePath = temp.GetPath("versions.db");
        await SqliteTestDatabase.EnsureReadyAsync(databasePath);
        await using var db = SqliteTestDatabase.CreateContext(databasePath);
        var path = temp.GetPath("shared.mkv");
        var file = new MediaFile { Path = path, 
            Availability = MediaFileAvailability.Unmanaged,
            FileModifiedAt = new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero) };
        var first = new Movie { Name = "First", Versions = [MediaVersion.ForFile(file.Id)] };
        var second = new Movie { Name = "Second", Versions = [MediaVersion.ForFile(file.Id)] };
        first.Versions.Add(MediaVersion.ForFile(file.Id, isDefault: false));
        db.AddRange(file, first, second);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var service = new MediaFileService(db);
        Assert.Contains(path, await service.GetImportedPathsAsync([path]));
        Assert.Null(await service.GetUniqueMediaIdByPathAsync(temp.GetPath("unknown.mkv")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetUniqueMediaIdByPathAsync(path));
        Assert.Equal(file.Id, (await service.SelectPlaybackFileAsync(first.Id))!.Id);
        Assert.Equal(file.Id, (await service.SelectPlaybackFileAsync(second.Id))!.Id);
        var results = await service.GetPlaybackItemsByPathsAsync([path]);
        Assert.Equal(2, results.Count);
        Assert.All(results, result => Assert.Equal(file.Id, result.MediaFileId));
        Assert.Equal(first.Versions.Single(version => version.IsDefault).Id,
            results.Single(result => result.MediaItemId == first.Id).VersionId);
        Assert.Equal(second.Versions.Single().Id,
            results.Single(result => result.MediaItemId == second.Id).VersionId);
        db.UserMediaStates.Add(new() { ItemId = second.Id, LastOpenedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var recent = Assert.Single(await new UserMediaStateService(db).GetRecentlyOpenedAsync(10));
        Assert.Equal(second.Id, recent.ItemId);
        var recentCard = Assert.Single(await new MediaLibraryCardQuery(db).ReadAsync([recent.ItemId], default));
        Assert.Equal(path, recentCard.PrimaryFile!.Path);
        Assert.Equal(path, (await new MetadataStore(db).GetItemSnapshotAsync(first.Id))!.Path);
        Assert.Equal(path, (await new MetadataStore(db).GetItemSnapshotAsync(second.Id))!.Path);
        var inbox = await new MediaOrganizationService(db).SearchInboxAsync(new()
        { SearchText = "shared.mkv", IncludeAllPlayable = true, IncludeResolved = true });
        Assert.Equal(2, inbox.TotalCount);
        Assert.All(inbox.Items, entry => Assert.Equal(path, entry.Path));
        var libraryPlayback = await new MediaLibraryService(db).GetPlaybackItemsAsync(new());
        Assert.Equal(2, libraryPlayback.Count);
        Assert.All(libraryPlayback, entry => Assert.Equal(file.Id, entry.MediaFileId));
        Assert.Equal(first.Versions.Single(version => version.IsDefault).Id,
            libraryPlayback.Single(entry => entry.MediaItemId == first.Id).VersionId);
        var library = new MediaLibraryService(db);
        var page = await library.SearchAsync(new() { SortField = MediaLibrarySortField.LastModified, Take = 1 });
        Assert.Equal(2, page.TotalCount);
        Assert.NotNull(page.NextCursor);
        var next = await library.SearchAsync(new() { SortField = MediaLibrarySortField.LastModified, Take = 1, Cursor = page.NextCursor });
        Assert.NotEqual(Assert.Single(page.Items).Id, Assert.Single(next.Items).Id);
        await service.SetAvailabilityAsync(file.Id, MediaFileAvailability.Missing);
        Assert.Equal(2, (await library.SearchAsync(new() { Availability = MediaItemAvailability.Missing })).TotalCount);
        Assert.Null(await service.SelectPlaybackFileAsync(first.Id));
        Assert.Null(await service.SelectPlaybackFileAsync(second.Id));
        var selectedPart = second.Versions.Single().Parts.Single().Id;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetPartPlaybackAsync(second.Id, selectedPart));
        await service.SetAvailabilityAsync(file.Id, MediaFileAvailability.Excluded);
        Assert.Empty((await library.SearchAsync(new())).Items);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetPartPlaybackAsync(second.Id, selectedPart));
        await service.SetAvailabilityAsync(file.Id, MediaFileAvailability.Available);
        Assert.Equal(file.Id, (await service.GetPartPlaybackAsync(second.Id, selectedPart)).MediaFileId);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.DetachFileAsync(first.Id, file.Id, first.Revision - 1));
        Assert.Equal(3, await db.VersionParts.CountAsync());
        await service.DetachFileAsync(first.Id, file.Id, first.Revision);
        Assert.Equal(second.Id, await service.GetUniqueMediaIdByPathAsync(path));
        Assert.Equal(second.Id, (await db.VersionParts.Include(part => part.Version).SingleAsync()).Version.ItemId);
        Assert.Equal(first.Revision + 1, (await db.Movies.AsNoTracking().SingleAsync(item => item.Id == first.Id)).Revision);
        Assert.Equal(second.Revision, (await db.Movies.AsNoTracking().SingleAsync(item => item.Id == second.Id)).Revision);
        Assert.True(await db.MediaFiles.AnyAsync(value => value.Id == file.Id));
    }
}
