using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data.Services;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Local;
using Koukei.Metadata.Matching;
using Koukei.Metadata.Merging;
using Koukei.Metadata.Models;
using Koukei.Metadata.Providers;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class MediaOrganizationBusTests
{
    private readonly MediaOrganizationSuggestionEngine _engine = new();

    [Fact]
    public async Task Suggestion_refresh_reads_past_internal_page_and_keeps_all_playable_scope()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("suggestion-input-cursor");
        await using var services = CreateServices(Path.Combine(directory.Path, "credits.db"), directory.Path);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
        var parent = new Koukei.Data.Entities.Video.Movie.MovieSeries { Name = "Collection" };
        var stamp = DateTimeOffset.UtcNow;
        var items = Enumerable.Range(0, 501).Select(i => new Koukei.Data.Entities.Video.Movie.Movie
        { Name = "Scoped film", DateCreated = stamp,
            Membership = i % 2 == 0 ? Koukei.Data.Entities.MediaMembership.ForParent(parent) : null }).ToArray();
        db.Add(parent);
        db.AddRange(items);
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        var result = await scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>().RefreshSuggestionsAsync(new()
        { Query = new() { SearchText = "Scoped", IncludeAllPlayable = true, IncludeResolved = true }, IncludeOnlineCandidates = false }, token);
        Assert.Equal(501, result.ProcessedCount);
        Assert.Equal(0, result.FailedCount);
        var recorded = await db.MediaOrganizationSuggestionTaskItems.AsNoTracking().Where(x => x.MediaOrganizationSuggestionTaskId == result.TaskId)
            .Select(x => x.ItemId).ToListAsync(token);
        Assert.Equal(items.Select(x => x.Id).Order(), recorded.Order());
    }

    [Fact]
    public async Task Inbox_bus_passes_cursor_and_returns_all_same_name_entities_once()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("organization-cursor");
        await using var services = CreateServices(Path.Combine(directory.Path, "credits.db"), directory.Path);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
        var stamp = DateTimeOffset.UtcNow;
        var items = Enumerable.Range(0, 3).Select(_ => new Koukei.Data.Entities.Video.Movie.Movie
        { Name = "Same", DateCreated = stamp }).ToArray();
        db.AddRange(items);
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        var first = await bus.SearchInboxAsync(new() { IncludeAllPlayable = true, Take = 1 }, token);
        Assert.NotNull(first.NextCursor);
        var last = await bus.SearchInboxAsync(new() { IncludeAllPlayable = true, Take = 2, Cursor = first.NextCursor }, token);
        Assert.Equal(1, last.Skip);
        Assert.Equal(3, last.TotalCount);
        Assert.Null(last.NextCursor);
        Assert.Equal(items.Select(x => x.Id).Order(), first.Items.Concat(last.Items).Select(x => x.ItemId).Order());
        await Assert.ThrowsAsync<ArgumentException>(() => bus.SearchInboxAsync(new() { Cursor = first.NextCursor }, token));
        Assert.Empty(db.ChangeTracker.Entries());
        var albums = Enumerable.Range(0, 3).Select(_ => new Koukei.Data.Entities.Audio.Music.MusicAlbum { Name = "Same album" }).ToArray();
        db.AddRange(albums);
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        var targets = await bus.GetTargetsAsync(new() { Kind = MediaCollectionKind.MusicAlbum, OnlyUnmanaged = true, Take = 1 }, token);
        Assert.NotNull(targets.NextCursor);
        var remaining = await bus.GetTargetsAsync(new()
        { Kind = MediaCollectionKind.MusicAlbum, OnlyUnmanaged = true, Cursor = targets.NextCursor, Take = 2 }, token);
        Assert.Equal(1, remaining.Skip);
        Assert.Null(remaining.NextCursor);
        Assert.Equal(albums.Select(x => x.Id).Order(), targets.Items.Concat(remaining.Items).Select(x => x.Id).Order());
        Assert.Empty(db.ChangeTracker.Entries());
        var operations = Enumerable.Range(0, 3).Select(_ => new Koukei.Data.Entities.MediaOrganizationOperation
        { Kind = Koukei.Data.Enums.MediaOrganizationOperationKind.Organize, DateCreated = stamp }).ToArray();
        db.AddRange(operations);
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        var history = await bus.GetHistoryAsync(new() { Kind = MediaOrganizationOperationKind.Organize, Take = 1 }, token);
        Assert.NotNull(history.NextCursor);
        var older = await bus.GetHistoryAsync(new() { Kind = MediaOrganizationOperationKind.Organize, Cursor = history.NextCursor, Take = 2 }, token);
        Assert.Equal(1, older.Skip);
        Assert.Null(older.NextCursor);
        Assert.Equal(operations.Select(x => x.Id).Order(), history.Items.Concat(older.Items).Select(x => x.Id).Order());
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public void Shared_work_drafts_use_the_whole_inclusion_set_in_stable_order()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var shared = Music("01 - First.flac", "Album") with { LibraryIds = [first, second] };
        var reordered = shared with { LibraryIds = [second, first] };
        var uncollected = shared with { LibraryIds = [] };
        var single = shared with { LibraryIds = [first] };
        string? Draft(MediaOrganizationSuggestionInput input) =>
            Assert.Single(Assert.Single(_engine.Compute([input], [])).Suggestions).CollectionDraftKey;
        Assert.Null(shared.LibraryId);
        Assert.Equal(Draft(shared), Draft(reordered));
        Assert.NotEqual(Draft(shared), Draft(uncollected));
        Assert.NotEqual(Draft(shared), Draft(single));
    }

    [Fact]
    public void Embedded_album_and_filename_create_explainable_shared_album_suggestions()
    {
        var items = new[]
        {
            Music("01 - First.flac", "Album"),
            Music("02 - Second.flac", "Album")
        };

        var result = _engine.Compute(items, []);

        Assert.Equal(2, result.Count);
        var first = Assert.Single(result[0].Suggestions);
        var second = Assert.Single(result[1].Suggestions);
        Assert.Equal(MediaLibraryCategory.Music, first.TargetCategory);
        Assert.Equal(first.CollectionDraftKey, second.CollectionDraftKey);
        Assert.Equal(MediaOrganizationConfidence.High, first.Confidence);
        Assert.Equal(1, first.IndexNumber);
        Assert.Equal(2, second.IndexNumber);
        Assert.Contains("album tag", first.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(result[0].EvidenceFingerprint, result[1].EvidenceFingerprint);
    }

    [Fact]
    public void Jellyfin_episode_pattern_proposes_category_series_season_and_numbers()
    {
        var item = new MediaOrganizationSuggestionInput
        {
            ItemId = Guid.NewGuid(),
            Name = "Pilot",
            Path = Path.Combine("C:\\TV", "Example Show", "Season 02", "Example.Show.S02E03.mkv"),
            Category = MediaLibraryCategory.OtherVideo,
            Revision = "r1"
        };

        var suggestion = Assert.Single(Assert.Single(_engine.Compute([item], [])).Suggestions);

        Assert.Equal(MediaLibraryCategory.TvEpisode, suggestion.TargetCategory);
        Assert.Equal("Example Show", suggestion.CollectionName);
        Assert.Equal("Season 2", suggestion.SeasonName);
        Assert.NotNull(suggestion.CollectionDraftKey);
        Assert.NotNull(suggestion.SeasonDraftKey);
        Assert.Equal(3, suggestion.IndexNumber);
        Assert.Equal(2, suggestion.ParentIndexNumber);
        Assert.Contains("S02E03", suggestion.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void External_identifier_matches_only_a_target_in_the_same_scope()
    {
        var libraryId = Guid.NewGuid();
        var matchingTarget = new MediaOrganizationTarget
        {
            Id = Guid.NewGuid(),
            Kind = MediaCollectionKind.MusicAlbum,
            Name = "Matched",
            ScopeKind = MediaCollectionScopeKind.Library,
            LibraryIds = [libraryId, Guid.NewGuid()],
            ExternalIds = [new MetadataExternalId("musicbrainz", "group-1")]
        };
        var wrongScope = new MediaOrganizationTarget
        {
            Id = Guid.NewGuid(),
            Kind = MediaCollectionKind.MusicAlbum,
            Name = "Wrong",
            ScopeKind = MediaCollectionScopeKind.Unmanaged,
            ExternalIds = [new MetadataExternalId("musicbrainz", "group-1")]
        };
        var item = Music("track.flac", null) with
        {
            LibraryIds = [libraryId],
            ExternalIds = [new MetadataExternalId("musicbrainz", "group-1")]
        };

        var suggestion = Assert.Single(
            Assert.Single(_engine.Compute([item], [wrongScope, matchingTarget])).Suggestions,
            value => value.Confidence == MediaOrganizationConfidence.Exact);

        Assert.Equal(matchingTarget.Id, suggestion.ExistingCollectionId);
        Assert.Equal(MediaOrganizationConfidence.Exact, suggestion.Confidence);
    }

    [Fact]
    public void Disagreeing_exact_identifier_and_embedded_tag_are_marked_for_review()
    {
        var target = new MediaOrganizationTarget
        {
            Id = Guid.NewGuid(),
            Kind = MediaCollectionKind.MusicAlbum,
            Name = "Provider Album",
            ScopeKind = MediaCollectionScopeKind.Unmanaged,
            ExternalIds = [new MetadataExternalId("musicbrainz", "group-1")]
        };
        var item = Music("01 - Track.flac", "Tag Album") with
        {
            ExternalIds = [new MetadataExternalId("musicbrainz", "group-1")]
        };

        var suggestions = Assert.Single(_engine.Compute([item], [target])).Suggestions;

        Assert.Equal(2, suggestions.Count);
        Assert.All(suggestions, value => Assert.Equal(MediaOrganizationConfidence.Conflict, value.Confidence));
        Assert.All(suggestions, value =>
            Assert.Contains("requires review", value.Reason, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Evidence_fingerprint_is_stable_and_changes_when_relevant_evidence_changes()
    {
        var item = Music("01 - Track.flac", "Album");

        var first = Assert.Single(_engine.Compute([item], []));
        var same = Assert.Single(_engine.Compute([item], []));
        var changed = Assert.Single(_engine.Compute([item with { Album = "Another Album" }], []));

        Assert.Equal(first.EvidenceFingerprint, same.EvidenceFingerprint);
        Assert.NotEqual(first.EvidenceFingerprint, changed.EvidenceFingerprint);
    }

    [Fact]
    public void Grouped_neighbor_evidence_proposes_the_existing_structure_and_affects_fingerprint()
    {
        var target = new MediaOrganizationTarget
        {
            Id = Guid.NewGuid(),
            Kind = MediaCollectionKind.MusicAlbum,
            Name = "Known Album",
            ScopeKind = MediaCollectionScopeKind.Unmanaged
        };
        var item = Music("02 - Pending.flac", null) with
        {
            Path = "pending.flac",
            GroupedNeighbors =
            [
                new MediaOrganizationGroupedNeighborEvidence
                {
                    CollectionId = target.Id,
                    SameDirectory = true,
                    SharedTags = ["album-id:known"]
                }
            ]
        };

        var computed = Assert.Single(_engine.Compute([item], [target]));
        var suggestion = Assert.Single(computed.Suggestions);
        Assert.Equal(target.Id, suggestion.ExistingCollectionId);
        Assert.Equal(MediaOrganizationConfidence.High, suggestion.Confidence);
        Assert.Contains("same directory", suggestion.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(
            computed.EvidenceFingerprint,
            Assert.Single(_engine.Compute([item with { GroupedNeighbors = [] }], [target])).EvidenceFingerprint);
    }

    [Fact]
    public async Task Online_identity_is_persisted_and_conflicts_are_recomputed_after_merge()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("organization-online-identity");
        var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db"));
        services.AddSingleton<IMetadataProvider, FakeStructureProvider>();
        services.AddSingleton<MetadataProviderRegistry>();
        services.AddSingleton<MetadataCandidateScorer>();
        services.AddSingleton<MetadataMergePlanner>();
        services.AddSingleton<IMetadataCredentialProvider, EmptyCredentialProvider>();
        services.AddSingleton<LocalImageDiscovery>();
        services.AddSingleton<IMetadataImageStore>(_ => new MetadataImageStore(
            new HttpClient(), Path.Combine(directory.Path, "Assets", "Images")));
        services.AddSingleton<NfoMetadataWriter>();
        await using var provider = services.BuildServiceProvider();
        await using (var setup = provider.CreateAsyncScope())
        {
            await setup.ServiceProvider.GetRequiredService<IKoukeiDataGateway>()
                .EnsureReadyAsync(cancellationToken);
        }

        await using var scope = provider.CreateAsyncScope();
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var item = await files.ImportFileFixtureAsync(MediaImportRequestFactory.Create(
            "Contested Movie",
            Path.Combine(directory.Path, "contested.mkv"),
            MediaLibraryItemKind.Video,
            MediaLibraryCategory.Movie,
            extension: ".mkv",
            streams: [new MediaStreamProbeResult { Kind = MediaLibraryStreamKind.Video, StreamIndex = 0 }]),
            cancellationToken: cancellationToken);
        var context = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
        var existing = new Koukei.Data.Entities.Video.Movie.MovieSeries { Name = "Identifier Series" };
        var otherExisting = new Koukei.Data.Entities.Video.Movie.MovieSeries { Name = "Other Identifier Series" };
        context.MovieSeries.AddRange(existing, otherExisting);
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();
        var store = scope.ServiceProvider.GetRequiredService<MetadataStore>();
        await store.SetExternalIdsAsync(item.Id, (await store.GetItemSnapshotAsync(item.Id))!.Revision,
        [
            new Koukei.Data.Dtos.MetadataExternalIdValue("local-provider", "local-series"),
            new Koukei.Data.Dtos.MetadataExternalIdValue("other-provider", "other-series")
        ], cancellationToken);
        await store.SetExternalIdsAsync(existing.Id, (await store.GetItemSnapshotAsync(existing.Id))!.Revision,
            [new Koukei.Data.Dtos.MetadataExternalIdValue("local-provider", "local-series")],
            cancellationToken);
        await store.SetExternalIdsAsync(otherExisting.Id, (await store.GetItemSnapshotAsync(otherExisting.Id))!.Revision,
            [new Koukei.Data.Dtos.MetadataExternalIdValue("other-provider", "other-series")],
            cancellationToken);

        var organization = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        await organization.RefreshSuggestionsAsync(new MediaOrganizationRefreshRequest
        {
            ItemIds = [item.Id],
            IncludeOnlineCandidates = true
        }, cancellationToken);
        var inbox = Assert.Single((await organization.SearchInboxAsync(new MediaOrganizationQuery
        {
            SearchText = item.Name,
            Take = 10
        }, cancellationToken)).Items);
        Assert.True(inbox.Suggestions.Count >= 3);
        Assert.All(inbox.Suggestions.Where(value => value.Confidence != MediaOrganizationConfidence.None),
            value => Assert.Equal(MediaOrganizationConfidence.Conflict, value.Confidence));
        var online = Assert.Single(inbox.Suggestions,
            value => value.ProviderKey == "fake-structure" && value.ProviderExternalId == "collection-1");
        var externalIds =
            new[] { new MetadataExternalId(online.ProviderKey!, online.ProviderExternalId!, true) };
        var previewRequest = new MediaOrganizationPreviewRequest
        {
            Assignments =
            [
                new MediaOrganizationAssignment
                {
                    ItemId = item.Id,
                    ExpectedRevision = inbox.Revision,
                    ExpectedEvidenceFingerprint = inbox.EvidenceFingerprint,
                    TargetCategory = MediaLibraryCategory.Movie,
                    CollectionTarget = new MediaOrganizationTargetRef { DraftKey = online.CollectionDraftKey }
                }
            ],
            DraftTargets =
            [
                new MediaOrganizationDraftTarget
                {
                    DraftKey = online.CollectionDraftKey!,
                    Kind = MediaCollectionKind.MovieSeries,
                    Name = online.CollectionName!,
                    ExternalIds = externalIds
                }
            ]
        };
        var preview = await organization.PreviewAsync(previewRequest, cancellationToken);
        Assert.Equal("Suggested Collection", Assert.Single(preview.DraftTargets).Name);
        Assert.Equal("collection-1", Assert.Single(preview.DraftTargets[0].ExternalIds).Value);
        var committed = await organization.CommitAsync(new MediaOrganizationCommitRequest
        {
            PreviewToken = preview.PreviewToken,
            PreviewRequest = previewRequest
        }, cancellationToken);
        var createdId = Assert.Single(committed.CreatedTargets).Value;
        Assert.True(await context.MediaMetadataExternalIds.AsNoTracking().AnyAsync(value =>
            value.ItemId == createdId && value.ProviderKey == "fake-structure" &&
            value.ExternalId == "collection-1", cancellationToken));
    }

    [Fact]
    public async Task Metadata_structure_candidates_are_read_only_and_apply_contract_has_no_structure_mutation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("organization-structure-readonly");
        var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db"));
        services.AddSingleton<IMetadataProvider, FakeStructureProvider>();
        services.AddSingleton<MetadataProviderRegistry>();
        services.AddSingleton<MetadataCandidateScorer>();
        services.AddSingleton<MetadataMergePlanner>();
        services.AddSingleton<IMetadataCredentialProvider, EmptyCredentialProvider>();
        services.AddSingleton<LocalImageDiscovery>();
        services.AddSingleton<IMetadataImageStore>(_ => new MetadataImageStore(
            new HttpClient(), Path.Combine(directory.Path, "Assets", "Images")));
        services.AddSingleton<NfoMetadataWriter>();
        await using var provider = services.BuildServiceProvider();
        await using (var setup = provider.CreateAsyncScope())
        {
            await setup.ServiceProvider.GetRequiredService<IKoukeiDataGateway>()
                .EnsureReadyAsync(cancellationToken);
        }

        await using var scope = provider.CreateAsyncScope();
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var path = Path.Combine(directory.Path, "movie.mkv");
        var item = await files.ImportFileFixtureAsync(MediaImportRequestFactory.Create(
            "Movie",
            path,
            MediaLibraryItemKind.Video,
            MediaLibraryCategory.Movie,
            extension: ".mkv",
            streams: [new MediaStreamProbeResult { Kind = MediaLibraryStreamKind.Video, StreamIndex = 0 }]),
            cancellationToken: cancellationToken);
        var store = scope.ServiceProvider.GetRequiredService<MetadataStore>();
        var before = Assert.IsType<Koukei.Data.Dtos.MetadataItemSnapshot>(
            await store.GetItemSnapshotAsync(item.Id, cancellationToken));
        var scraper = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();

        var candidate = Assert.Single(await scraper.GetStructureCandidatesAsync(
            new MetadataStructureLookupRequest { ItemId = item.Id }, cancellationToken));

        Assert.Equal(MediaCollectionKind.MovieSeries, candidate.Kind);
        Assert.Equal("Suggested Collection", candidate.Name);
        var after = Assert.IsType<Koukei.Data.Dtos.MetadataItemSnapshot>(
            await store.GetItemSnapshotAsync(item.Id, cancellationToken));
        Assert.Equal(before.DateLastSaved, after.DateLastSaved);
        Assert.Equal(before.ParentId, after.ParentId);
        Assert.Equal(before.RootAncestorId, after.RootAncestorId);
        Assert.Null((await files.GetByPathAsync(path, cancellationToken))!.CollectionId);
        Assert.Null(typeof(MetadataApplyRequest).GetProperty("ApplyStructureSuggestions"));
    }

    [Fact]
    public async Task Import_preview_generates_internal_revision_and_commits_category_and_album_once()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("organization-import");
        await using var provider = CreateServices(Path.Combine(directory.Path, "koukei.db"), directory.Path);
        await using (var setup = provider.CreateAsyncScope())
        {
            await setup.ServiceProvider.GetRequiredService<IKoukeiDataGateway>()
                .EnsureReadyAsync(cancellationToken);
        }

        await using var scope = provider.CreateAsyncScope();
        var organization = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        var itemId = Guid.NewGuid();
        const string albumDraftKey = "album-import-example";
        var path = Path.Combine(directory.Path, "Album", "01 - Track.flac");
        var organizationRequest = new MediaOrganizationPreviewRequest
        {
            Assignments =
            [
                new MediaOrganizationAssignment
                {
                    ItemId = itemId,
                    // Import callers do not know the Data snapshot fingerprint.
                    ExpectedRevision = string.Empty,
                    TargetCategory = MediaLibraryCategory.Music,
                    CollectionTarget = new MediaOrganizationTargetRef { DraftKey = albumDraftKey },
                    IndexNumber = 1
                }
            ],
            DraftTargets =
            [
                new MediaOrganizationDraftTarget
                {
                    DraftKey = albumDraftKey,
                    Kind = MediaCollectionKind.MusicAlbum,
                    Name = "Album"
                }
            ]
        };
        var request = new MediaOrganizationImportPreviewRequest
        {
            Items =
            [
                new MediaOrganizationImportItem
                {
                    ItemId = itemId,
                    Item = MediaImportRequestFactory.Create(
                        "Track",
                        path,
                        MediaLibraryItemKind.Audio,
                        MediaLibraryCategory.OtherAudio,
                        extension: ".flac",
                        streams:
                        [
                            new MediaStreamProbeResult
                            {
                                Kind = MediaLibraryStreamKind.Audio,
                                StreamIndex = 0
                            }
                        ])
                }
            ],
            Organization = organizationRequest
        };

        var preview = await organization.PreviewImportAsync(request, cancellationToken);
        Assert.Equal(1, preview.ValidCount);
        Assert.Equal(0, preview.ConflictCount);
        var committed = await organization.CommitImportAsync(new MediaOrganizationImportCommitRequest
        {
            PreviewToken = preview.PreviewToken,
            PreviewRequest = request
        }, cancellationToken);

        Assert.Equal(1, committed.CommittedCount);
        var albumId = Assert.Single(committed.CreatedTargets).Value;
        var persisted = Assert.IsType<MediaLibraryItem>(
            await scope.ServiceProvider.GetRequiredService<IMediaFileBus>()
                .GetByPathAsync(path, cancellationToken));
        Assert.Equal(itemId, persisted.Id);
        Assert.Equal(MediaLibraryCategory.Music, persisted.Category);
        Assert.Equal(albumId, persisted.CollectionId);
        var operations = await organization.GetHistoryAsync(new MediaOrganizationHistoryQuery
        {
            Kind = MediaOrganizationOperationKind.Import
        }, cancellationToken);
        var operation = Assert.Single(operations.Items, value => value.Id == committed.OperationId);
        Assert.Equal(MediaOrganizationOperationKind.Import, operation.Kind);
    }

    [Fact]
    public async Task Refresh_preview_commit_and_undo_round_trip_through_stable_bus_contract()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("organization-bus-roundtrip");
        await using var provider = CreateServices(Path.Combine(directory.Path, "koukei.db"), directory.Path);
        await using (var setup = provider.CreateAsyncScope())
        {
            await setup.ServiceProvider.GetRequiredService<IKoukeiDataGateway>()
                .EnsureReadyAsync(cancellationToken);
        }

        await using var scope = provider.CreateAsyncScope();
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var path = Path.Combine(directory.Path, "Album", "01 - Track.flac");
        var item = await files.ImportFileFixtureAsync(MediaImportRequestFactory.Create(
            "Track",
            path,
            MediaLibraryItemKind.Audio,
            MediaLibraryCategory.Music,
            extension: ".flac",
            album: "Album",
            streams: [new MediaStreamProbeResult { Kind = MediaLibraryStreamKind.Audio, StreamIndex = 0 }]),
            cancellationToken: cancellationToken);
        var originalAlbumId = (await files.GetByPathAsync(path, cancellationToken))!.CollectionId;
        var organization = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();

        var refreshed = await organization.RefreshSuggestionsAsync(new MediaOrganizationRefreshRequest
        {
            ItemIds = [item.Id],
            IncludeOnlineCandidates = false
        }, cancellationToken);

        Assert.Equal(MediaOrganizationSuggestionTaskStatus.Completed, refreshed.Status);
        Assert.Equal(1, refreshed.ProcessedCount);
        var inbox = Assert.Single((await organization.SearchInboxAsync(new MediaOrganizationQuery
        {
            Categories = [MediaLibraryCategory.Music], IncludeAllPlayable = true
        }, cancellationToken)).Items);
        var suggestion = Assert.Single(inbox.Suggestions, value => value.IndexNumber == 1);
        Assert.False(string.IsNullOrWhiteSpace(inbox.Revision));
        Assert.False(string.IsNullOrWhiteSpace(inbox.EvidenceFingerprint));
        Assert.Equal(originalAlbumId, suggestion.ExistingCollectionId);
        var previewRequest = new MediaOrganizationPreviewRequest
        {
            Assignments =
            [
                new MediaOrganizationAssignment
                {
                    ItemId = item.Id,
                    ExpectedRevision = inbox.Revision,
                    ExpectedEvidenceFingerprint = inbox.EvidenceFingerprint,
                    TargetCategory = MediaLibraryCategory.Music,
                    CollectionTarget = new MediaOrganizationTargetRef
                    {
                        DraftKey = "explicit-destination"
                    },
                    IndexNumber = suggestion.IndexNumber
                }
            ],
            DraftTargets =
            [
                new MediaOrganizationDraftTarget
                {
                    DraftKey = "explicit-destination",
                    Kind = MediaCollectionKind.MusicAlbum,
                    Name = "Destination album"
                }
            ]
        };
        var preview = await organization.PreviewAsync(previewRequest, cancellationToken);
        Assert.Equal(1, preview.ValidCount);
        var committed = await organization.CommitAsync(new MediaOrganizationCommitRequest
        {
            PreviewToken = preview.PreviewToken,
            PreviewRequest = previewRequest
        }, cancellationToken);
        Assert.Equal(1, committed.CommittedCount);
        var assignedCollectionId = (await files.GetByPathAsync(path, cancellationToken))!.CollectionId;
        Assert.NotNull(assignedCollectionId);

        Assert.Empty((await organization.SearchInboxAsync(new MediaOrganizationQuery
        {
            Categories = [MediaLibraryCategory.Music],
            IncludeResolved = true
        }, cancellationToken)).Items);
        Assert.Equal(0, (await organization.GetInboxSummaryAsync(new MediaOrganizationQuery
        {
            Categories = [MediaLibraryCategory.Music],
            IncludeResolved = true
        }, cancellationToken)).TotalCount);
        var allPlayableQuery = new MediaOrganizationQuery
        {
            ItemIds = [item.Id],
            Categories = [MediaLibraryCategory.Music],
            IncludeAllPlayable = true,
            IncludeResolved = true
        };
        var organizedItem = Assert.Single((await organization.SearchInboxAsync(
            allPlayableQuery,
            cancellationToken)).Items);
        Assert.Equal(item.Id, organizedItem.ItemId);
        Assert.Equal(assignedCollectionId, organizedItem.CollectionId);
        Assert.Equal(1, (await organization.GetInboxSummaryAsync(
            allPlayableQuery,
            cancellationToken)).TotalCount);
        var latestItem = Assert.IsType<MediaOrganizationInboxItem>(
            await organization.GetItemAsync(item.Id, cancellationToken));
        Assert.Equal(assignedCollectionId, latestItem.CollectionId);
        Assert.Equal(organizedItem.Revision, latestItem.Revision);

        var undoPreview = await organization.PreviewUndoAsync(committed.OperationId!.Value,
            cancellationToken: cancellationToken);
        Assert.Contains(item.Id, undoPreview.RevertibleItemIds);
        var undone = await organization.UndoPreparedAsync(new MediaOrganizationUndoRequest
        {
            OperationId = committed.OperationId.Value
        }, cancellationToken);
        Assert.Equal(1, undone.CommittedCount);
        Assert.Equal(originalAlbumId, (await files.GetByPathAsync(path, cancellationToken))!.CollectionId);
    }

    [Fact]
    public async Task Refresh_reuses_a_claimed_durable_suggestion_task()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("organization-claimed-task");
        await using var provider = CreateServices(Path.Combine(directory.Path, "koukei.db"), directory.Path);
        await using (var setup = provider.CreateAsyncScope())
        {
            await setup.ServiceProvider.GetRequiredService<IKoukeiDataGateway>()
                .EnsureReadyAsync(cancellationToken);
        }

        await using var scope = provider.CreateAsyncScope();
        var item = await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().ImportFileFixtureAsync(
            MediaImportRequestFactory.Create(
                "Queued Track",
                Path.Combine(directory.Path, "queued.flac"),
                MediaLibraryItemKind.Audio,
                MediaLibraryCategory.Music,
                extension: ".flac",
                streams: [new MediaStreamProbeResult { Kind = MediaLibraryStreamKind.Audio, StreamIndex = 0 }]),
            cancellationToken: cancellationToken);
        var queue = scope.ServiceProvider.GetRequiredService<IMediaOrganizationSuggestionQueueBus>();
        var enqueued = await queue.EnqueueAsync(
            MediaOrganizationSuggestionTrigger.Manual,
            [item.Id],
            cancellationToken);
        var work = Assert.IsType<MediaOrganizationSuggestionQueueWorkItem>(
            await queue.ClaimNextAsync(cancellationToken));
        Assert.Equal(enqueued.TaskId, work.TaskId);

        var completed = await scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>()
            .RefreshSuggestionsAsync(new MediaOrganizationRefreshRequest
            {
                TaskId = work.TaskId,
                ItemIds = work.ItemIds,
                Trigger = work.Trigger,
                IncludeOnlineCandidates = false
            }, cancellationToken);

        Assert.Equal(work.TaskId, completed.TaskId);
        Assert.Equal(MediaOrganizationSuggestionTaskStatus.Completed, completed.Status);
        Assert.Null(await queue.ClaimNextAsync(cancellationToken));

        var canceledItem = await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().ImportFileFixtureAsync(
            MediaImportRequestFactory.Create(
                "Canceled Track",
                Path.Combine(directory.Path, "canceled.flac"),
                MediaLibraryItemKind.Audio,
                MediaLibraryCategory.Music,
                extension: ".flac",
                streams: [new MediaStreamProbeResult { Kind = MediaLibraryStreamKind.Audio, StreamIndex = 0 }]),
            cancellationToken: cancellationToken);
        await queue.EnqueueAsync(
            MediaOrganizationSuggestionTrigger.Manual,
            [canceledItem.Id],
            cancellationToken);
        var canceledWork = Assert.IsType<MediaOrganizationSuggestionQueueWorkItem>(
            await queue.ClaimNextAsync(cancellationToken));
        using var canceledSource = new CancellationTokenSource();
        canceledSource.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>().RefreshSuggestionsAsync(
                new MediaOrganizationRefreshRequest
                {
                    TaskId = canceledWork.TaskId,
                    ItemIds = canceledWork.ItemIds,
                    Trigger = canceledWork.Trigger,
                    IncludeOnlineCandidates = false
                },
                canceledSource.Token));
        var persistedStatus = await scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>()
            .MediaOrganizationSuggestionTasks.AsNoTracking()
            .Where(value => value.Id == canceledWork.TaskId)
            .Select(value => value.Status)
            .SingleAsync(cancellationToken);
        Assert.Equal(Koukei.Data.Enums.MediaOrganizationSuggestionTaskStatus.Canceled, persistedStatus);
    }

    private static MediaOrganizationSuggestionInput Music(string fileName, string? album) => new()
    {
        ItemId = Guid.NewGuid(),
        Name = Path.GetFileNameWithoutExtension(fileName),
        Path = Path.Combine("C:\\Music", album ?? "Unsorted", fileName),
        Category = MediaLibraryCategory.Music,
        Album = album,
        Revision = "r1"
    };

    private sealed class FakeStructureProvider : IMetadataStructureProvider
    {
        public string Key => "fake-structure";

        public string DisplayName => "Fake Structure";

        public MetadataProviderCapabilities Capabilities =>
            MetadataProviderCapabilities.StructureCandidates;

        public IReadOnlySet<Koukei.Metadata.Models.MetadataMediaKind> SupportedMediaKinds { get; } =
            new HashSet<Koukei.Metadata.Models.MetadataMediaKind>
            {
                Koukei.Metadata.Models.MetadataMediaKind.Movie
            };

        public ValueTask<MetadataProviderResult<IReadOnlyList<Koukei.Metadata.Models.MetadataStructureCandidate>>>
            GetStructureCandidatesAsync(
                MetadataStructureLookup lookup,
                CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<Koukei.Metadata.Models.MetadataStructureCandidate> values =
            [
                new(
                    Key,
                    "collection-1",
                    MetadataStructureKind.MovieSeries,
                    "Suggested Collection",
                    Confidence: 0.9,
                    Evidence:
                    [
                        new Koukei.Metadata.Models.MetadataStructureEvidence(
                            Koukei.Metadata.Models.MetadataStructureEvidenceKind.ProviderSearch,
                            "A remote provider suggested this collection.")
                    ])
            ];
            return ValueTask.FromResult(new MetadataProviderResult<
                IReadOnlyList<Koukei.Metadata.Models.MetadataStructureCandidate>>(values));
        }
    }

    private sealed class EmptyCredentialProvider : IMetadataCredentialProvider
    {
        public ValueTask<string?> GetCredentialAsync(
            string providerKey,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<string?>(null);
        }
    }

    [Fact]
    public async Task Organization_commits_notify_once_and_never_before_outer_commit_or_after_failure()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("organization-notifications");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), directory.Path);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Movie" };
        db.Add(movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        async Task<MediaOrganizationCommitRequest> Request()
        {
            var item = (await bus.GetItemAsync(movie.Id, token))!;
            var request = new MediaOrganizationPreviewRequest { Assignments = [new() { ItemId = movie.Id,
                ExpectedRevision = item.Revision, TargetCategory = MediaLibraryCategory.Movie,
                Resolution = MediaOrganizationResolutionKind.KeepIndependent }] };
            var preview = await bus.PreviewAsync(request, token);
            return new() { PreviewRequest = request, PreviewToken = preview.PreviewToken };
        }
        var commit = await bus.CommitAsync(await Request(), token);
        Assert.Equal(1, commit.CommittedCount); Assert.Equal(baseline + 1, changes.Revision);
        Assert.Null((await bus.AutoResolveAsync(new() { ItemIds = [movie.Id] }, token)).OperationId);
        Assert.Equal(baseline + 1, changes.Revision);
        var undo = await bus.UndoPreparedAsync(new() { OperationId = commit.OperationId!.Value }, token);
        Assert.Equal(1, undo.CommittedCount); Assert.Equal(baseline + 2, changes.Revision);
        var automatic = await bus.AutoResolveAsync(new() { ItemIds = [movie.Id] }, token);
        Assert.Equal(1, automatic.KeptIndependentCount); Assert.Equal(baseline + 3, changes.Revision);
        await bus.RefreshSuggestionsAsync(new() { ItemIds = [movie.Id], IncludeOnlineCandidates = false }, token);
        Assert.Equal(baseline + 4, changes.Revision);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_suggestion_notification BEFORE INSERT ON MediaOrganizationSuggestionTasks BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => bus.RefreshSuggestionsAsync(new() { ItemIds = [movie.Id], IncludeOnlineCandidates = false }, token));
        Assert.Equal(baseline + 4, changes.Revision);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_suggestion_notification", token);
        var second = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Second" };
        db.Add(second); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        await using (var outer = await db.Database.BeginTransactionAsync(token))
        {
            await bus.CommitAsync(await Request(), token);
            Assert.Equal(1, (await bus.AutoResolveAsync(new() { ItemIds = [second.Id] }, token)).KeptIndependentCount);
            await bus.RefreshSuggestionsAsync(new() { ItemIds = [movie.Id], IncludeOnlineCandidates = false }, token);
            await bus.UndoPreparedAsync(new() { OperationId = automatic.OperationId!.Value }, token);
            Assert.Equal(baseline + 4, changes.Revision);
            await outer.RollbackAsync(token);
        }
        Assert.Equal(baseline + 4, changes.Revision);
        Assert.False(await db.MediaOrganizationResolutions.AnyAsync(x => x.ItemId == second.Id, token));
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_notification BEFORE INSERT ON MediaOrganizationOperations BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => bus.UndoPreparedAsync(new() { OperationId = automatic.OperationId!.Value }, token));
        var failedRequest = await Request();
        await Assert.ThrowsAsync<DbUpdateException>(() => bus.CommitAsync(failedRequest, token));
        Assert.Equal(baseline + 4, changes.Revision);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_notification", token);
        await bus.CommitAsync(failedRequest, token);
        Assert.Equal(baseline + 5, changes.Revision);
        var stale = await bus.CommitAsync(failedRequest, token);
        Assert.Equal(0, stale.CommittedCount); Assert.Null(stale.OperationId);
        Assert.Equal(baseline + 5, changes.Revision);
    }

    [Fact]
    public async Task Organized_import_direct_and_lifecycle_publish_once_and_skip_outer_and_failed_commits()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("organized-import-notifications");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), directory.Path);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        async Task<MediaOrganizationImportCommitRequest> Request(string name)
        {
            var id = Guid.NewGuid();
            var request = new MediaOrganizationImportPreviewRequest
            {
                Items = [new() { ItemId = id, Item = MediaImportRequestFactory.Create(name,
                    Path.Combine(directory.Path, name + ".flac"), MediaLibraryItemKind.Audio,
                    MediaLibraryCategory.OtherAudio, extension: ".flac") }],
                Organization = new() { Assignments = [new() { ItemId = id, TargetCategory = MediaLibraryCategory.AudioRecording }] }
            };
            var preview = await bus.PreviewImportAsync(request, token);
            Assert.Equal(1, preview.ValidCount);
            return new() { PreviewRequest = request, PreviewToken = preview.PreviewToken };
        }
        Assert.Equal(1, (await bus.CommitImportAsync(await Request("Direct"), token)).CommittedCount);
        Assert.Equal(baseline + 1, changes.Revision);
        Assert.Equal(1, (await lifecycle.CreateOrganizedMediaAsync(await Request("Lifecycle"), token)).CommittedCount);
        Assert.Equal(baseline + 2, changes.Revision);
        await using (var outer = await db.Database.BeginTransactionAsync(token))
        {
            Assert.Equal(1, (await lifecycle.CreateOrganizedMediaAsync(await Request("Outer"), token)).CommittedCount);
            Assert.Equal(baseline + 2, changes.Revision); await outer.RollbackAsync(token);
        }
        Assert.Equal(2, await db.MediaItems.CountAsync(token));
        Assert.Equal(baseline + 2, changes.Revision);
        var failed = await Request("Failure");
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_import_notification BEFORE INSERT ON MediaOrganizationOperations BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => bus.CommitImportAsync(failed, token));
        Assert.Equal(baseline + 2, changes.Revision);
        Assert.Equal(2, await db.MediaItems.CountAsync(token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_import_notification", token);
        Assert.Equal(1, (await bus.CommitImportAsync(failed, token)).CommittedCount);
        Assert.Equal(baseline + 3, changes.Revision);
    }

    [Fact]
    public async Task Target_revision_change_rejects_old_bus_preview_without_notifying()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("organization-target-revision");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), directory.Path);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Movie" };
        var target = new Koukei.Data.Entities.Video.Movie.MovieSeries { Name = "Collection" };
        db.AddRange(movie, target); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        var input = (await bus.GetItemAsync(movie.Id, token))!;
        var request = new MediaOrganizationPreviewRequest { Assignments = [new() { ItemId = movie.Id,
            ExpectedRevision = input.Revision, TargetCategory = MediaLibraryCategory.Movie,
            CollectionTarget = new() { ExistingId = target.Id } }] };
        var preview = await bus.PreviewAsync(request, token); Assert.Equal(1, preview.ValidCount);
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        await db.MediaItems.Where(x => x.Id == target.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1), token);
        Assert.Equal(input.Revision, (await bus.GetItemAsync(movie.Id, token))!.Revision);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken }, token));
        Assert.Equal(baseline, changes.Revision); Assert.Empty(await db.MediaMemberships.ToListAsync(token));
        var fresh = await bus.PreviewAsync(request, token); Assert.NotEqual(preview.PreviewToken, fresh.PreviewToken);
        Assert.Equal(1, (await bus.CommitAsync(new() { PreviewRequest = request, PreviewToken = fresh.PreviewToken }, token)).CommittedCount);
        Assert.Equal(baseline + 1, changes.Revision);
    }

    [Fact]
    public async Task Undo_bus_requires_original_token_and_selection_and_preserves_conflicting_work()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("organization-undo-confirmation");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), directory.Path);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
        var first = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Same" };
        var second = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Same" };
        db.AddRange(first, second); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        var automatic = await bus.AutoResolveAsync(new() { ItemIds = [first.Id, second.Id] }, token);
        var preview = await bus.PreviewUndoAsync(automatic.OperationId!.Value, cancellationToken: token);
        Assert.Equal(2, preview.SelectedItemIds.Count); Assert.False(string.IsNullOrWhiteSpace(preview.PreviewToken));
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        await Assert.ThrowsAsync<ArgumentException>(() => bus.UndoAsync(new() { OperationId = preview.OperationId }, token));
        await db.MediaItems.Where(x => x.Id == second.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1)
            .SetProperty(y => y.Name, "User changed"), token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.UndoAsync(new() { OperationId = preview.OperationId,
            ItemIds = preview.SelectedItemIds, PreviewToken = preview.PreviewToken }, token));
        Assert.Equal(baseline, changes.Revision); Assert.Single(await db.MediaOrganizationOperations.ToListAsync(token));
        var fresh = await bus.PreviewUndoAsync(preview.OperationId, cancellationToken: token);
        Assert.Equal(2, fresh.SelectedItemIds.Count); Assert.Equal(first.Id, Assert.Single(fresh.RevertibleItemIds));
        Assert.Equal(second.Id, Assert.Single(fresh.Conflicts).ItemId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.UndoAsync(new() { OperationId = fresh.OperationId,
            ItemIds = fresh.RevertibleItemIds, PreviewToken = fresh.PreviewToken }, token));
        Assert.Equal(baseline, changes.Revision);
        var result = await bus.UndoAsync(new() { OperationId = fresh.OperationId,
            ItemIds = fresh.SelectedItemIds, PreviewToken = fresh.PreviewToken }, token);
        Assert.Equal(1, result.CommittedCount); Assert.Equal(1, result.ExcludedCount);
        Assert.Equal(baseline + 1, changes.Revision);
        Assert.Equal("User changed", await db.MediaItems.Where(x => x.Id == second.Id).Select(x => x.Name).SingleAsync(token));
    }

    [Fact]
    public async Task Organization_and_undo_invalidate_open_metadata_editors_even_without_parent_changes()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("organization-metadata-versions");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), directory.Path);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Original" };
        db.Add(movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var organization = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var before = (await metadata.GetItemEditorAsync(movie.Id, token))!;
        var automatic = await organization.AutoResolveAsync(new() { ItemIds = [movie.Id] }, token);
        Assert.Equal(1, automatic.KeptIndependentCount);
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        var organized = (await metadata.GetItemEditorAsync(movie.Id, token))!;
        Assert.True(organized.Revision > before.Revision);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => metadata.SaveItemEditorAsync(new MetadataEditRequest
            { Item = before with { Name = "Stale edit" }, ChangedFields = new HashSet<Koukei.Application.Models.MetadataField> { Koukei.Application.Models.MetadataField.Name } }, token));
        Assert.Equal(baseline, changes.Revision);
        var preview = await organization.PreviewUndoAsync(automatic.OperationId!.Value, cancellationToken: token);
        Assert.Equal(1, (await organization.UndoAsync(new() { OperationId = preview.OperationId,
            PreviewToken = preview.PreviewToken, ItemIds = preview.SelectedItemIds }, token)).CommittedCount);
        var restored = (await metadata.GetItemEditorAsync(movie.Id, token))!;
        Assert.True(restored.Revision > organized.Revision);
        Assert.Equal("Original", restored.Name);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => metadata.SaveItemEditorAsync(new MetadataEditRequest
            { Item = organized with { Name = "Another stale edit" }, ChangedFields = new HashSet<Koukei.Application.Models.MetadataField> { Koukei.Application.Models.MetadataField.Name } }, token));
        Assert.Equal(baseline + 1, changes.Revision);
        Assert.Empty(await db.MediaMemberships.ToListAsync(token));
    }

    [Fact]
    public async Task Qualified_draft_source_identity_survives_bus_preview_commit_and_reads()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("organization-source-qualification");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), directory.Path);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Movie" };
        db.Add(movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        async Task<MediaOrganizationPreviewRequest> Request(bool conflict)
        {
            var item = (await bus.GetItemAsync(movie.Id, token))!;
            return new() { Assignments = [new() { ItemId = movie.Id, ExpectedRevision = item.Revision,
                TargetCategory = MediaLibraryCategory.Movie, CollectionTarget = new() { DraftKey = "collection" } }],
                DraftTargets = [new() { DraftKey = "collection", Name = "Collection", Kind = MediaCollectionKind.MovieSeries,
                    ExternalIds = conflict ? [new("tmdb", "42", ResourceType: "collection"), new("tmdb", "42", ResourceType: "movie")]
                        : [new(" TMDB ", " 42 ", IsPrimary: true), new("tmdb", "42", ResourceType: " Collection ")] }] };
        }
        var request = await Request(false); var preview = await bus.PreviewAsync(request, token);
        var identity = Assert.Single(Assert.Single(preview.DraftTargets).ExternalIds);
        Assert.Equal("tmdb", identity.ProviderKey); Assert.Equal("42", identity.Value); Assert.Equal("collection", identity.ResourceType);
        var committed = await bus.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken }, token);
        var id = committed.CreatedTargets["collection"];
        var stored = await db.MediaMetadataExternalIds.AsNoTracking().SingleAsync(x => x.ItemId == id, token);
        Assert.Equal("collection", stored.ResourceType);
        var editor = (await scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>().GetItemEditorAsync(id, token))!;
        Assert.Equal("collection", Assert.Single(editor.ExternalIds).ResourceType);
        var target = Assert.Single((await bus.GetTargetsAsync(new() { Kind = MediaCollectionKind.MovieSeries, OnlyUnmanaged = true }, token)).Items);
        Assert.Equal(id, target.Id); Assert.Equal("collection", Assert.Single(target.ExternalIds).ResourceType);
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        var ambiguous = await Request(true);
        await Assert.ThrowsAsync<ArgumentException>(() => bus.PreviewAsync(ambiguous, token));
        Assert.Equal(baseline, changes.Revision); Assert.Single(await db.MovieSeries.ToListAsync(token));
    }

    [Fact]
    public async Task Changed_import_inventory_rejects_bus_preview_without_notification_and_fresh_retry_commits_once()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("organization-inventory");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), directory.Path);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
        var path = Path.Combine(directory.Path, "song.flac");
        var file = new Koukei.Data.Entities.MediaFile { Path = path, Container = "original" };
        db.Add(file); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var id = Guid.NewGuid();
        var request = new MediaOrganizationImportPreviewRequest
        {
            Items = [new() { ItemId = id, Item = MediaImportRequestFactory.Create("Recording", path,
                MediaLibraryItemKind.Audio, MediaLibraryCategory.OtherAudio, extension: ".flac") }],
            Organization = new() { Assignments = [new() { ItemId = id, TargetCategory = MediaLibraryCategory.AudioRecording }] }
        };
        var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        var preview = await bus.PreviewImportAsync(request, token); Assert.Equal(1, preview.ValidCount);
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        await db.MediaFiles.Where(x => x.Id == file.Id).ExecuteUpdateAsync(x => x
            .SetProperty(y => y.ContentRevision, y => y.ContentRevision + 1).SetProperty(y => y.Container, "newer"), token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.CommitImportAsync(new()
            { PreviewRequest = request, PreviewToken = preview.PreviewToken }, token));
        Assert.Equal(baseline, changes.Revision); Assert.Empty(await db.MediaItems.ToListAsync(token));
        Assert.Equal("newer", await db.MediaFiles.Where(x => x.Id == file.Id).Select(x => x.Container).SingleAsync(token));
        var fresh = await bus.PreviewImportAsync(request, token); Assert.NotEqual(preview.PreviewToken, fresh.PreviewToken);
        var commit = new MediaOrganizationImportCommitRequest { PreviewRequest = request, PreviewToken = fresh.PreviewToken };
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_inventory_bus BEFORE INSERT ON MediaOrganizationOperations BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => bus.CommitImportAsync(commit, token));
        Assert.Equal(baseline, changes.Revision); Assert.Empty(await db.MediaItems.ToListAsync(token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_inventory_bus", token);
        Assert.Equal(1, (await bus.CommitImportAsync(commit, token)).CommittedCount);
        Assert.Equal(baseline + 1, changes.Revision);
        Assert.Equal(file.Id, (await db.VersionParts.SingleAsync(token)).FileId);
    }

    private static ServiceProvider CreateServices(string databasePath, string workingDirectory)
    {
        var services = new ServiceCollection().AddKoukeiApplication(databasePath);
        services.AddSingleton<MetadataProviderRegistry>();
        services.AddSingleton<MetadataCandidateScorer>();
        services.AddSingleton<MetadataMergePlanner>();
        services.AddSingleton<IMetadataCredentialProvider, EmptyCredentialProvider>();
        services.AddSingleton<LocalImageDiscovery>();
        services.AddSingleton<IMetadataImageStore>(_ => new MetadataImageStore(
            new HttpClient(), Path.Combine(Path.GetDirectoryName(databasePath)!, "Assets", "Images")));
        services.AddSingleton<NfoMetadataWriter>();
        return services.BuildServiceProvider();
    }
}
