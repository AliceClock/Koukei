using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MediaImportServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_imports_share_one_sidecar_and_detaching_one_owner_preserves_other_playback(bool preexisting)
    {
        await using var database = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(database.Context);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var subtitlePath = Path.Combine(root, "shared.srt");
        if (preexisting)
            await new MediaFileService(database.Context).UpsertAsync(new UpsertMediaFileRequest
            {
                Path = subtitlePath, FileSize = 321,
                Hash = "existing-hash", Availability = MediaFileAvailability.Available,
                ProbeStatus = MediaFileProbeStatus.Failed, ProbeError = "existing-probe-error"
            });
        foreach (var name in new[] { "first", "second" })
        {
            var result = await imports.CommitPreparedAsync(new DirectMediaImportRequest
            {
                Probe = new MediaProbeRequest
                {
                    Media = new MediaItemProbeMetadata { Kind = MediaItemKind.Movie, Name = name },
                    File = new MediaFileProbeResult
                    {
                        Path = Path.Combine(root, name + ".mkv"), Extension = ".mkv",
                        Attachments = [new MediaAttachmentFileProbeResult { Path = subtitlePath, Role = MediaFileRole.Subtitle }]
                    }
                }
            });
            Assert.Equal(DirectMediaImportCommitStatus.Imported, result.Status);
            Assert.Empty(result.Warnings);
        }
        database.Context.ChangeTracker.Clear();
        var parts = await database.Context.VersionParts.Include(part => part.File).ToListAsync();
        Assert.Equal(2, parts.Count);
        Assert.All(parts, part =>
        {
            Assert.Equal(MediaFileAssociationSource.User, part.AssociationSource);
            Assert.Equal(MediaOrganizationConfidence.Exact, part.AssociationConfidence);
        });
        var links = await database.Context.FileAttachments.AsNoTracking().ToListAsync();
        Assert.Equal(2, links.Count);
        var subtitleId = Assert.Single(links.Select(x => x.AttachmentFileId).Distinct());
        var storedSidecar = Assert.Single(await database.Context.MediaFiles.Where(x => x.Path == subtitlePath).ToListAsync());

        Assert.All(links, link => Assert.Equal(MediaFileRole.Subtitle, link.Role));
        if (preexisting)
        {
            Assert.Equal(321, storedSidecar.FileSize);
            Assert.Equal("existing-hash", storedSidecar.Hash);
            Assert.Equal(MediaFileProbeStatus.Failed, storedSidecar.ProbeStatus);
            Assert.Equal("existing-probe-error", storedSidecar.ProbeError);
            Assert.Equal(MediaFileAvailability.Available, storedSidecar.Availability);
        }
        var files = new MediaFileService(database.Context);
        var firstPath = Path.Combine(root, "first.mkv"); var secondPath = Path.Combine(root, "second.mkv");
        var first = Assert.Single(await files.GetPlaybackItemsByPathsAsync([firstPath]));
        var second = Assert.Single(await files.GetPlaybackItemsByPathsAsync([secondPath]));
        Assert.Equal(subtitleId, Assert.Single(first.Attachments).Id);
        Assert.Equal(subtitleId, Assert.Single(second.Attachments).Id);
        Assert.Equal(first.MediaFileId, Assert.Single(first.Attachments).OwnerFileId);
        Assert.Equal(second.MediaFileId, Assert.Single(second.Attachments).OwnerFileId);
        await files.DetachFileAsync(first.MediaItemId, first.MediaFileId,
            (await database.Context.MediaItems.AsNoTracking().SingleAsync(x => x.Id == first.MediaItemId)).Revision);
        database.Context.ChangeTracker.Clear();
        Assert.Equal(subtitleId, Assert.Single(Assert.Single(await files.GetPlaybackItemsByPathsAsync([secondPath])).Attachments).Id);
        Assert.True(await database.Context.MediaFiles.AnyAsync(x => x.Id == subtitleId));
    }

    [Fact]
    public async Task Collection_identity_is_explicit_and_failed_selection_rolls_back_import()
    {
        await using var database = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(database.Context);
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        DirectMediaImportRequest Request(Guid? existing, Guid? draft, string? name = "Namesake") => new()
        {
            Probe = new MediaProbeRequest
            {
                Media = new MediaItemProbeMetadata { Kind = MediaItemKind.Movie, Name = "Movie" },
                File = new MediaFileProbeResult { Path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mkv"), Extension = ".mkv" }
            },
            ExistingCollectionId = existing, NewCollectionDraftId = draft, CollectionName = name
        };
        await imports.CommitPreparedAsync(Request(null, firstId));
        await imports.CommitPreparedAsync(Request(null, secondId));
        Assert.Equal(2, await database.Context.MovieSeries.CountAsync());
        await imports.CommitPreparedAsync(Request(firstId, null, null));
        Assert.Equal(2, await database.Context.Movies.CountAsync(x => (x.Membership == null ? (Guid?)null : x.Membership.ParentId) == firstId));
        var before = await database.Context.MediaItems.CountAsync();
        foreach (var invalid in new[] { Request(null, null), Request(Guid.NewGuid(), null), Request(firstId, secondId) })
        {
            Assert.Equal(DirectMediaImportCommitStatus.Failed, (await imports.CommitPreparedAsync(invalid)).Status);
            Assert.Equal(before, await database.Context.MediaItems.CountAsync());
        }
        Assert.Equal(3, await database.Context.MediaFiles.CountAsync());
    }

    [Fact]
    public async Task Direct_import_reuses_an_unassigned_subtitle_sidecar()
    {
        await using var database = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(database.Context);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var videoPath = Path.Combine(root, "movie.mkv");
        var subtitlePath = Path.Combine(root, "movie.sc.ass");
        var existingSubtitle = new MediaFile
        {
            Path = subtitlePath,
            
            FileName = Path.GetFileName(subtitlePath),
            Extension = ".ass",
            
        };
        database.Context.MediaFiles.Add(existingSubtitle);
        await database.Context.SaveChangesAsync();

        var result = await imports.CommitPreparedAsync(new DirectMediaImportRequest
        {
            Probe = new MediaProbeRequest
            {
                Media = new MediaItemProbeMetadata
                {
                    Kind = MediaItemKind.Movie,
                    Name = "Movie"
                },
                File = new MediaFileProbeResult
                {
                    Path = videoPath,
                    Extension = ".mkv",
                    Container = "matroska",
                    Streams =
                    [
                        new MediaStreamProbeResult
                        {
                            Type = MediaStreamType.Video,
                            StreamIndex = 0
                        }
                    ],
                    Attachments =
                    [
                        new MediaAttachmentFileProbeResult
                        {
                            Path = subtitlePath,
                            Role = MediaFileRole.Subtitle
                        }
                    ]
                }
            }
        });

        Assert.Equal(DirectMediaImportCommitStatus.Imported, result.Status);
        var imported = await database.Context.MediaFiles

            .SingleAsync(file => file.NormalizedPath == PathNormalizer.Normalize(videoPath));
        var subtitle = await database.Context.MediaFiles.SingleAsync(file => file.Id == existingSubtitle.Id);

        Assert.True(await database.Context.VersionParts.AnyAsync(part => part.FileId == imported.Id && part.Version.ItemId == result.MediaItemId));

        Assert.Equal(imported.Id, (await database.Context.FileAttachments.SingleAsync(link => link.AttachmentFileId == subtitle.Id)).OwnerFileId);
    }

    [Fact]
    public async Task Direct_import_reuses_sidecar_without_stealing_existing_media_identity()
    {
        await using var database = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(database.Context);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var subtitlePath = Path.Combine(root, "movie.sc.ass");
        var owner = MediaItemFactory.CreatePlayable(MediaItemKind.Movie);
        owner.Name = "Existing movie";
        var existingSubtitle = new MediaFile
        {
            Path = subtitlePath,
            
            FileName = Path.GetFileName(subtitlePath),
            Extension = ".ass",
            
            

        };
        owner.WithMediaFile(Path.Combine(root, "owner.mkv"));
        owner.PrimaryFile().AttachmentLinks.Add(new() { OwnerFileId = owner.PrimaryFile().Id, AttachmentFile = existingSubtitle, Role = MediaFileRole.Subtitle });
        database.Context.MediaItems.Add(owner);
        database.Context.MediaFiles.Add(existingSubtitle);
        await database.Context.SaveChangesAsync();

        var result = await imports.CommitPreparedAsync(new DirectMediaImportRequest
        {
            Probe = new MediaProbeRequest
            {
                Media = new MediaItemProbeMetadata { Kind = MediaItemKind.Movie, Name = "New movie" },
                File = new MediaFileProbeResult
                {
                    Path = Path.Combine(root, "new-movie.mkv"),
                    Extension = ".mkv",
                    Attachments =
                    [
                        new MediaAttachmentFileProbeResult
                        {
                            Path = subtitlePath,
                            Role = MediaFileRole.Subtitle
                        }
                    ]
                }
            }
        });

        Assert.Equal(DirectMediaImportCommitStatus.Imported, result.Status);
        Assert.Empty(result.Warnings);
        Assert.Equal(2, await database.Context.FileAttachments.CountAsync(link => link.AttachmentFileId == existingSubtitle.Id));
        var preserved = await database.Context.MediaFiles.SingleAsync(file => file.Id == existingSubtitle.Id);
        Assert.Equal(existingSubtitle.Id, preserved.Id);
        Assert.True(await database.Context.FileAttachments.AnyAsync(link => link.AttachmentFileId == preserved.Id && link.OwnerFile.VersionParts.Any(part => part.Version.ItemId == owner.Id)));
    }

    [Fact]
    public async Task Direct_import_reuses_an_existing_primary_file_without_overwriting_metadata()
    {
        await using var database = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(database.Context);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var videoPath = Path.Combine(root, "already-imported.mkv");
        var existing = MediaItemFactory.CreatePlayable(MediaItemKind.Movie);
        existing.Name = "Curated title";
        var file = new MediaFile
        {
            Path = videoPath,
            
            FileName = Path.GetFileName(videoPath),
            Extension = ".mkv",
            
            

        };
        var playlist = new Playlist { Name = "Watch later" };
        existing.SetDefaultFileId(file.Id);
        database.Context.AddRange(existing, file, playlist);
        await database.Context.SaveChangesAsync();

        var result = await imports.CommitPreparedAsync(CreateMovieRequest(videoPath, "Replacement title", playlist.Id, playlist.Revision));

        Assert.Equal(DirectMediaImportCommitStatus.Existing, result.Status);
        Assert.Equal(existing.Id, result.MediaItemId);
        Assert.Equal("Curated title", (await database.Context.MediaItems.SingleAsync(item => item.Id == existing.Id)).Name);
        Assert.Contains(
            await database.Context.PlaylistItems.ToListAsync(),
            item => item.PlaylistId == playlist.Id && item.ItemId == existing.Id);
    }

    [Fact]
    public async Task Direct_import_repairs_missing_tv_hierarchy_for_an_existing_primary_file()
    {
        await using var database = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(database.Context);
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "Series.S01E02.mkv");
        var existing = Assert.IsType<TvEpisode>(MediaItemFactory.CreatePlayable(MediaItemKind.TvEpisode));
        existing.Name = "Curated episode title";
        var file = new MediaFile
        {
            Path = path,
            
            FileName = Path.GetFileName(path),
            Extension = ".mkv",
            
            

        };
        existing.SetDefaultFileId(file.Id);
        database.Context.AddRange(existing, file);
        await database.Context.SaveChangesAsync();

        var result = await imports.CommitPreparedAsync(CreateEpisodeRequest(
            path,
            "Replacement title",
            "Series",
            "Season 1",
            season: 1,
            episode: 2));

        Assert.Equal(DirectMediaImportCommitStatus.Existing, result.Status);
        var repaired = await database.Context.TvEpisodes.AsNoTracking().SingleAsync(item => item.Id == existing.Id);
        var series = await database.Context.TvSeries.AsNoTracking().SingleAsync();
        var season = await database.Context.TvSeasons.AsNoTracking().SingleAsync();
        Assert.Equal("Curated episode title", repaired.Name);
        Assert.Equal(series.Id, (repaired.Ancestry == null ? (Guid?)null : repaired.Ancestry.RootId));
        Assert.Equal(season.Id, (repaired.Membership == null ? (Guid?)null : repaired.Membership.ParentId));
        Assert.Equal(season.Id, (repaired.Membership == null ? (Guid?)null : repaired.Membership.ParentId));
        Assert.Equal(series.Id, (repaired.Ancestry == null ? (Guid?)null : repaired.Ancestry.RootId));
        Assert.Equal(1, repaired.ParentIndexNumber);
        Assert.Equal(2, repaired.IndexNumber);
    }

    [Fact]
    public async Task Direct_import_does_not_move_an_existing_organized_tv_episode()
    {
        await using var database = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(database.Context);
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "Series.S01E02.mkv");
        var series = new TvSeries { Name = "Curated series", SortName = "Curated series" };
        var season = new TvSeason
        {
            Name = "Curated season",
            SortName = "Curated season",
            Membership =Koukei.Data.Entities.MediaMembership.Create(series.Id),
            IndexNumber = 1
        };
        var existing = new TvEpisode
        {
            Name = "Curated episode",
            Membership =Koukei.Data.Entities.MediaMembership.Create(season.Id),
            ParentIndexNumber = 1,
            IndexNumber = 2
        };
        var file = new MediaFile
        {
            Path = path,
            
            FileName = Path.GetFileName(path),
            Extension = ".mkv",
            
            

        };
        existing.SetDefaultFileId(file.Id);
        database.Context.AddRange(series, season, existing, file);
        await database.Context.SaveChangesAsync();

        var result = await imports.CommitPreparedAsync(CreateEpisodeRequest(
            path,
            "Replacement episode",
            "Different series",
            "Different season",
            season: 3,
            episode: 8));

        Assert.Equal(DirectMediaImportCommitStatus.Existing, result.Status);
        var preserved = await database.Context.TvEpisodes.AsNoTracking().SingleAsync(item => item.Id == existing.Id);
        Assert.Equal("Curated episode", preserved.Name);
        Assert.Equal(series.Id, (preserved.Ancestry == null ? (Guid?)null : preserved.Ancestry.RootId));
        Assert.Equal(season.Id, (preserved.Membership == null ? (Guid?)null : preserved.Membership.ParentId));
        Assert.Equal(1, preserved.ParentIndexNumber);
        Assert.Equal(2, preserved.IndexNumber);
        Assert.False(await database.Context.TvSeries.AnyAsync(item => item.Name == "Different series"));
    }

    [Fact]
    public async Task Direct_import_rejects_an_existing_file_from_another_category()
    {
        await using var database = await TestDatabase.CreateAsync();
        var imports = new MediaImportService(database.Context);
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "Existing.mkv");
        var movie = MediaItemFactory.CreatePlayable(MediaItemKind.Movie);
        movie.Name = "Existing movie";
        var existingFile = new MediaFile
        {
            Path = path,
            
            FileName = Path.GetFileName(path),
            Extension = ".mkv",
            
            

        };
        movie.SetDefaultFileId(existingFile.Id);
        database.Context.AddRange(movie, existingFile);
        await database.Context.SaveChangesAsync();

        var result = await imports.CommitPreparedAsync(CreateEpisodeRequest(
            path,
            "Episode",
            "Series",
            "Season 1",
            season: 1,
            episode: 1));

        Assert.Equal(DirectMediaImportCommitStatus.Failed, result.Status);
        Assert.Equal("duplicate.category-conflict", result.ErrorCode);
        Assert.Empty(await database.Context.TvEpisodes.ToListAsync());
        Assert.Empty(await database.Context.TvSeries.ToListAsync());
        Assert.Equal("Existing movie", (await database.Context.MediaItems.SingleAsync()).Name);
    }

    [Fact]
    public async Task Direct_import_creates_related_video_and_version_facts_in_one_commit()
    {
        await using var database = await TestDatabase.CreateAsync();
        var owner = MediaItemFactory.CreatePlayable(MediaItemKind.Movie);
        owner.Name = "Feature film";
        var ownerLibrary = new MediaLibrary { Name = "Films" };
        var extrasLibrary = new MediaLibrary { Name = "Extras" };
        owner.LibraryMemberships.Add(new() { Library = ownerLibrary });
        database.Context.Add(extrasLibrary);
        database.Context.MediaItems.Add(owner);
        await database.Context.SaveChangesAsync();
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "featurette.mkv");
        var imports = new MediaImportService(database.Context);

        var result = await imports.CommitPreparedAsync(new DirectMediaImportRequest
        {
            Probe = new MediaProbeRequest
            {
                Media = new MediaItemProbeMetadata { Kind = MediaItemKind.VideoRecording, Name = "Making of" },
                File = new MediaFileProbeResult { Path = path, Extension = ".mkv", Container = "matroska" }
            },
            RelatedOwnerItemId = owner.Id, ExpectedRelatedOwnerRevision = owner.Revision,
            LibraryId = extrasLibrary.Id,
            ExpectedLibraryRevision = extrasLibrary.Revision,
            RelatedVideoKind = MediaRelatedVideoKind.BehindTheScenes,
            EditionName = "Extended featurette",
            VersionLabel = "4K",
            PartIndex = 2
        });

        Assert.Equal(DirectMediaImportCommitStatus.Imported, result.Status);
        var relation = await database.Context.MediaRelatedVideos.SingleAsync(value => value.VideoItemId == result.MediaItemId);
        Assert.Equal(owner.Id, relation.OwnerItemId);
        Assert.Equal(MediaRelatedVideoKind.BehindTheScenes, relation.Kind);
        var file = await database.Context.VersionParts.Where(part => part.Version.ItemId == result.MediaItemId).Select(part => part.File).SingleAsync();

        var version = await database.Context.MediaVersions.AsNoTracking().SingleAsync(value => value.ItemId == result.MediaItemId);
        Assert.Equal("Extended featurette", version.Edition);
        Assert.Equal("4K", version.Name);
        Assert.Equal(file.Id, Assert.Single(version.Parts).FileId);
        Assert.Equal(2, Assert.Single(version.Parts).SortOrder);
        Assert.Equal(ownerLibrary.Id, await database.Context.LibraryMemberships
            .Where(link => link.ItemId == owner.Id).Select(link => link.LibraryId).SingleAsync());
        Assert.Equal(extrasLibrary.Id, await database.Context.LibraryMemberships
            .Where(link => link.ItemId == result.MediaItemId).Select(link => link.LibraryId).SingleAsync());
    }

    private static DirectMediaImportRequest CreateMovieRequest(string path, string title, Guid? playlistId = null, long? playlistRevision = null) => new()
    {
        Probe = new MediaProbeRequest
        {
            Media = new MediaItemProbeMetadata { Kind = MediaItemKind.Movie, Name = title },
            File = new MediaFileProbeResult { Path = path, Extension = ".mkv" }
        },
        PlaylistId = playlistId, ExpectedPlaylistRevision = playlistRevision
    };

    private static DirectMediaImportRequest CreateEpisodeRequest(
        string path,
        string title,
        string series,
        string seasonName,
        int season,
        int episode) => new()
    {
        Probe = new MediaProbeRequest
        {
            Media = new MediaItemProbeMetadata { Kind = MediaItemKind.TvEpisode, Name = title },
            File = new MediaFileProbeResult { Path = path, Extension = ".mkv" }
        },
        CollectionName = series,
        NewCollectionDraftId = Guid.NewGuid(),
        SeasonName = seasonName,
        ParentIndexNumber = season,
        IndexNumber = episode
    };
}
