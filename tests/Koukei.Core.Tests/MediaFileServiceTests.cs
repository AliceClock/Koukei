using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MediaFileServiceTests
{
    [Fact]
    public async Task Metadata_document_without_playback_supports_shared_identity_revision_and_detach()
    {
        using var fixture = await Fixture.CreateAsync();
        var first = new Movie { Name = "First" };
        var second = new Movie { Name = "Second" };
        fixture.Context.AddRange(first, second);
        await fixture.Context.SaveChangesAsync();
        var initial = first.Revision;
        var file = await fixture.Files.RegisterFileFixtureAsync(first.Id, fixture.Temp.GetPath("collection.nfo"), initial,
            new MediaFileAttachOptions { Role = MediaFileRole.Metadata });
        Assert.Empty(await fixture.Context.VersionParts.ToListAsync());
        Assert.Null(await fixture.Files.SelectPlaybackFileAsync(first.Id));
        Assert.Equal(file.Path, (await new MetadataStore(fixture.Context).GetItemSnapshotAsync(first.Id))!.Path);
        var revision = await fixture.Context.MediaItems.Where(item => item.Id == first.Id).Select(item => item.Revision).SingleAsync();
        Assert.True(revision > initial);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => fixture.Files.RegisterFileFixtureAsync(first.Id,
            fixture.Temp.GetPath("stale.nfo"), initial, new MediaFileAttachOptions { Role = MediaFileRole.Metadata }));
        Assert.Single(await fixture.Context.MediaFiles.ToListAsync());
        await fixture.Files.RegisterFileFixtureAsync(second.Id, file.Path, second.Revision,
            new MediaFileAttachOptions { Role = MediaFileRole.Metadata });
        var ownership = (await fixture.Files.GetOwnershipAsync([file.Id]))[file.Id];
        Assert.True(ownership.IsAssociated);
        Assert.Null(ownership.UniqueMediaItemId);
        Assert.Equal([MediaFileRole.Metadata], ownership.Roles);
        var detachedRevision = await fixture.Files.DetachFileAsync(first.Id, file.Id, revision);
        Assert.True(detachedRevision > revision);
        Assert.Equal(second.Id, (await fixture.Files.GetOwnershipAsync([file.Id]))[file.Id].UniqueMediaItemId);
        Assert.Single(await fixture.Context.MediaFiles.ToListAsync());
        Assert.Equal(second.Id, (await fixture.Context.MediaMetadataDocuments.SingleAsync()).ItemId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Metadata_document_registration_failure_does_not_leave_a_file(bool outerTransaction)
    {
        using var fixture = await Fixture.CreateAsync();
        var item = new Movie { Name = "No playback" };
        fixture.Context.Add(item);
        await fixture.Context.SaveChangesAsync();
        var revision = item.Revision;
        var original = await fixture.Files.ReadFileRegistrationConfirmationAsync(item.Id, fixture.Temp.GetPath("failed.nfo"),
            revision, new MediaFileAttachOptions { Role = MediaFileRole.Metadata });
        using var prepared = await fixture.Files.PrepareFileRegistrationAsync(original);
        await using var transaction = outerTransaction ? await fixture.Context.Database.BeginTransactionAsync() : null;
        await fixture.Context.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectDocument BEFORE INSERT ON MediaMetadataDocuments BEGIN SELECT RAISE(ABORT, 'injected'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => fixture.Files.CompleteFileRegistrationAsync(prepared));
        Assert.False(fixture.Context.ChangeTracker.HasChanges());
        Assert.Empty(await fixture.Context.MediaFiles.ToListAsync());
        Assert.Empty(await fixture.Context.MediaMetadataDocuments.ToListAsync());
        Assert.Equal(revision, await fixture.Context.MediaItems.Select(value => value.Revision).SingleAsync());
        await fixture.Context.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectDocument;");
        await fixture.Files.CompleteFileRegistrationAsync(prepared);
        if (transaction is not null) await transaction.CommitAsync();
        Assert.Single(await fixture.Context.MediaMetadataDocuments.ToListAsync());
    }

    [Fact]
    public async Task Batch_file_actions_validate_all_targets_before_mutating_any_file()
    {
        using var fixture = await Fixture.CreateAsync();
        var file = await fixture.Files.UpsertAsync(new() { Path = fixture.Temp.GetPath("failed.mkv"),
            ProbeStatus = MediaFileProbeStatus.Failed, ProbeError = "Failure" });
        var missing = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Files.RetryProbesAsync([file.Id, missing]));
        Assert.False(fixture.Context.ChangeTracker.HasChanges());
        Assert.Equal(MediaFileProbeStatus.Failed, (await fixture.Context.MediaFiles.AsNoTracking().SingleAsync()).ProbeStatus);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Files.SetAvailabilityAsync(
            [file.Id, missing], MediaFileAvailability.Excluded));
        Assert.False(fixture.Context.ChangeTracker.HasChanges());
        Assert.NotEqual(MediaFileAvailability.Excluded, (await fixture.Context.MediaFiles.AsNoTracking().SingleAsync()).Availability);
        await fixture.Files.RetryProbesAsync([file.Id]);
        var saved = await fixture.Context.MediaFiles.AsNoTracking().SingleAsync();
        Assert.Equal(MediaFileProbeStatus.Pending, saved.ProbeStatus);
        Assert.Null(saved.ProbeError);
        await fixture.Files.SetAvailabilityAsync([file.Id], MediaFileAvailability.Excluded);
        Assert.Equal(MediaFileAvailability.Excluded, (await fixture.Context.MediaFiles.AsNoTracking().SingleAsync()).Availability);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_probe_rolls_back_graph_and_does_not_leak_into_a_later_save(bool outerTransaction)
    {
        using var fixture = await Fixture.CreateAsync();
        var path = fixture.Temp.GetPath("failed-probe.mkv");
        var file = await fixture.Files.UpsertAsync(new UpsertMediaFileRequest
        { Path = path, MediaLibraryId = fixture.LibraryId, LibraryRootId = fixture.RootId });
        await fixture.Context.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectProbe BEFORE INSERT ON VersionParts BEGIN SELECT RAISE(ABORT, 'probe failure'); END;");
        var request = new MediaProbeRequest
        {
            Media = new MediaItemProbeMetadata { Kind = MediaItemKind.Movie, Name = "Probe" },
            File = new MediaFileProbeResult
            {
                Path = path, FileSize = 123,
                Attachments = [new() { Path = fixture.Temp.GetPath("failed-probe.srt"), Role = MediaFileRole.Subtitle }]
            }
        };
        using var prepared = await fixture.Files.PrepareProbeFixtureAsync(file.Id, request);
        await using var outer = outerTransaction ? await fixture.Context.Database.BeginTransactionAsync() : null;
        await Assert.ThrowsAsync<DbUpdateException>(() => fixture.Files.CompletePreparedProbeAsync(prepared));
        Assert.False(fixture.Context.ChangeTracker.HasChanges());
        await fixture.Context.SaveChangesAsync();
        Assert.Empty(await fixture.Context.MediaItems.ToListAsync());
        Assert.Empty(await fixture.Context.FileAttachments.ToListAsync());
        var unchanged = Assert.Single(await fixture.Context.MediaFiles.ToListAsync());

        Assert.Null(unchanged.FileSize);
        await fixture.Context.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectProbe;");
        var completed = await fixture.Files.CompletePreparedProbeAsync(prepared);
        Assert.Equal(completed.Id, Assert.Single(await fixture.Context.MediaItems.ToListAsync()).Id);
        Assert.Single(await fixture.Context.FileAttachments.ToListAsync());
        if (outer is not null) await outer.CommitAsync();
    }

    [Fact]
    public async Task Registering_an_existing_file_preserves_observations_and_rejects_stale_requests_without_writes()
    {
        using var fixture = await Fixture.CreateAsync();
        var movie = new Movie { Name = "Movie", LibraryMemberships = [new() { LibraryId = fixture.LibraryId }] };
        fixture.Context.Add(movie); await fixture.Context.SaveChangesAsync();
        var revision = movie.Revision;
        var path = fixture.Temp.GetPath("existing.mkv");
        var original = await fixture.Files.UpsertAsync(new UpsertMediaFileRequest
        {
            Path = path, MediaLibraryId = fixture.LibraryId, LibraryRootId = fixture.RootId,
            Availability = MediaFileAvailability.Missing,
            FileSize = 1234, Hash = "preserve-hash", Container = "matroska"
        });
        var originalId = original.Id;
        var registered = await fixture.Files.RegisterFileFixtureAsync(movie.Id, path, revision, new MediaFileAttachOptions());
        Assert.Equal(originalId, registered.Id);
        Assert.Equal(MediaFileAvailability.Missing, registered.Availability);
        Assert.Equal(1234, registered.FileSize);
        Assert.Equal("preserve-hash", registered.Hash);
        Assert.Equal("matroska", registered.Container);
        Assert.Equal(fixture.RootId, registered.Discovery?.RootId);

        var currentRevision = await fixture.Context.MediaItems.Where(item => item.Id == movie.Id).Select(item => item.Revision).SingleAsync();
        Assert.True(currentRevision > revision);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => fixture.Files.RegisterFileFixtureAsync(
            movie.Id, fixture.Temp.GetPath("stale.mkv"), revision, new MediaFileAttachOptions()));
        Assert.False(fixture.Context.ChangeTracker.HasChanges());
        Assert.Equal(1, await fixture.Context.MediaFiles.CountAsync());
        Assert.Equal(1, await fixture.Context.VersionParts.CountAsync(part => part.Version.ItemId == movie.Id));
        Assert.Equal(currentRevision, await fixture.Context.MediaItems.Where(item => item.Id == movie.Id).Select(item => item.Revision).SingleAsync());
    }

    [Fact]
    public async Task Invalid_file_registration_does_not_leave_pending_entities_for_later_save()
    {
        using var fixture = await Fixture.CreateAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Files.UpsertAsync(new()
        { Path = fixture.Temp.GetPath("rejected.mkv"), MediaLibraryId = Guid.NewGuid() }));
        Assert.False(fixture.Context.ChangeTracker.HasChanges());
        await fixture.Context.SaveChangesAsync();
        Assert.Empty(await fixture.Context.MediaFiles.ToListAsync());

        var existing = await fixture.Files.UpsertAsync(new()
        { Path = fixture.Temp.GetPath("original.mkv"), MediaLibraryId = fixture.LibraryId, LibraryRootId = fixture.RootId });
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Files.UpsertAsync(new()
        { Id = existing.Id, Path = fixture.Temp.GetPath("rejected-change.mkv"), LibraryRootId = Guid.NewGuid() }));
        Assert.False(fixture.Context.ChangeTracker.HasChanges());
        await fixture.Context.SaveChangesAsync(); fixture.Context.ChangeTracker.Clear();
        var saved = Assert.Single(await fixture.Context.MediaFiles.ToListAsync());
        Assert.Equal(fixture.LibraryId, saved.Discovery?.LibraryId);
        Assert.Equal(fixture.RootId, saved.Discovery?.RootId);
        Assert.Equal(fixture.Temp.GetPath("original.mkv"), saved.Path);
    }

    [Fact]
    public async Task File_system_identity_is_evidence_and_explicit_relocation_cannot_take_another_path()
    {
        using var fixture = await Fixture.CreateAsync();
        UpsertMediaFileRequest Request(string name, Guid? id = null) => new()
        {
            Id = id, MediaLibraryId = fixture.LibraryId, LibraryRootId = fixture.RootId,
            Path = fixture.Temp.GetPath(name), FileIdentity = "same-file-system-id", Hash = "same-content"
        };
        var first = await fixture.Files.UpsertAsync(Request("first.mkv"));
        var second = await fixture.Files.UpsertAsync(Request("second.mkv"));
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first.Id, (await fixture.Files.UpsertAsync(Request("first.mkv"))).Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Files.UpsertAsync(Request("second.mkv", first.Id)));
        Assert.False(fixture.Context.ChangeTracker.HasChanges());
        Assert.Equal(first.Id, (await fixture.Files.UpsertAsync(Request("relocated.mkv", first.Id))).Id);
        fixture.Context.ChangeTracker.Clear();
        Assert.Null(await fixture.Files.GetByPathAsync(fixture.Temp.GetPath("first.mkv")));
        Assert.Equal(second.Id, (await fixture.Files.GetByPathAsync(fixture.Temp.GetPath("second.mkv")))!.Id);
        Assert.Equal(2, await fixture.Context.MediaFiles.CountAsync());
    }

    [Fact]
    public async Task Detaching_owner_never_clears_the_shared_files_separate_media_association()
    {
        using var fixture = await Fixture.CreateAsync();
        var movie = new Movie { Name = "Movie", LibraryMemberships = [new() { LibraryId = fixture.LibraryId }] };
        var other = new Movie { Name = "Other", LibraryMemberships = [new() { LibraryId = fixture.LibraryId }] };
        var main = CreateVideoFile(movie, fixture, "main.mkv", 1920, 1080, MediaFileAvailability.Available);
        var shared = CreateVideoFile(other, fixture, "shared.mkv", 1920, 1080, MediaFileAvailability.Available);
        movie.Versions.Add(MediaVersion.ForFile(main.Id));
        other.Versions.Add(MediaVersion.ForFile(shared.Id));
        main.AttachmentLinks.Add(new FileAttachment { OwnerFile = main, AttachmentFile = shared, Role = MediaFileRole.Other });
        fixture.Context.AddRange(movie, other, main, shared);
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();
        await fixture.Files.DetachFileAsync(movie.Id, main.Id, movie.Revision);
        fixture.Context.ChangeTracker.Clear();
        Assert.Equal(other.Id, await fixture.Context.VersionParts.Where(x => x.FileId == shared.Id)
            .Select(x => x.Version.ItemId).SingleAsync());
        Assert.Equal(shared.Id, (await fixture.Context.FileAttachments.SingleAsync()).AttachmentFileId);
        Assert.False(await fixture.Context.VersionParts.AnyAsync(x => x.FileId == main.Id));
    }

    [Fact]
    public async Task Reprobing_an_alternate_part_preserves_version_identity_labels_order_and_default()
    {
        using var fixture = await Fixture.CreateAsync();
        var movie = new Movie { Name = "Movie", LibraryMemberships = [new() { LibraryId = fixture.LibraryId }] };
        var primary = CreateVideoFile(movie, fixture, "main.mkv", 1920, 1080, MediaFileAvailability.Available);
        var alternate = CreateVideoFile(movie, fixture, "alternate.mkv", 1920, 1080, MediaFileAvailability.Available);
        var mainVersionId = Guid.NewGuid(); var alternateVersionId = Guid.NewGuid();
        movie.ConfigureFileVersion(primary.Id, "Main", "Original", 0, mainVersionId);
        movie.ConfigureFileVersion(alternate.Id, "Alternate", "Extended", 2, alternateVersionId);
        fixture.Context.AddRange(movie, primary, alternate);
        await fixture.Context.SaveChangesAsync();
        var partId = movie.Versions.Single(value => value.Id == alternateVersionId).Parts.Single().Id;
        fixture.Context.ChangeTracker.Clear();

        var observed = new Movie { Name = "Observed" }.WithMediaFile(alternate.Path);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Files.CompleteProbeFixtureAsync(alternate.Id, observed.ToProbeRequest()));
        observed.Id = movie.Id;
        await fixture.Files.CompleteProbeFixtureAsync(alternate.Id, observed.ToProbeRequest());
        fixture.Context.ChangeTracker.Clear();
        var saved = await fixture.Context.Movies.SingleAsync(value => value.Id == movie.Id);
        Assert.Equal(primary.Id, saved.GetDefaultFileId());
        var version = saved.Versions.Single(value => value.Id == alternateVersionId);
        Assert.Equal("Alternate", version.Name);
        Assert.Equal("Extended", version.Edition);
        Assert.Equal(partId, Assert.Single(version.Parts).Id);
        Assert.Equal(2, version.Parts.Single().SortOrder);
        Assert.Equal(2, saved.Versions.Count);
    }

    [Fact]
    public async Task Discovered_file_is_queryable_before_probe_and_failure_keeps_it_unassigned()
    {
        using var fixture = await Fixture.CreateAsync();
        var file = await fixture.Files.UpsertAsync(new UpsertMediaFileRequest
        {
            MediaLibraryId = fixture.LibraryId,
            LibraryRootId = fixture.RootId,
            Path = fixture.Temp.GetPath("broken.mkv"),
            ProbeStatus = MediaFileProbeStatus.Pending
        });

        var pending = await fixture.Files.SearchAsync(new MediaFileQuery
        {
            OnlyUnassigned = true,
            ProbeStatus = MediaFileProbeStatus.Pending,
            Take = 10
        });
        Assert.Equal(file.Id, Assert.Single(pending.Items).Id);

        await fixture.Files.SetProbeStatusAsync(
            file.Id,
            MediaFileProbeStatus.Failed,
            "Invalid container");

        fixture.Context.ChangeTracker.Clear();
        var failed = await fixture.Files.SearchAsync(new MediaFileQuery
        {
            OnlyUnassigned = true,
            ProbeStatus = MediaFileProbeStatus.Failed,
            Take = 10
        });
        var persisted = Assert.Single(failed.Items);

        Assert.Equal("Invalid container", persisted.ProbeError);
        Assert.NotNull(persisted.LastProbeAt);
    }

    [Fact]
    public async Task Completing_probe_attaches_discovered_file_and_transfers_technical_facts()
    {
        using var fixture = await Fixture.CreateAsync();
        var path = fixture.Temp.GetPath("probed.mkv");
        var discovered = await fixture.Files.UpsertAsync(new UpsertMediaFileRequest
        {
            MediaLibraryId = fixture.LibraryId,
            LibraryRootId = fixture.RootId,
            Path = path,
            FileSize = 100,
            ProbeStatus = MediaFileProbeStatus.Pending
        });
        var movie = new Movie { Name = "Probed movie" };
        var assets = new ArtworkAssetStore(fixture.Context);
        var artworkPath = assets.ResolvePath("Images/probed-poster.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(artworkPath)!);
        await File.WriteAllBytesAsync(artworkPath, [0xff, 0xd8, 0xff, 0xe0, 1]);
        using var prepared = await assets.PrepareAsync(artworkPath, "image/jpeg", null, null);
        var observed = new MediaFile
        {
            

            
            Path = path,
            
            FileName = Path.GetFileName(path),
            Extension = ".mkv",
            Container = "matroska",
            FileSize = 200,
            Availability = MediaFileAvailability.Available
        };
        observed.MediaStreams.Add(new VideoStreamInfo
        {
            MediaFile = observed,
            MediaFileId = observed.Id,
            StreamIndex = 0,
            Width = 3840,
            Height = 2160
        });
        movie.SetDefaultFileId(observed.Id);
        movie.Versions.SelectMany(version => version.Parts).Single(part => part.FileId == observed.Id).File = observed;
        foreach (var (attachmentName, role) in new[]
                 {
                     ("probed.zh-CN.srt", MediaFileRole.Subtitle),
                     ("probed.en-US.ass", MediaFileRole.Subtitle)
                 })
        {
            var attachmentPath = fixture.Temp.GetPath(attachmentName);
            var attachment = new MediaFile
            {
                

                
                Path = attachmentPath,
                
                FileName = Path.GetFileName(attachmentPath),
                Extension = Path.GetExtension(attachmentPath),
                Availability = MediaFileAvailability.Available
            };
            observed.AttachmentLinks.Add(new FileAttachment { OwnerFile = observed, OwnerFileId = observed.Id, AttachmentFile = attachment, AttachmentFileId = attachment.Id, Role = role });

        }

        var probe = movie.ToProbeRequest();
        var completed = await fixture.Files.CompleteProbeFixtureAsync(discovered.Id, new MediaProbeRequest
        {
            Media = probe.Media, MediaItemId = probe.MediaItemId, File = probe.File,
            ArtworkFiles = [new() { Path = artworkPath, ImageType = LinkedImageType.Primary, PreparedAsset = prepared }]
        });

        fixture.Context.ChangeTracker.Clear();
        var persisted = await fixture.Context.Movies
            .Include(item => item.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File)
                .ThenInclude(file => file.MediaStreams)
            .Include(item => item.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File)
                .ThenInclude(file => file.AttachmentLinks).ThenInclude(link => link.AttachmentFile)
            .Include(item => item.Artwork)
                .ThenInclude(image => image.Asset)
            .SingleAsync(item => item.Id == completed.Id);


        Assert.Empty(await fixture.Context.LibraryMemberships.Where(x => x.ItemId == persisted.Id).ToArrayAsync());
        var libraryPage = await new MediaLibraryService(fixture.Context).SearchAsync(new MediaLibraryQuery { LibraryId = fixture.LibraryId });
        Assert.Empty(libraryPage.Items);
        var file = Assert.Single(Assert.Single(persisted.Versions).Parts).File;

        Assert.Equal(discovered.Id, file.Id);
        var part = Assert.Single(Assert.Single(persisted.Versions).Parts);
        Assert.Equal(MediaFileAssociationSource.Scan, part.AssociationSource);
        Assert.Equal(MediaOrganizationConfidence.Exact, part.AssociationConfidence);
        Assert.Equal(MediaFileProbeStatus.Succeeded, file.ProbeStatus);
        Assert.Equal("matroska", file.Container);
        Assert.Equal(200, file.FileSize);
        Assert.Equal(file.Id, persisted.GetDefaultFileId());
        Assert.Equal(3840, Assert.IsType<VideoStreamInfo>(Assert.Single(file.MediaStreams)).Width);
        Assert.Equal(2, file.AttachmentLinks.Count);
        Assert.All(file.AttachmentLinks, attachment =>
        {
            Assert.Equal(MediaFileRole.Subtitle, attachment.Role);
            Assert.Equal(file.Id, attachment.OwnerFileId);

            Assert.Equal(attachment.AttachmentFileId, attachment.AttachmentFile.Id);
        });
        var artwork = Assert.Single(persisted.Artwork);
        Assert.Equal(LinkedImageType.Primary, artwork.ImageType);
        Assert.Equal(Path.GetFullPath(artworkPath), artwork.Asset.Path);
        Assert.Empty(await fixture.Context.LinkedImages.ToListAsync());

        var playback = Assert.Single(await fixture.Files.GetPlaybackItemsByPathsAsync([path]));
        Assert.Equal(file.Id, playback.MediaFileId);
        Assert.Equal(2, playback.Attachments.Count);
        Assert.All(playback.Attachments, attachment =>
        {
            Assert.Equal(file.Id, attachment.OwnerFileId);
            Assert.Equal(MediaFileRole.Subtitle, attachment.Role);
        });
        var attachmentIds = file.AttachmentLinks.Select(link => link.Id).Order().ToArray();
        fixture.Context.ChangeTracker.Clear();
        await fixture.Files.CompleteProbeFixtureAsync(discovered.Id, probe);
        fixture.Context.ChangeTracker.Clear();
        Assert.Equal(attachmentIds, (await fixture.Context.FileAttachments
            .Where(link => link.OwnerFileId == discovered.Id).Select(link => link.Id).ToListAsync()).Order());
        Assert.Equal(3, await fixture.Context.MediaFiles.CountAsync(candidate => !candidate.LinkedImages.Any()));
        var otherPath = fixture.Temp.GetPath("another-main.mkv");
        var otherFile = await fixture.Files.UpsertAsync(new UpsertMediaFileRequest
        {
            Path = otherPath, MediaLibraryId = fixture.LibraryId, LibraryRootId = fixture.RootId
        });
        await fixture.Files.CompleteProbeFixtureAsync(otherFile.Id, new MediaProbeRequest
        {
            Media = probe.Media,
            File = new MediaFileProbeResult { Path = otherPath, Attachments = probe.File.Attachments }
        });
        fixture.Context.ChangeTracker.Clear();
        Assert.Equal(4, await fixture.Context.FileAttachments.CountAsync());
        Assert.Equal(2, await fixture.Context.FileAttachments.Select(link => link.AttachmentFileId).Distinct().CountAsync());
        Assert.Equal(4, await fixture.Context.MediaFiles.CountAsync(candidate => !candidate.LinkedImages.Any()));
    }

    [Fact]
    public async Task Discovery_creates_uncollected_provisional_media_before_probe()
    {
        using var fixture = await Fixture.CreateAsync();
        var file = await fixture.Files.UpsertAsync(new UpsertMediaFileRequest
        {
            MediaLibraryId = fixture.LibraryId,
            LibraryRootId = fixture.RootId,
            Path = fixture.Temp.GetPath("visible-before-probe.mkv"),
            ProbeStatus = MediaFileProbeStatus.Pending
        });

        var provisional = await fixture.Files.EnsureProvisionalMediaAsync(file.Id);
        Assert.NotNull(provisional);
        Assert.Equal(MediaIdentificationStatus.Provisional, provisional.IdentificationStatus);
        Assert.Equal(MediaMetadataStatus.NotStarted, provisional.MetadataStatus);

        Assert.Equal(provisional.Id, (await fixture.Files.EnsureProvisionalMediaAsync(file.Id))!.Id);
        Assert.Equal(1, await fixture.Context.MediaItems.CountAsync());

        Assert.Empty(await fixture.Context.LibraryMemberships.ToArrayAsync());
        Assert.Empty((await new MediaLibraryService(fixture.Context)
            .SearchAsync(new MediaLibraryQuery { LibraryId = fixture.LibraryId })).Items);
        Assert.Equal(provisional.Id, Assert.Single((await new MediaLibraryService(fixture.Context)
            .SearchAsync(new MediaLibraryQuery { OnlyUnmanaged = true })).Items).Id);

        await fixture.Files.SetProbeStatusAsync(file.Id, MediaFileProbeStatus.Failed, "bad container");
        fixture.Context.ChangeTracker.Clear();
        var persisted = await fixture.Context.Movies
            
            .SingleAsync(item => item.Id == provisional.Id);
        Assert.Equal(MediaIdentificationStatus.Provisional, persisted.IdentificationStatus);
        Assert.Equal(file.Id, Assert.Single(Assert.Single(persisted.Versions).Parts).FileId);
    }

    [Fact]
    public async Task Explicit_attachment_shares_the_file_without_rewriting_physical_ownership()
    {
        using var fixture = await Fixture.CreateAsync();
        var first = new Movie { Name = "First", LibraryMemberships = [new() { LibraryId = fixture.LibraryId }] };
        var second = new Movie { Name = "Second", LibraryMemberships = [new() { LibraryId = fixture.LibraryId }] };
        fixture.Context.Movies.AddRange(first, second);
        await fixture.Context.SaveChangesAsync();
        var file = await fixture.Files.UpsertAsync(new UpsertMediaFileRequest
        {
            MediaLibraryId = fixture.LibraryId,
            LibraryRootId = fixture.RootId,
            Path = fixture.Temp.GetPath("shared.mkv"),
            Availability = MediaFileAvailability.Available
        });

        var originalRevision = first.Revision;
        await fixture.Files.AttachFileAsync(first.Id, file.Id, originalRevision, new MediaFileAttachOptions
        {
            VersionLabel = "4K HDR",
            EditionName = "Director's Cut",
            PartIndex = 1,
            Source = MediaFileAssociationSource.User
        });
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => fixture.Files.AttachFileAsync(
            first.Id, file.Id, originalRevision, new MediaFileAttachOptions { VersionLabel = "Stale edit" }));
        Assert.False(fixture.Context.ChangeTracker.HasChanges());
        await fixture.Files.AttachFileAsync(
            second.Id,
            file.Id,
            second.Revision,
            new MediaFileAttachOptions
            {
                VersionLabel = "Combined feature",
                Source = MediaFileAssociationSource.Scan,
                Confidence = MediaOrganizationConfidence.Low
            });

        fixture.Context.ChangeTracker.Clear();
        var persisted = await fixture.Context.MediaFiles.AsNoTracking().SingleAsync(value => value.Id == file.Id);

        var version = await fixture.Context.MediaVersions.AsNoTracking().SingleAsync(value => value.ItemId == first.Id);
        Assert.Equal("4K HDR", version.Name);
        Assert.Equal("Director's Cut", version.Edition);
        Assert.Equal(1, Assert.Single(version.Parts).SortOrder);
        Assert.Equal(MediaFileAssociationSource.User, version.Parts.Single().AssociationSource);
        Assert.Equal(MediaOrganizationConfidence.Exact, version.Parts.Single().AssociationConfidence);
        var secondPart = await fixture.Context.VersionParts.SingleAsync(part => part.Version.ItemId == second.Id);
        Assert.Equal(MediaFileAssociationSource.Scan, secondPart.AssociationSource);
        Assert.Equal(MediaOrganizationConfidence.Low, secondPart.AssociationConfidence);
        Assert.Equal(file.Id, (await fixture.Files.SelectPlaybackFileAsync(second.Id))!.Id);
        Assert.Equal(file.Id, Assert.Single((await fixture.Files.SearchAsync(new MediaFileQuery
        {
            MediaItemId = first.Id,
            Take = 10
        })).Items).Id);

        await fixture.Files.DetachFileAsync(first.Id, file.Id, (await fixture.Context.MediaItems.AsNoTracking().SingleAsync(x => x.Id == first.Id)).Revision);
        fixture.Context.ChangeTracker.Clear();

        Assert.Equal(file.Id, (await fixture.Files.SelectPlaybackFileAsync(second.Id))!.Id);
        Assert.Null(await fixture.Files.SelectPlaybackFileAsync(first.Id));
    }

    [Fact]
    public async Task Unassigned_file_can_be_attached_and_selected_as_preferred()
    {
        using var fixture = await Fixture.CreateAsync();
        var item = new Movie { Name = "Movie", LibraryMemberships = [new() { LibraryId = fixture.LibraryId }] };
        fixture.Context.Movies.Add(item);
        await fixture.Context.SaveChangesAsync();
        var file = await fixture.Files.UpsertAsync(new UpsertMediaFileRequest
        {
            MediaLibraryId = fixture.LibraryId,
            LibraryRootId = fixture.RootId,
            Path = fixture.Temp.GetPath("movie.mkv")
        });


        await fixture.Files.AttachFileAsync(item.Id, file.Id, item.Revision);
        var attached = await fixture.Context.MediaItems.AsNoTracking().Include(value => value.Versions).SingleAsync(value => value.Id == item.Id);
        await fixture.Files.SetDefaultVersionAsync(item.Id, attached.Versions.Single().Id, attached.Revision);

        fixture.Context.ChangeTracker.Clear();
        var reloaded = await fixture.Context.Movies.SingleAsync();
        Assert.Equal(file.Id, reloaded.GetDefaultFileId());
        Assert.Equal(file.Id, Assert.Single(Assert.Single(reloaded.Versions).Parts).FileId);
    }

    [Fact]
    public async Task Explicit_cross_library_file_participation_preserves_storage_and_inclusion()
    {
        using var fixture = await Fixture.CreateAsync();
        var otherLibrary = new MediaLibrary { Name = "Other", ItemKind = MediaItemKind.Movie };
        var item = new Movie { Name = "Other movie",
            LibraryMemberships = [new LibraryMembership { Library = otherLibrary, LibraryId = otherLibrary.Id }] };
        fixture.Context.AddRange(otherLibrary, item);
        await fixture.Context.SaveChangesAsync();
        var file = await fixture.Files.UpsertAsync(new UpsertMediaFileRequest
        {
            MediaLibraryId = fixture.LibraryId,
            LibraryRootId = fixture.RootId,
            Path = fixture.Temp.GetPath("foreign.mkv")
        });

        await fixture.Files.AttachFileAsync(item.Id, file.Id, item.Revision);
        fixture.Context.ChangeTracker.Clear();
        var storedFile = await fixture.Context.MediaFiles.SingleAsync(x => x.Id == file.Id);
        Assert.Equal(fixture.LibraryId, storedFile.Discovery?.LibraryId);
        Assert.Equal(fixture.RootId, storedFile.Discovery?.RootId);

        Assert.Equal(file.Id, await fixture.Context.VersionParts.Where(x => x.Version.ItemId == item.Id)
            .Select(x => x.FileId).SingleAsync());
        Assert.Equal(otherLibrary.Id, await fixture.Context.LibraryMemberships.Where(x => x.ItemId == item.Id)
            .Select(x => x.LibraryId).SingleAsync());
    }

    [Fact]
    public async Task Missing_preferred_file_falls_back_to_best_available_video()
    {
        using var fixture = await Fixture.CreateAsync();
        var item = new Movie { Name = "Movie", LibraryMemberships = [new() { LibraryId = fixture.LibraryId }] };
        var preferred = CreateVideoFile(item, fixture, "preferred.mkv", 1920, 1080, MediaFileAvailability.Missing);
        var hd = CreateVideoFile(item, fixture, "hd.mkv", 1920, 1080, MediaFileAvailability.Available);
        var uhd = CreateVideoFile(item, fixture, "uhd.mkv", 3840, 2160, MediaFileAvailability.Available);
        fixture.Context.Add(preferred);
        fixture.Context.Add(hd);
        fixture.Context.Add(uhd);
        item.SetDefaultFileId(preferred.Id);
        item.Versions.Add(MediaVersion.ForFile(hd.Id, isDefault: false));
        item.Versions.Add(MediaVersion.ForFile(uhd.Id, isDefault: false));
        fixture.Context.Movies.Add(item);
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        var selected = await fixture.Files.SelectPlaybackFileAsync(item.Id);

        Assert.NotNull(selected);
        Assert.Equal(uhd.Id, selected.Id);
    }

    [Fact]
    public async Task Promoted_embedded_metadata_records_its_source_and_reprobe_does_not_overwrite_media()
    {
        using var fixture = await Fixture.CreateAsync();
        var item = new Movie { Name = string.Empty, LibraryMemberships = [new() { LibraryId = fixture.LibraryId }] };
        var file = CreateVideoFile(item, fixture, "metadata.mkv", 1920, 1080, MediaFileAvailability.Available);
        fixture.Context.Add(file);
        item.Versions.Add(MediaVersion.ForFile(file.Id));
        fixture.Context.Movies.Add(item);
        await fixture.Context.SaveChangesAsync();

        await fixture.Files.PromoteMetadataAsync(file.Id, new PromoteFileMetadataRequest
        {
            MediaItemId = item.Id,
            ExpectedRevision = item.Revision,
            Name = "Embedded title",
            SourceKind = MetadataSourceKind.EmbeddedTag
        });
        await fixture.Files.UpsertAsync(new UpsertMediaFileRequest
        {
            Id = file.Id,
            MediaLibraryId = fixture.LibraryId,
            LibraryRootId = fixture.RootId,
            Path = file.Path,
            EmbeddedMetadataJson = "{\"title\":\"Changed tag\"}"
        });

        fixture.Context.ChangeTracker.Clear();
        var media = await fixture.Context.Movies.Include(value => value.MetadataFieldSources).SingleAsync();
        Assert.Equal("Embedded title", media.Name);
        Assert.Equal(
            MetadataSourceKind.EmbeddedTag,
            media.MetadataFieldSources.Single(source => source.Field == MetadataField.Name).SourceKind);
    }

    [Fact]
    public async Task Reprobe_updates_file_facts_without_overwriting_identified_media_fields()
    {
        using var fixture = await Fixture.CreateAsync();
        var item = new Movie
        {
            Name = "Manual title",
            Overview = "Manual overview",
            LibraryMemberships = [new() { LibraryId = fixture.LibraryId }]
        };
        var file = CreateVideoFile(
            item,
            fixture,
            "reprobe.mkv",
            1920,
            1080,
            MediaFileAvailability.Available);
        fixture.Context.Add(file);
        item.SetDefaultFileId(file.Id);
        fixture.Context.Movies.Add(item);
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        var probeResult = new Movie
        {
            Id = item.Id,
            Name = "Embedded replacement",
            Overview = "Embedded replacement overview"
        }.WithMediaFile(
            file.Path,
            container: "matroska",
            fileSize: 4_096,
            availability: MediaItemAvailability.Available)
            .WithStream(new VideoStreamInfo
            {
                StreamIndex = 0,
                Codec = "hevc",
                Width = 3840,
                Height = 2160
            });

        await fixture.Files.CompleteProbeFixtureAsync(file.Id, probeResult.ToProbeRequest());

        fixture.Context.ChangeTracker.Clear();
        var persisted = await fixture.Context.Movies
            .AsNoTracking()
            .Include(media => media.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File).ThenInclude(file => file.MediaStreams)
            .SingleAsync(media => media.Id == item.Id);
        Assert.Equal("Manual title", persisted.Name);
        Assert.Equal("Manual overview", persisted.Overview);
        var persistedFile = Assert.Single(Assert.Single(persisted.Versions).Parts).File;
        Assert.Equal("matroska", persistedFile.Container);
        Assert.Equal(4_096, persistedFile.FileSize);
        Assert.Equal("hevc", Assert.Single(persistedFile.MediaStreams).Codec);
        Assert.Equal(MediaFileProbeStatus.Succeeded, persistedFile.ProbeStatus);
        Assert.NotNull(persistedFile.LastProbeAt);
    }

    private static MediaFile CreateVideoFile(
        MediaItem item,
        Fixture fixture,
        string name,
        int width,
        int height,
        MediaFileAvailability availability)
    {
        var path = fixture.Temp.GetPath(name);
        var file = new MediaFile
        {
            

            Discovery = new FileDiscoveryState { LibraryId = fixture.LibraryId, RootId = fixture.RootId },
            Path = path,
            
            FileName = name,
            Extension = ".mkv",
            Availability = availability
        };
        file.MediaStreams.Add(new VideoStreamInfo
        {
            MediaFile = file,
            MediaFileId = file.Id,
            StreamIndex = 0,
            Width = width,
            Height = height
        });
        return file;
    }

    private sealed class Fixture : IDisposable
    {
        private Fixture(TempDirectory temp, KoukeiDbContext context, Guid libraryId, Guid rootId)
        {
            Temp = temp;
            Context = context;
            LibraryId = libraryId;
            RootId = rootId;
            Files = new MediaFileService(context);
        }

        public TempDirectory Temp { get; }
        public KoukeiDbContext Context { get; }
        public MediaFileService Files { get; }
        public Guid LibraryId { get; }
        public Guid RootId { get; }

        public static async Task<Fixture> CreateAsync()
        {
            var temp = new TempDirectory();
            var databasePath = temp.GetPath("test.db");
            await SqliteTestDatabase.EnsureReadyAsync(databasePath);
            var context = SqliteTestDatabase.CreateContext(databasePath);
            var library = new MediaLibrary { Name = "Movies", ItemKind = MediaItemKind.Movie };
            var rootPath = temp.GetPath("");
            Directory.CreateDirectory(rootPath);
            var root = new MediaLibraryRoot
            {
                MediaLibrary = library,
                Name = "Movies",
                Path = rootPath
                
            };
            context.AddRange(library, root);
            await context.SaveChangesAsync();
            return new Fixture(temp, context, library.Id, root.Id);
        }

        public void Dispose()
        {
            Context.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Temp.Dispose();
        }
    }
}
