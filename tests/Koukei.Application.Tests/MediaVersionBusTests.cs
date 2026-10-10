using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Application.Tests;

public sealed class MediaVersionBusTests
{
    [Fact]
    public async Task Recently_opened_cards_use_projected_credits_and_preserve_order_and_exclusion()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("recent-card-projection");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var movies = Enumerable.Range(0, 3).Select(index => new Movie { Name = "Same",
            RelatedPeople = [new() { Person = new() { Name = "Identity" }, Role = Koukei.Data.Enums.RoleKind.Artist, CreditedAs = $"Credit {index}" }] }).ToArray();
        var excluded = new MediaFile { Path = Path.Combine(directory.Path, "excluded.mkv"),
            Availability = Koukei.Data.Enums.MediaFileAvailability.Excluded };
        movies[2].Versions.Add(MediaVersion.ForFile(excluded.Id));
        db.Add(excluded); db.AddRange(movies);
        foreach (var pair in movies.Select((movie, index) => (movie, index)))
            db.UserMediaStates.Add(new() { ItemId = pair.movie.Id, LastOpenedAt = DateTimeOffset.UnixEpoch.AddDays(pair.index) });
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var cards = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetRecentlyOpenedAsync(3, token);
        Assert.Equal(new[] { movies[1].Id, movies[0].Id }, cards.Select(card => card.Id));
        Assert.Equal(new[] { "Credit 1", "Credit 0" }, cards.Select(card => card.Artist));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Card_projection_matches_complete_entity_mapping_for_files_streams_and_user_state()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("card-projection-parity");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var file = new MediaFile { Path = Path.Combine(directory.Path, "movie.mkv"), FileSize = 1024, Container = "matroska",
            MediaStreams = [new VideoStreamInfo { StreamIndex = 0, Duration = 120, Codec = "h264", CodecProfile = "high",
                Width = 1920, Height = 1080, FrameRate = 24, PixelFormat = "yuv420p", Rotation = 90, BitRate = 10000,
                IsDefault = true, Language = "en", Title = "Video" },
                new AudioStreamInfo { StreamIndex = 1, Duration = 120, Codec = "aac", Channels = 2, SampleRate = 48000,
                    BitDepth = 16, ChannelLayout = "stereo", Title = "Audio" },
                new SubtitleStreamInfo { StreamIndex = 2, Codec = "srt", Language = "zh", IsForced = true }] };
        file.AttachmentLinks.Add(new() { Role = Koukei.Data.Enums.MediaFileRole.Subtitle,
            AttachmentFile = new() { Path = Path.Combine(directory.Path, "movie.srt") } });
        var version = MediaVersion.ForFile(file.Id);
        version.UserState = new() { PartId = version.Parts.Single().Id, PlaybackPositionTicks = 100000 };
        var movie = new Movie { Name = "Parity", Overview = " Overview ", ProductionYear = 2024,
            Versions = [version], Membership = MediaMembership.ForParent(new MovieSeries { Name = "Collection" }),
            RelatedPeople = [new() { Person = new() { Name = "Identity" }, Role = Koukei.Data.Enums.RoleKind.Artist,
                CreditedAs = "Credit", RoleName = "Work" }],
            LibraryMemberships = [new() { Library = new() { Name = "Library" } }] };
        movie.Images.Add(new() { ImageType = Koukei.Data.Enums.LinkedImageType.Thumb,
            MediaFile = new() { Path = Path.Combine(directory.Path, "thumb.jpg") } });
        db.Add(file); db.Add(movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var service = scope.ServiceProvider.GetRequiredService<Koukei.Data.Services.MediaLibraryService>();
        var projection = Assert.Single((await service.SearchAsync(new() { Kind = Koukei.Data.Enums.MediaItemKind.Movie }, token)).Items);
        var entity = await service.GetAsync(movie.Id, cancellationToken: token);
        var state = new UserMediaState { ItemId = movie.Id, IsFavorite = true, UserRating = 8, PlayCount = 3,
            LastOpenedAt = DateTimeOffset.UnixEpoch, LastPlayedAt = DateTimeOffset.UnixEpoch.AddDays(1) };
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(MediaBusMapper.ToBusItem(entity!, state)),
            System.Text.Json.JsonSerializer.Serialize(MediaBusMapper.ToBusItem(projection, state)));
    }

    [Fact]
    public async Task Episode_cards_distinguish_direct_series_membership_from_a_season_with_the_same_name()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("episode-card-parents");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var series = new Koukei.Data.Entities.Video.TV.TvSeries { Name = "Same" };
        var season = new Koukei.Data.Entities.Video.TV.TvSeason { Name = "Same", Membership = MediaMembership.ForParent(series) };
        var inSeason = new Koukei.Data.Entities.Video.TV.TvEpisode { Name = "Episode", Membership = MediaMembership.ForParent(season) };
        var direct = new Koukei.Data.Entities.Video.TV.TvEpisode { Name = "Episode", Membership = MediaMembership.ForParent(series) };
        db.AddRange(inSeason, direct); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var page = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().SearchAsync(
            new() { Kind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.TvEpisode }, token);
        var episodes = page.Items.Where(item => item.Id == inSeason.Id || item.Id == direct.Id).ToArray();
        Assert.Equal(2, episodes.Length);
        Assert.All(episodes, item => Assert.Equal(series.Id, item.CollectionId));
        Assert.Equal(season.Id, episodes.Single(item => item.Id == inSeason.Id).SeasonId);
        Assert.Null(episodes.Single(item => item.Id == direct.Id).SeasonId);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Image_cards_read_dimensions_from_the_selected_file_in_a_fresh_context()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("image-card-dimensions");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var primary = new MediaFile { Path = Path.Combine(directory.Path, "main.png"),
            ImageInfo = [new() { Width = 3200, Height = 1800 }] };
        var alternate = new MediaFile { Path = Path.Combine(directory.Path, "alternate.png"),
            ImageInfo = [new() { Width = 640, Height = 480 }] };
        var picture = new Koukei.Data.Entities.Image.Image { Name = "Picture",
            Versions = [MediaVersion.ForFile(primary.Id), MediaVersion.ForFile(alternate.Id, false)] };
        db.AddRange(primary, alternate, picture); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var card = Assert.Single((await bus.SearchAsync(new() { Kind = MediaLibraryItemKind.Image }, token)).Items);
        Assert.Equal(primary.Id, card.MediaFileId);
        Assert.Equal(3200, card.Width); Assert.Equal(1800, card.Height);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Technical_file_read_does_not_require_or_infer_a_work_identity()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("technical-file");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var file = new MediaFile { Path = Path.Combine(directory.Path, "same.mkv"), Container = "matroska" };
        file.MediaStreams.Add(new VideoStreamInfo { StreamIndex = 0, Codec = "h264", Width = 1920 });
        db.Add(file); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var result = await bus.GetTechnicalDetailsAsync(file.Id, token);
        Assert.NotNull(result); Assert.Equal(file.Id, result.Id); Assert.Equal(file.Path, result.Path);
        Assert.Null(result.MediaItemId); Assert.Equal(1920, Assert.Single(result.Streams).Width);
        Assert.Null(await bus.GetTechnicalDetailsAsync(Guid.NewGuid(), token));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Work_without_playback_can_manage_metadata_document_through_bus()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("metadata-document");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var movie = new Movie { Name = "Metadata only" };
        db.Add(movie); await db.SaveChangesAsync(token);
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var document = await bus.RegisterFileFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>(), movie.Id, Path.Combine(directory.Path, "movie.nfo"),
            MediaFileRole.Metadata, cancellationToken: token);
        Assert.Equal(MediaFileRole.Metadata, document.Role);
        Assert.Null(document.VersionPartId);
        Assert.Null(document.OwnerFileId);
        var detail = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(movie.Id, token);
        Assert.Equal(document.Id, Assert.Single(detail!.Files).Id);
        Assert.Equal(MediaFileRole.Metadata, detail.Files[0].Role);
        Assert.Empty((await bus.SearchFilesAsync(new() { OnlyUnassigned = true }, token)).Items);
        var inventory = Assert.Single((await bus.SearchFilesAsync(new() { Take = 60 }, token)).Items);
        Assert.Equal(movie.Id, inventory.MediaItemId);
        await bus.DetachFileAsync(movie.Id, document.Id, detail.Revision, token);
        var detached = Assert.Single((await bus.SearchFilesAsync(new() { OnlyUnassigned = true }, token)).Items);
        Assert.Equal(document.Id, detached.Id);
        Assert.Empty(detached.Roles);
        Assert.Equal(MediaFileRole.Other, detached.Role);
        Assert.Null(detached.MediaItemId);
    }

    [Fact]
    public async Task Reimport_resolves_version_ownership_without_reprobing_curated_media()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("version-reimport");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var path = Path.Combine(directory.Path, "movie.mkv");
        var first = await bus.ImportFileFixtureAsync(MediaImportRequestFactory.Create("Original", path,
            MediaLibraryItemKind.Video, MediaLibraryCategory.Movie, fileSize: 123), cancellationToken: token);
        var second = await bus.ImportFileFixtureAsync(MediaImportRequestFactory.Create("Replacement", path,
            MediaLibraryItemKind.Video, MediaLibraryCategory.Movie, fileSize: 456), rejectDuplicatePath: false, cancellationToken: token);
        Assert.Equal(first.Id, second.Id);
        var preflight = await scope.ServiceProvider.GetRequiredService<IMediaImportBus>()
            .PreflightAsync(new() { Paths = [path] }, token);
        Assert.Equal(first.Id, Assert.Single(preflight.Matches).MediaItemId);
        Assert.Equal("Original", second.Name);
        Assert.NotNull(second.MediaFileId);
        Assert.Equal(first.MediaFileId, second.MediaFileId);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var physical = await db.MediaFiles.SingleAsync(token);
        Assert.Equal(physical.Id, second.MediaFileId);

        Assert.Equal(123, physical.FileSize);
        Assert.Equal(1, await db.MediaItems.CountAsync(token));
        Assert.Equal(1, await db.VersionParts.CountAsync(token));
        await bus.RefreshFileFactsAsync([new()
        {
            OriginalConfirmation = await bus.ReadProbeConfirmationAsync(physical.Id, first.Id, cancellationToken: token),
            MediaItemId = first.Id,
            ProbeResult = new() { Path = path, FileSize = 789 }
        }], token);
        db.ChangeTracker.Clear();
        Assert.Equal(789, (await db.MediaFiles.SingleAsync(token)).FileSize);
        Assert.Equal(1, await db.MediaItems.CountAsync(token));
        Assert.Equal(1, await db.VersionParts.CountAsync(token));
        var original = await bus.ReadProbeConfirmationAsync(physical.Id, first.Id, cancellationToken: token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.RefreshFileFactsAsync([new()
        {
            OriginalConfirmation = original,
            MediaItemId = Guid.NewGuid(), ProbeResult = new() { Path = path, FileSize = 999 }
        }], token));
        Assert.Equal(789, (await db.MediaFiles.SingleAsync(token)).FileSize);
    }

    [Fact]
    public async Task Explicit_playback_preserves_shared_file_version_identity_order_state_and_missing_parts()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("version-playback");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var movie = new Movie { Name = "Same" }; var other = new Movie { Name = "Same" };
        var shared = new MediaFile { Path = "shared.mkv", 
            };
        var missing = new MediaFile { Path = "missing.mkv" , Availability = Koukei.Data.Enums.MediaFileAvailability.Missing };
        var first = MediaVersion.ForFile(shared.Id); first.Name = "Same";
        var lastPart = new VersionPart { FileId = missing.Id, SortOrder = 1 }; first.Parts.Add(lastPart);
        var second = MediaVersion.ForFile(shared.Id, false); second.Name = "Same";
        first.UserState = new() { Part = first.Parts.Single(part => part.SortOrder == 0), PlaybackPositionTicks = TimeSpan.FromMinutes(3).Ticks };
        second.UserState = new() { Part = second.Parts.Single(), PlaybackPositionTicks = TimeSpan.FromMinutes(8).Ticks };
        movie.Versions.Add(first); movie.Versions.Add(second);
        other.Versions.Add(MediaVersion.ForFile(shared.Id));
        db.AddRange(movie, other, shared, missing); await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var firstParts = await bus.GetVersionPlaybackAsync(movie.Id, first.Id, token);
        var inventory = await bus.SearchFilesAsync(new() { Take = 10 }, token);
        Assert.Null(inventory.Items.Single(file => file.Id == shared.Id).MediaItemId);
        Assert.Equal(MediaFileRole.Playable, inventory.Items.Single(file => file.Id == shared.Id).Role);
        Assert.Equal([MediaFileRole.Playable], inventory.Items.Single(file => file.Id == shared.Id).Roles);
        Assert.Equal(movie.Id, inventory.Items.Single(file => file.Id == missing.Id).MediaItemId);
        Assert.All(inventory.Items, file => Assert.Null(file.VersionPartId));
        Assert.Equal(new[] { shared.Id, missing.Id }, firstParts.Select(part => part.MediaFileId));
        Assert.All(firstParts, part => Assert.Equal(first.Id, part.VersionId));
        Assert.Equal(MediaAvailability.Missing, firstParts[1].Availability);
        Assert.Null(firstParts[1].PlaybackPosition);
        Assert.Equal(TimeSpan.FromMinutes(3), firstParts[0].PlaybackPosition);
        var alternate = await bus.GetPartPlaybackAsync(movie.Id, second.Parts.Single().Id, token);
        Assert.Equal(shared.Id, alternate.MediaFileId);
        Assert.Equal(second.Id, alternate.VersionId);
        Assert.Equal(TimeSpan.FromMinutes(8), alternate.PlaybackPosition);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => bus.GetPartPlaybackAsync(other.Id, alternate.VersionPartId!.Value, token));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => bus.GetVersionPlaybackAsync(other.Id, first.Id, token));
        var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var detail = await library.GetDetailAsync(movie.Id, token);
        Assert.Equal(3, detail!.Files.Count);
        Assert.Equal(new[] { first.Id, second.Id }.Order(), detail.Files.Where(file => file.Id == shared.Id)
            .Select(file => file.VersionId!.Value).Order());
        var sharedDetail = await library.GetDetailAsync(other.Id, token);
        Assert.Equal(shared.Path, sharedDetail!.Path);
        var sharedFile = Assert.Single(sharedDetail!.Files);
        Assert.Equal(shared.Id, sharedFile.Id);
        Assert.Equal(other.Id, sharedFile.MediaItemId);
        Assert.Equal(other.Versions.Single().Id, sharedFile.VersionId);
        Assert.Equal(MediaFileRole.Playable, sharedFile.Role);
        var playlist = new Playlist { Name = "Shared files", Items =
            [new() { ItemId = movie.Id }, new() { ItemId = other.Id, SortOrder = 1 }] };
        db.Add(playlist); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var playlistDetail = await scope.ServiceProvider.GetRequiredService<IPlaylistBus>().GetAsync(playlist.Id, token);
        Assert.Equal(new[] { movie.Id, other.Id }, playlistDetail!.Items.Select(entry => entry.MediaId));
        Assert.All(playlistDetail.Items, entry => Assert.Equal(shared.Path, entry.Path));
        var ambiguousPath = Path.Combine(directory.Path, "ambiguous.srt");
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.RegisterFileFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>(), movie.Id,
            ambiguousPath, MediaFileRole.Subtitle, cancellationToken: token));
        Assert.False(await db.MediaFiles.AnyAsync(file => file.Path == ambiguousPath, token));
        var selectedSubtitle = await bus.RegisterFileFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>(), movie.Id, ambiguousPath,
            MediaFileRole.Subtitle, missing.Id, token);
        Assert.Equal(missing.Id, selectedSubtitle.OwnerFileId);
        var subtitle = await bus.RegisterFileFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>(), other.Id, Path.Combine(directory.Path, "shared.srt"),
            MediaFileRole.Subtitle, cancellationToken: token);
        Assert.Equal(shared.Id, subtitle.OwnerFileId);
        Assert.Equal(other.Id, subtitle.MediaItemId);
        var storedLink = await db.FileAttachments.AsNoTracking().SingleAsync(link =>
            link.OwnerFileId == shared.Id && link.AttachmentFileId == subtitle.Id, token);
        Assert.Equal(storedLink.Id, subtitle.AttachmentLinkId);
        Assert.Equal(storedLink.Id, Assert.Single((await bus.GetPartPlaybackAsync(movie.Id,
            second.Parts.Single().Id, token)).Attachments).AttachmentLinkId);
        var repeated = await bus.RegisterFileFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>(), other.Id, Path.Combine(directory.Path, "shared.srt"),
            MediaFileRole.Subtitle, shared.Id, token);
        Assert.Equal(subtitle.AttachmentLinkId, repeated.AttachmentLinkId);
        Assert.Equal(subtitle.Id, Assert.Single((await bus.GetPartPlaybackAsync(movie.Id,
            second.Parts.Single().Id, token)).Attachments).Id);
        var alternateUse = await bus.RegisterFileFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>(), movie.Id, Path.Combine(directory.Path, "shared.srt"),
            MediaFileRole.Other, missing.Id, token);
        Assert.Equal(subtitle.Id, alternateUse.Id);
        Assert.NotEqual(subtitle.AttachmentLinkId, alternateUse.AttachmentLinkId);
        var multiUse = (await bus.SearchFilesAsync(new() { Take = 100 }, token)).Items.Single(file => file.Id == subtitle.Id);
        Assert.Equal([MediaFileRole.Subtitle, MediaFileRole.Other], multiUse.Roles);
        Assert.Equal(MediaFileRole.Other, multiUse.Role);
        Assert.Null(multiUse.MediaItemId);
        var perWork = (await library.GetDetailAsync(movie.Id, token))!.Files.Where(file => file.Id == subtitle.Id).ToArray();
        Assert.Equal(2, perWork.Length);
        Assert.Equal(new[] { subtitle.AttachmentLinkId, alternateUse.AttachmentLinkId }.Order(),
            perWork.Select(file => file.AttachmentLinkId).Order());
        Assert.All(perWork, file => Assert.Equal([file.Role], file.Roles));
        foreach (var role in new[] { MediaFileRole.Metadata, MediaFileRole.Other })
        {
            var attachment = await bus.RegisterFileFixtureAsync(scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>(), other.Id, Path.Combine(directory.Path, role + ".txt"),
                role, role == MediaFileRole.Metadata ? null : shared.Id, token);
            Assert.Equal(shared.Id, attachment.OwnerFileId);
            Assert.Equal(role, attachment.Role);
            Assert.Null(attachment.AssociationSource);
            Assert.Null(attachment.AssociationConfidence);
            db.ChangeTracker.Clear();
            var physical = await db.MediaFiles.SingleAsync(file => file.Id == attachment.Id, token);

            Assert.Equal(attachment.Id, physical.Id);
            Assert.True(await db.FileAttachments.AnyAsync(link => link.OwnerFileId == shared.Id &&
                link.AttachmentFileId == attachment.Id && link.Role == (Koukei.Data.Enums.MediaFileRole)role, token));
        }
    }

}

