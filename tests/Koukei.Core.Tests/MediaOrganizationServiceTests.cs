using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using AudioItem = Koukei.Data.Entities.Audio.Audio;

namespace Koukei.Core.Tests;

public sealed class MediaOrganizationServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Suggestion_inputs_use_scoped_cursors_and_honor_all_playable_including_grouped(bool explicitIds)
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var parent = new AudioBookSeries { Name = "Container" };
        var timestamp = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var items = Enumerable.Range(0, 7).Select(i => new AudioBook
        { Name = "Shared", DateCreated = timestamp.AddDays(i / 3),
            Membership = i < 2 ? MediaMembership.ForParent(parent) : null }.WithMediaFile($"C:\\media\\input-{i}.flac")).ToArray();
        db.Add(parent);
        db.AddRange(items);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var ids = items.Select(x => x.Id).ToArray();
        var service = new MediaOrganizationService(db);
        MediaOrganizationSuggestionInputQuery Query(string? cursor = null, int take = 2) => new()
        { Cursor = cursor, Take = take, ItemIds = explicitIds ? ids : null,
            InboxQuery = explicitIds ? null : new() { SearchText = "Shared", IncludeAllPlayable = true, IncludeResolved = true } };
        var first = await service.GetSuggestionInputsAsync(Query());
        var actual = first.Items.ToList();
        var next = first.NextCursor;
        while (next is not null)
        {
            var page = await service.GetSuggestionInputsAsync(Query(next));
            Assert.Equal(actual.Count, page.Skip);
            Assert.Equal(7, page.TotalCount);
            actual.AddRange(page.Items);
            Assert.True(actual.Count <= 7);
            next = page.NextCursor;
        }
        Assert.Equal(items.OrderByDescending(x => x.DateCreated).ThenBy(x => x.Id.ToString(), StringComparer.Ordinal).Select(x => x.Id), actual.Select(x => x.ItemId));
        Assert.All(actual, x => Assert.False(string.IsNullOrWhiteSpace(x.Revision)));
        Assert.Equal(2, actual.Count(x => x.CollectionId == parent.Id));
        Assert.Equal(5, (await service.GetSuggestionInputsAsync(new())).TotalCount);
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetSuggestionInputsAsync(new()
        { Cursor = first.NextCursor, ItemIds = ids.Take(6).ToArray() }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetSuggestionInputsAsync(new()
        { Cursor = first.NextCursor, InboxQuery = new() { IncludeAllPlayable = false } }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetSuggestionInputsAsync(new()
        { ItemIds = ids, InboxQuery = new() }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetSuggestionInputsAsync(new() { Cursor = "invalid" }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetHistoryAsync(new() { Cursor = first.NextCursor }));
        var keep = first.Items.Select(x => x.ItemId).Append(parent.Id).ToArray();
        await db.MediaItems.IgnoreAutoIncludes().Where(x => !keep.Contains(x.Id)).ExecuteDeleteAsync();
        var last = await service.GetSuggestionInputsAsync(Query(first.NextCursor));
        Assert.Empty(last.Items);
        Assert.Null(last.NextCursor);
    }

    [Fact]
    public async Task Inbox_cursor_preserves_timestamp_ties_scope_and_ends_after_deletion()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var timestamp = new DateTimeOffset(2025, 1, 2, 0, 0, 0, TimeSpan.Zero);
        var items = Enumerable.Range(0, 7).Select(i => new AudioBook
        { Name = "Shared", DateCreated = timestamp.AddDays(i < 4 ? 0 : i) }.WithMediaFile($"C:\\media\\cursor-{i}.flac")).ToArray();
        db.AddRange(items);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        MediaOrganizationQuery Query(string? cursor = null, int take = 2) => new()
        { Cursor = cursor, Take = take, IncludeResolved = true, IncludeAllPlayable = true, SearchText = "Shared" };
        var expected = await service.SearchInboxAsync(Query(take: 60));
        var first = await service.SearchInboxAsync(Query());
        var actual = first.Items.Select(x => x.ItemId).ToList();
        var next = first.NextCursor;
        while (next is not null)
        {
            var page = await service.SearchInboxAsync(Query(next));
            Assert.Equal(7, page.TotalCount);
            Assert.Equal(actual.Count, page.Skip);
            actual.AddRange(page.Items.Select(x => x.ItemId));
            Assert.True(actual.Count <= 7);
            next = page.NextCursor;
        }
        Assert.Equal(expected.Items.Select(x => x.ItemId), actual);
        Assert.Equal(7, actual.Distinct().Count());
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchInboxAsync(new()
        { Cursor = first.NextCursor, IncludeResolved = false, IncludeAllPlayable = true, SearchText = "Shared" }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchInboxAsync(new()
        { Cursor = first.NextCursor, IncludeResolved = true, IncludeAllPlayable = true, SearchText = "Different" }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchInboxAsync(new() { Cursor = "invalid" }));
        var keep = first.Items.Select(x => x.ItemId).ToArray();
        await db.MediaItems.IgnoreAutoIncludes().Where(x => !keep.Contains(x.Id)).ExecuteDeleteAsync();
        var last = await service.SearchInboxAsync(Query(first.NextCursor));
        Assert.Empty(last.Items);
        Assert.Null(last.NextCursor);
        Assert.Equal(7, last.TotalCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Organizing_across_libraries_and_undo_preserve_independent_inclusions(bool collectAfterSave)
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var first = new MediaLibrary { Name = "First" };
        var second = new MediaLibrary { Name = "Second" };
        var one = new AudioItem { Name = "One", LibraryMemberships = [new() { Library = first }] }.WithMediaFile("one.flac");
        var two = new AudioItem { Name = "Two", LibraryMemberships = [new() { Library = second }] }.WithMediaFile("two.flac");
        db.AddRange(one, two);
        await db.SaveChangesAsync();
        var service = new MediaOrganizationService(db);
        var inputs = await service.GetSuggestionInputsAsync(new() { ItemIds = [one.Id, two.Id] });
        var request = new MediaOrganizationPreviewRequest
        {
            Assignments = inputs.Items.Select(input => new MediaOrganizationAssignment
            {
                ItemId = input.ItemId, ExpectedRevision = input.Revision, TargetKind = MediaItemKind.Music,
                CollectionTarget = new() { DraftKey = "shared" }
            }).ToArray(),
            DraftTargets = [new() { DraftKey = "shared", Kind = MediaItemKind.MusicAlbum, Name = "Shared" }]
        };
        var preview = await service.PreviewAsync(request);
        Assert.Equal(2, preview.ValidCount);
        var result = await service.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken });
        var albumId = result.CreatedTargets["shared"];
        Assert.Equal(2, result.CommittedCount);
        Assert.Equal(2, await db.LibraryMemberships.CountAsync());
        Assert.False(await db.LibraryMemberships.AnyAsync(link => link.ItemId == albumId));
        if (collectAfterSave)
        {
            db.LibraryMemberships.Add(new() { ItemId = albumId, LibraryId = first.Id });
            await db.SaveChangesAsync();
        }
        var operationId = Assert.IsType<Guid>(result.OperationId);
        var undoPreview = await service.PreviewUndoAsync(operationId);
        Assert.Equal(!collectAfterSave, undoPreview.DeletableStructureIds.Contains(albumId));
        var undo = await service.UndoPreparedAsync(new() { OperationId = operationId });
        Assert.Equal(2, undo.CommittedCount);
        Assert.Equal(collectAfterSave, await db.MusicAlbums.AnyAsync(album => album.Id == albumId));
        Assert.Equal(first.Id, await db.LibraryMemberships.Where(link => link.ItemId == one.Id).Select(link => link.LibraryId).SingleAsync());
        Assert.Equal(second.Id, await db.LibraryMemberships.Where(link => link.ItemId == two.Id).Select(link => link.LibraryId).SingleAsync());
    }

    [Fact]
    public async Task Library_filters_use_direct_inclusions_for_shared_targets_and_unmanaged_work()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var first = new MediaLibrary { Name = "First" };
        var second = new MediaLibrary { Name = "Second" };
        var shared = new MusicAlbum { Name = "Same" };
        var independent = new MusicAlbum { Name = "Same" };
        var uncollected = new MusicAlbum { Name = "Same" };
        var track = new Music { Name = "Shared track" }.WithMediaFile("shared.flac");
        var loose = new Music { Name = "Loose track" }.WithMediaFile("loose.flac");
        shared.LibraryMemberships.Add(new() { Library = first });
        shared.LibraryMemberships.Add(new() { Library = second });
        independent.LibraryMemberships.Add(new() { Library = first });
        track.LibraryMemberships.Add(new() { Library = second });
        db.AddRange(first, second, shared, independent, uncollected, track, loose);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        var targets = await service.GetTargetsAsync(new() { Kind = MediaItemKind.MusicAlbum, LibraryId = second.Id });
        var target = Assert.Single(targets.Items);
        Assert.Equal(shared.Id, target.Id);
        Assert.Null(target.LibraryId);
        Assert.Equal(new[] { first.Id, second.Id }.Order(), target.LibraryIds);
        Assert.Equal(MediaCollectionScopeKind.Library, target.ScopeKind);
        Assert.Equal(2, (await service.GetTargetsAsync(new() { LibraryId = first.Id, Take = 1 })).TotalCount);
        Assert.Equal(uncollected.Id, Assert.Single((await service.GetTargetsAsync(new() { OnlyUnmanaged = true })).Items).Id);
        var inputs = await service.GetSuggestionInputsAsync(new() { InboxQuery = new() { LibraryId = second.Id, IncludeAllPlayable = true } });
        Assert.Equal(track.Id, Assert.Single(inputs.Items).ItemId);
        Assert.Equal([second.Id], Assert.Single(inputs.Items).LibraryIds);
        var unmanaged = await service.GetSuggestionInputsAsync(new() { InboxQuery = new() { OnlyUnmanaged = true, IncludeAllPlayable = true } });
        Assert.Equal(loose.Id, Assert.Single(unmanaged.Items).ItemId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_ignores_generated_cover_changes_but_preserves_edited_formal_artwork(bool formal)
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var audio = new AudioItem { Name = "Track" }.WithMediaFile("C:\\media\\cache-independent.flac");
        db.Add(audio); await db.SaveChangesAsync();
        var service = new MediaOrganizationService(db);
        var input = Assert.Single((await service.GetSuggestionInputsAsync(new() { ItemIds = [audio.Id], Take = 1 })).Items);
        var request = new MediaOrganizationPreviewRequest
        {
            Assignments = [new()
            {
                ItemId = audio.Id, ExpectedRevision = input.Revision, TargetKind = MediaItemKind.Music,
                CollectionTarget = new() { DraftKey = "album:new" }
            }],
            DraftTargets = [new() { DraftKey = "album:new", Kind = MediaItemKind.MusicAlbum, Name = "New album" }]
        };
        var preview = await service.PreviewAsync(request);
        var result = await service.CommitAsync(new() { PreviewToken = preview.PreviewToken, PreviewRequest = request });
        var operation = Assert.IsType<Guid>(result.OperationId);
        var albumId = result.CreatedTargets["album:new"];
        db.ChangeTracker.Clear();
        var album = await db.MusicAlbums.SingleAsync(value => value.Id == albumId);
        var revision = album.Revision;
        if (formal)
        {
            album.Artwork.Add(new MediaArtwork
            {
                ImageType = LinkedImageType.Primary, IsUserSelected = true,
                Asset = new ArtworkAsset
                {
                    RelativePath = "Images/manual.png", ContentHash = new string('a', 64),
                    ContentType = "image/png", FileSize = 12
                }
            });
        }
        else
        {
            await new MediaLibraryService(db).RegisterThumbnailAsync(albumId, "generated-cover.png");
        }
        await db.SaveChangesAsync();
        Assert.Equal(formal ? revision + 1 : revision, album.Revision);
        db.ChangeTracker.Clear();
        var undo = await service.PreviewUndoAsync(operation);
        Assert.Equal(!formal, undo.DeletableStructureIds.Contains(albumId));
        await service.UndoPreparedAsync(new() { OperationId = operation });
        Assert.Equal(formal, await db.MusicAlbums.AnyAsync(value => value.Id == albumId));
    }

    [Fact]
    public async Task Changing_album_preserves_the_unchanged_disc_number_in_preview_and_commit()
    {
        await using var database = await TestDatabase.CreateAsync();
        var oldAlbum = new MusicAlbum { Name = "Original album" };
        var newAlbum = new MusicAlbum { Name = "Target album" };
        var track = new Music { Name = "Disc two", ParentIndexNumber = 2, IndexNumber = 7, TrackNumber = 7, Membership =Koukei.Data.Entities.MediaMembership.Create(oldAlbum.Id) }.WithMediaFile("disc-two.flac");
        database.Context.AddRange(oldAlbum, newAlbum, track);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var service = new MediaOrganizationService(database.Context);
        var item = (await service.GetItemAsync(track.Id))!;
        var request = new MediaOrganizationPreviewRequest
        {
            Assignments = [new() { ItemId = track.Id, ExpectedRevision = item.Revision,
                ExpectedEvidenceFingerprint = item.EvidenceFingerprint, TargetKind = MediaItemKind.Music,
                CollectionTarget = new() { ExistingId = newAlbum.Id }, IndexNumber = item.IndexNumber, ParentIndexNumber = item.ParentIndexNumber }]
        };
        var preview = await service.PreviewAsync(request);
        Assert.Equal(2, Assert.Single(preview.Items).TargetParentIndexNumber);
        var result = await service.CommitAsync(new() { PreviewToken = preview.PreviewToken, PreviewRequest = request });
        Assert.Equal(1, result.CommittedCount);
        var updated = (await service.GetItemAsync(track.Id))!;
        Assert.Equal(newAlbum.Id, updated.CollectionId);
        Assert.Equal(2, updated.ParentIndexNumber);
        Assert.Equal(7, updated.IndexNumber);
    }
    [Fact]
    public async Task Automatic_resolution_applies_unique_exact_candidate_as_undoable_operation()
    {
        await using var database = await TestDatabase.CreateAsync();
        var album = new MusicAlbum { Name = "Exact Album" };
        var track = new Music { Name = "Track" };
        database.Context.AddRange(album, track);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var service = new MediaOrganizationService(database.Context);
        await service.RefreshSuggestionsAsync(new MediaOrganizationSuggestionRefreshRequest
        {
            Trigger = MediaOrganizationSuggestionTrigger.Import,
            Items =
            [
                new MediaOrganizationSuggestionRefreshItem
                {
                    ItemId = track.Id,
                    EvidenceFingerprint = "exact-v1",
                    Suggestions =
                    [
                        new MediaOrganizationSuggestionValue
                        {
                            TargetKind = MediaItemKind.Music,
                            ExistingCollectionId = album.Id,
                            CollectionName = album.Name,
                            Confidence = MediaOrganizationConfidence.Exact,
                            Reason = "Exact external identifier"
                        }
                    ]
                }
            ]
        });

        var result = await service.AutoResolveAsync(new MediaOrganizationAutoResolveRequest
        {
            ItemIds = [track.Id]
        });

        Assert.Equal(1, result.AppliedCount);
        Assert.Equal(0, result.NeedsAttentionCount);
        Assert.NotNull(result.OperationId);
        database.Context.ChangeTracker.Clear();
        Assert.Equal(album.Id, ((await database.Context.MusicTracks.SingleAsync()).Membership == null ? (Guid?)null : (await database.Context.MusicTracks.SingleAsync()).Membership.ParentId));
        var resolution = await database.Context.MediaOrganizationResolutions.SingleAsync();
        Assert.Equal(MediaOrganizationResolutionOrigin.Automatic, resolution.Origin);
        Assert.Equal(
            MediaOrganizationOperationKind.AutoOrganize,
            (await database.Context.MediaOrganizationOperations.SingleAsync()).Kind);
    }

    [Fact]
    public async Task Automatic_resolution_keeps_standalone_movie_but_leaves_low_confidence_track_for_review()
    {
        await using var database = await TestDatabase.CreateAsync();
        var movie = new Movie { Name = "Standalone movie" };
        var track = new Music { Name = "Uncertain track" };
        database.Context.AddRange(movie, track);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var service = new MediaOrganizationService(database.Context);
        await service.RefreshSuggestionsAsync(new MediaOrganizationSuggestionRefreshRequest
        {
            Trigger = MediaOrganizationSuggestionTrigger.Import,
            Items =
            [
                new MediaOrganizationSuggestionRefreshItem
                {
                    ItemId = track.Id,
                    EvidenceFingerprint = "low-v1",
                    Suggestions =
                    [
                        new MediaOrganizationSuggestionValue
                        {
                            TargetKind = MediaItemKind.Music,
                            CollectionDraftKey = "maybe-album",
                            CollectionName = "Maybe Album",
                            Confidence = MediaOrganizationConfidence.Low,
                            Reason = "Directory name only"
                        }
                    ]
                }
            ]
        });

        var result = await service.AutoResolveAsync(new MediaOrganizationAutoResolveRequest
        {
            ItemIds = [movie.Id, track.Id]
        });

        Assert.Equal(1, result.KeptIndependentCount);
        Assert.Equal(1, result.NeedsAttentionCount);
        database.Context.ChangeTracker.Clear();
        var movieResolution = await database.Context.MediaOrganizationResolutions
            .SingleAsync(value => value.ItemId == movie.Id);
        Assert.Equal(MediaOrganizationResolutionKind.KeepIndependent, movieResolution.Kind);
        Assert.Equal(MediaOrganizationResolutionOrigin.SystemDefault, movieResolution.Origin);
        Assert.False(await database.Context.MediaOrganizationResolutions
            .AnyAsync(value => value.ItemId == track.Id));
    }

    [Fact]
    public async Task Automatic_resolution_does_not_override_user_decision_when_evidence_changes()
    {
        await using var database = await TestDatabase.CreateAsync();
        var album = new AudioBookSeries { Name = "Album" };
        var track = new AudioBook { Name = "Track" };
        database.Context.AddRange(album, track);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var service = new MediaOrganizationService(database.Context);
        var inbox = Assert.Single((await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            SearchText = track.Name,
            Take = 10
        })).Items);
        var keepRequest = new MediaOrganizationPreviewRequest
        {
            Assignments = [Keep(track.Id, inbox.Revision)]
        };
        var keepPreview = await service.PreviewAsync(keepRequest);
        await service.CommitAsync(new MediaOrganizationCommitRequest
        {
            PreviewToken = keepPreview.PreviewToken,
            PreviewRequest = keepRequest
        });
        await service.RefreshSuggestionsAsync(new MediaOrganizationSuggestionRefreshRequest
        {
            Trigger = MediaOrganizationSuggestionTrigger.EvidenceChanged,
            Items =
            [
                new MediaOrganizationSuggestionRefreshItem
                {
                    ItemId = track.Id,
                    EvidenceFingerprint = "new-exact-evidence",
                    Suggestions =
                    [
                        new MediaOrganizationSuggestionValue
                        {
                            TargetKind = MediaItemKind.AudioBook,
                            ExistingCollectionId = album.Id,
                            CollectionName = album.Name,
                            Confidence = MediaOrganizationConfidence.Exact,
                            Reason = "New exact evidence"
                        }
                    ]
                }
            ]
        });

        var result = await service.AutoResolveAsync(new MediaOrganizationAutoResolveRequest
        {
            ItemIds = [track.Id]
        });

        Assert.Equal(0, result.AppliedCount);
        Assert.Equal(0, result.NeedsAttentionCount);
        database.Context.ChangeTracker.Clear();
        Assert.Null(((await database.Context.AudioBooks.SingleAsync()).Membership == null ? (Guid?)null : (await database.Context.AudioBooks.SingleAsync()).Membership.ParentId));
        Assert.Equal(
            MediaOrganizationResolutionOrigin.User,
            (await database.Context.MediaOrganizationResolutions.SingleAsync()).Origin);
    }

    [Fact]
    public async Task Keep_without_suggestion_evidence_hides_until_item_state_changes()
    {
        await using var database = await TestDatabase.CreateAsync();
        var track = new AudioBook
        {
            Name = "Standalone",
            DateLastSaved = DateTimeOffset.UtcNow.AddMinutes(-5)
        }.WithMediaFile("C:\\media\\standalone.flac");
        database.Context.Add(track);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var service = new MediaOrganizationService(database.Context);
        var item = Assert.Single((await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            SearchText = track.Name,
            Take = 10
        })).Items);
        Assert.Null(item.EvidenceFingerprint);
        var assignment = new MediaOrganizationAssignment
        {
            ItemId = track.Id,
            ExpectedRevision = item.Revision,
            TargetKind = MediaItemKind.AudioBook,
            Resolution = MediaOrganizationResolutionKind.KeepIndependent
        };
        var request = new MediaOrganizationPreviewRequest { Assignments = [assignment] };
        var preview = await service.PreviewAsync(request);
        var commit = await service.CommitAsync(new MediaOrganizationCommitRequest
        {
            PreviewToken = preview.PreviewToken,
            PreviewRequest = request
        });
        Assert.Equal(1, commit.CommittedCount);
        Assert.Empty((await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            SearchText = track.Name,
            Take = 10
        })).Items);

        var resolutionDate = await database.Context.MediaOrganizationResolutions
            .Where(value => value.ItemId == track.Id)
            .Select(value => value.DateModified)
            .SingleAsync();
        await database.Context.MediaItems.Where(value => value.Id == track.Id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(value => value.Name, "Standalone changed")
                .SetProperty(value => value.DateLastSaved, resolutionDate.AddSeconds(1)));

        Assert.Single((await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            SearchText = "Standalone changed",
            Take = 10
        })).Items);
    }

    [Fact]
    public async Task All_playable_query_includes_grouped_and_resolved_media_without_changing_inbox_defaults()
    {
        await using var database = await TestDatabase.CreateAsync();
        var album = new AudioBookSeries { Name = "Organized Album" };
        var grouped = new AudioBook
        {
            Name = "Grouped Track",Membership = Koukei.Data.Entities.MediaMembership.ForParent(album)}.WithMediaFile("C:\\media\\Organized Album\\01.flac");
        var resolved = new AudioBook
        {
            Name = "Resolved Track"
        }.WithMediaFile("C:\\media\\resolved.flac");
        database.Context.AddRange(album, grouped, resolved);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var service = new MediaOrganizationService(database.Context);

        var resolvedInboxItem = Assert.Single((await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            SearchText = resolved.Name,
            Take = 10
        })).Items);
        var keepRequest = new MediaOrganizationPreviewRequest
        {
            Assignments = [Keep(resolved.Id, resolvedInboxItem.Revision)]
        };
        var keepPreview = await service.PreviewAsync(keepRequest);
        await service.CommitAsync(new MediaOrganizationCommitRequest
        {
            PreviewToken = keepPreview.PreviewToken,
            PreviewRequest = keepRequest
        });

        Assert.Empty((await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            Take = 10
        })).Items);
        Assert.Equal(0, (await service.GetInboxSummaryAsync()).TotalCount);

        var unresolvedAllPlayable = await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            IncludeAllPlayable = true,
            Take = 10
        });
        Assert.Equal(grouped.Id, Assert.Single(unresolvedAllPlayable.Items).ItemId);

        var allPlayableQuery = new MediaOrganizationQuery
        {
            IncludeAllPlayable = true,
            IncludeResolved = true,
            Take = 10
        };
        var allPlayable = await service.SearchInboxAsync(allPlayableQuery);
        Assert.Equal(2, allPlayable.TotalCount);
        Assert.Equal(
            new[] { grouped.Id, resolved.Id }.Order(),
            allPlayable.Items.Select(value => value.ItemId).Order());

        var summary = await service.GetInboxSummaryAsync(allPlayableQuery);
        Assert.Equal(2, summary.TotalCount);
        Assert.Equal(2, summary.KindCounts[MediaItemKind.AudioBook]);

        var explicitRoute = Assert.Single((await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            ItemIds = [grouped.Id],
            IncludeAllPlayable = true,
            IncludeResolved = true,
            Take = 10
        })).Items);
        Assert.Equal(grouped.Id, explicitRoute.ItemId);
        Assert.Equal(album.Id, explicitRoute.CollectionId);

        var latestGrouped = Assert.IsType<MediaOrganizationInboxItem>(await service.GetItemAsync(grouped.Id));
        Assert.Equal(album.Id, latestGrouped.CollectionId);
        Assert.False(string.IsNullOrWhiteSpace(latestGrouped.Revision));
        Assert.Equal(MediaOrganizationResolutionKind.KeepIndependent,
            (await service.GetItemAsync(resolved.Id))!.Resolution);
        Assert.Null(await service.GetItemAsync(album.Id));
        Assert.Null(await service.GetItemAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Suggestion_inputs_include_consistent_grouped_neighbors_from_same_library_scope()
    {
        await using var database = await TestDatabase.CreateAsync();
        var album = new MusicAlbum { Name = "Known Album" };
        var tag = new Tag { Name = "album-id:known" };
        var grouped = new Music
        {
            Name = "Known Track",Membership = Koukei.Data.Entities.MediaMembership.ForParent(album)}.WithMediaFile("C:\\media\\Known Album\\01.flac");
        grouped.Tags.Add(new ItemTag { Tag = tag });
        var pending = new Music
        {
            Name = "Pending Track"
        }.WithMediaFile("C:\\media\\Known Album\\02.flac");
        pending.Tags.Add(new ItemTag { Tag = tag });
        database.Context.AddRange(album, grouped, pending);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        var input = Assert.Single((await new MediaOrganizationService(database.Context)
            .GetSuggestionInputsAsync(new MediaOrganizationSuggestionInputQuery
            {
                ItemIds = [pending.Id],
                Take = 10
            })).Items);
        var neighbor = Assert.Single(input.GroupedNeighbors);
        Assert.Equal(album.Id, neighbor.CollectionId);
        Assert.True(neighbor.SameDirectory);
        Assert.Contains("album-id:known", neighbor.SharedTags, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Provider_identity_flows_from_suggestion_to_preview_and_created_structure()
    {
        await using var database = await TestDatabase.CreateAsync();
        var track = new Music { Name = "Track" }.WithMediaFile("C:\\media\\track.flac");
        database.Context.Add(track);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var service = new MediaOrganizationService(database.Context);
        await service.RefreshSuggestionsAsync(new MediaOrganizationSuggestionRefreshRequest
        {
            Trigger = MediaOrganizationSuggestionTrigger.Manual,
            Items =
            [
                new MediaOrganizationSuggestionRefreshItem
                {
                    ItemId = track.Id,
                    EvidenceFingerprint = "provider-evidence",
                    EvidencePayloadJson = "{}",
                    Suggestions =
                    [
                        new MediaOrganizationSuggestionValue
                        {
                            TargetKind = MediaItemKind.Music,
                            CollectionDraftKey = "provider-album",
                            CollectionName = "Provider Album",
                            IndexNumber = 4,
                            Confidence = MediaOrganizationConfidence.Exact,
                            Reason = "Exact provider album",
                            ProviderKey = "musicbrainz",
                            ProviderExternalId = "release-group-1"
                        }
                    ]
                }
            ]
        });
        var inbox = Assert.Single((await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            SearchText = track.Name,
            Take = 10
        })).Items);
        var suggestion = Assert.Single(inbox.Suggestions);
        Assert.Equal("release-group-1", suggestion.ProviderExternalId);
        var assignment = new MediaOrganizationAssignment
        {
            ItemId = track.Id,
            ExpectedRevision = inbox.Revision,
            ExpectedEvidenceFingerprint = inbox.EvidenceFingerprint,
            TargetKind = MediaItemKind.Music,
            CollectionTarget = new MediaOrganizationTargetRef { DraftKey = suggestion.CollectionDraftKey },
            IndexNumber = suggestion.IndexNumber
        };
        var request = new MediaOrganizationPreviewRequest
        {
            Assignments = [assignment],
            DraftTargets =
            [
                new MediaOrganizationDraftTarget
                {
                    DraftKey = suggestion.CollectionDraftKey!,
                    Kind = MediaItemKind.MusicAlbum,
                    Name = suggestion.CollectionName!
                }
            ]
        };

        var preview = await service.PreviewAsync(request);
        var draft = Assert.Single(preview.DraftTargets);
        var previewExternalId = Assert.Single(draft.ExternalIds);
        Assert.Equal("musicbrainz", previewExternalId.ProviderKey);
        Assert.Equal("release-group-1", previewExternalId.ExternalId);
        var previewItem = Assert.Single(preview.Items);
        Assert.Equal("Provider Album", previewItem.TargetCollectionName);
        Assert.Equal(0, previewItem.CurrentIndexNumber);
        Assert.Equal(4, previewItem.TargetIndexNumber);
        Assert.Contains("Item number: 0 -> 4", previewItem.Changes);

        var commit = await service.CommitAsync(new MediaOrganizationCommitRequest
        {
            PreviewToken = preview.PreviewToken,
            PreviewRequest = request
        });
        var albumId = Assert.Single(commit.CreatedTargets).Value;
        var externalId = await database.Context.MediaMetadataExternalIds.AsNoTracking()
            .SingleAsync(value => value.ItemId == albumId);
        Assert.Equal("musicbrainz", externalId.ProviderKey);
        Assert.Equal("release-group-1", externalId.ExternalId);
    }

    [Fact]
    public async Task Inbox_is_server_paged_and_keep_independent_expires_with_evidence()
    {
        await using var database = await TestDatabase.CreateAsync();
        var first = new AudioBook { Name = "First" }.WithMediaFile("C:\\media\\first.flac");
        var second = new AudioBook { Name = "Second" }.WithMediaFile("C:\\media\\second.flac");
        database.Context.AddRange(first, second);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var service = new MediaOrganizationService(database.Context);

        var firstPage = await service.SearchInboxAsync(new MediaOrganizationQuery { Take = 1 });
        Assert.Equal(2, firstPage.TotalCount);
        Assert.Single(firstPage.Items);
        var firstItem = firstPage.Items.Single();

        await service.RefreshSuggestionsAsync(new MediaOrganizationSuggestionRefreshRequest
        {
            Trigger = MediaOrganizationSuggestionTrigger.Manual,
            Items =
            [
                new MediaOrganizationSuggestionRefreshItem
                {
                    ItemId = firstItem.ItemId,
                    EvidenceFingerprint = "evidence-v1",
                    EvidencePayloadJson = "{\"album\":\"Suggested\"}",
                    Suggestions =
                    [
                        new MediaOrganizationSuggestionValue
                        {
                            TargetKind = MediaItemKind.AudioBook,
                            CollectionDraftKey = "album:Suggested",
                            CollectionName = "Suggested",
                            Confidence = MediaOrganizationConfidence.High,
                            Reason = "Embedded album tag"
                        },
                        new MediaOrganizationSuggestionValue
                        {
                            TargetKind = MediaItemKind.AudioBook,
                            CollectionDraftKey = "album:Weak",
                            CollectionName = "Weak",
                            Confidence = MediaOrganizationConfidence.Low,
                            Reason = "Filename only",
                            SortOrder = 1
                        }
                    ]
                }
            ]
        });

        var refreshed = await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            SearchText = firstItem.Name,
            Take = 10
        });
        var candidate = Assert.Single(refreshed.Items);
        Assert.Equal(MediaOrganizationConfidence.High, candidate.Suggestions[0].Confidence);
        Assert.Empty((await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            SearchText = firstItem.Name,
            Confidences = [MediaOrganizationConfidence.Low],
            Take = 10
        })).Items);
        Assert.Single((await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            SearchText = firstItem.Name,
            Confidences = [MediaOrganizationConfidence.High],
            Take = 10
        })).Items);
        var assignment = new MediaOrganizationAssignment
        {
            ItemId = candidate.ItemId,
            ExpectedRevision = candidate.Revision,
            ExpectedEvidenceFingerprint = candidate.EvidenceFingerprint,
            TargetKind = MediaItemKind.AudioBook,
            Resolution = MediaOrganizationResolutionKind.KeepIndependent
        };
        var preview = await service.PreviewAsync(new MediaOrganizationPreviewRequest
        {
            Assignments = [assignment]
        });
        var committed = await service.CommitAsync(new MediaOrganizationCommitRequest
        {
            PreviewToken = preview.PreviewToken,
            PreviewRequest = new MediaOrganizationPreviewRequest { Assignments = [assignment] }
        });
        Assert.Equal(1, committed.CommittedCount);
        Assert.Empty((await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            SearchText = firstItem.Name,
            Take = 10
        })).Items);

        await service.RefreshSuggestionsAsync(new MediaOrganizationSuggestionRefreshRequest
        {
            Trigger = MediaOrganizationSuggestionTrigger.EvidenceChanged,
            Items =
            [
                new MediaOrganizationSuggestionRefreshItem
                {
                    ItemId = candidate.ItemId,
                    EvidenceFingerprint = "evidence-v2",
                    EvidencePayloadJson = "{}"
                }
            ]
        });
        Assert.Single((await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            SearchText = firstItem.Name,
            Take = 10
        })).Items);

        var summary = await service.GetInboxSummaryAsync();
        Assert.Equal(2, summary.TotalCount);
        Assert.Equal(2, summary.KindCounts[MediaItemKind.AudioBook]);
        Assert.Equal(2, summary.IssueCounts[MediaOrganizationIssueKind.Ungrouped]);
    }

    [Fact]
    public async Task Commit_creates_one_shared_album_preserves_relations_and_undo_restores_in_place()
    {
        await using var database = await TestDatabase.CreateAsync();
        var audio = new AudioItem
        {
            Name = "Track",
            RelatedPeople = [new() { Person = new() { Name = "Artist" }, Role = RoleKind.Artist }],
            AlbumTitle = "Album"
        }.WithMediaFile("C:\\media\\track.flac")
            .WithStream(new AudioStreamInfo { StreamIndex = 0, Codec = "flac" });
        var playlist = new Playlist { Name = "Playlist" };
        playlist.Items.Add(new PlaylistItem { Item = audio, SortOrder = 0 });
        database.Context.AddRange(
            audio,
            playlist,
            new UserMediaState { Item = audio, IsFavorite = true, PlayCount = 3 });
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var service = new MediaOrganizationService(database.Context);
        var input = Assert.Single((await service.GetSuggestionInputsAsync(
            new MediaOrganizationSuggestionInputQuery
            {
                ItemIds = [audio.Id],
                Take = 10
            })).Items);
        var assignment = new MediaOrganizationAssignment
        {
            ItemId = audio.Id,
            ExpectedRevision = input.Revision,
            TargetKind = MediaItemKind.Music,
            CollectionTarget = new MediaOrganizationTargetRef { DraftKey = "album:new" },
            IndexNumber = 7
        };
        var request = new MediaOrganizationPreviewRequest
        {
            Assignments = [assignment],
            DraftTargets =
            [
                new MediaOrganizationDraftTarget
                {
                    DraftKey = "album:new",
                    Kind = MediaItemKind.MusicAlbum,
                    Name = "New Album"
                }
            ]
        };
        var preview = await service.PreviewAsync(request);
        Assert.Equal(1, preview.ValidCount);

        var result = await service.CommitAsync(new MediaOrganizationCommitRequest
        {
            PreviewToken = preview.PreviewToken,
            PreviewRequest = request
        });
        var operationId = Assert.IsType<Guid>(result.OperationId);
        var albumId = result.CreatedTargets["album:new"];
        var track = await database.Context.MusicTracks.AsNoTracking().SingleAsync(item => item.Id == audio.Id);
        Assert.Equal(albumId, (track.Membership == null ? (Guid?)null : track.Membership.ParentId));
        Assert.Equal(7, track.TrackNumber);
        Assert.True(await database.Context.MediaStreams.AsNoTracking().AnyAsync(stream => stream.MediaFile.VersionParts.Any(part => part.Version.ItemId == audio.Id)));
        Assert.True(await database.Context.UserMediaStates.AsNoTracking().AnyAsync(state =>
            state.ItemId == audio.Id && state.IsFavorite && state.PlayCount == 3));
        Assert.True(await database.Context.PlaylistItems.AsNoTracking().AnyAsync(item =>
            item.ItemId == audio.Id && item.PlaylistId == playlist.Id));
        Assert.False(await database.Context.LibraryMemberships.AnyAsync(link => link.ItemId == albumId));

        var undoPreview = await service.PreviewUndoAsync(operationId);
        Assert.Equal([audio.Id], undoPreview.RevertibleItemIds);
        Assert.Contains(albumId, undoPreview.DeletableStructureIds);
        var undo = await service.UndoPreparedAsync(new MediaOrganizationUndoRequest { OperationId = operationId });
        Assert.Equal(1, undo.CommittedCount);
        var restored = await database.Context.AudioItems.AsNoTracking().SingleAsync(item => item.Id == audio.Id);
        var retainedCredit = await database.Context.ItemPeople.AsNoTracking().Include(x => x.Person).SingleAsync(x => x.ItemId == restored.Id);
        Assert.Equal("Artist", retainedCredit.Person.Name);
        Assert.Equal(RoleKind.Artist, retainedCredit.Role);
        Assert.Equal(audio.RelatedPeople.Single().Person.Id, retainedCredit.PersonId);
        Assert.Equal("Album", restored.AlbumTitle);
        Assert.False(await database.Context.MediaItems.AsNoTracking().AnyAsync(item => item.Id == albumId));
        var originalHistory = await database.Context.MediaOrganizationOperations.AsNoTracking()
            .SingleAsync(operation => operation.Id == operationId);
        Assert.Equal(MediaOrganizationOperationStatus.Completed, originalHistory.Status);
        Assert.Equal(MediaOrganizationOperationKind.Organize, originalHistory.Kind);
        Assert.Equal(1, originalHistory.AppliedCount);
        Assert.Equal(0, originalHistory.ExcludedCount);
    }

    [Fact]
    public async Task Undo_retains_a_created_structure_after_an_external_item_starts_using_it()
    {
        await using var database = await TestDatabase.CreateAsync();
        var audio = new AudioItem { Name = "Track" }.WithMediaFile("C:\\media\\track.flac");
        database.Context.Add(audio);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var service = new MediaOrganizationService(database.Context);
        var input = Assert.Single((await service.GetSuggestionInputsAsync(
            new MediaOrganizationSuggestionInputQuery
            {
                ItemIds = [audio.Id],
                Take = 10
            })).Items);
        var request = new MediaOrganizationPreviewRequest
        {
            Assignments =
            [
                new MediaOrganizationAssignment
                {
                    ItemId = audio.Id,
                    ExpectedRevision = input.Revision,
                    TargetKind = MediaItemKind.Music,
                    CollectionTarget = new MediaOrganizationTargetRef { DraftKey = "album:shared" }
                }
            ],
            DraftTargets =
            [
                new MediaOrganizationDraftTarget
                {
                    DraftKey = "album:shared",
                    Kind = MediaItemKind.MusicAlbum,
                    Name = "Shared Album"
                }
            ]
        };
        var preview = await service.PreviewAsync(request);
        var commit = await service.CommitAsync(new MediaOrganizationCommitRequest
        {
            PreviewToken = preview.PreviewToken,
            PreviewRequest = request
        });
        var operationId = Assert.IsType<Guid>(commit.OperationId);
        var albumId = commit.CreatedTargets["album:shared"];

        var externalTrack = new Music { Name = "External", Membership =Koukei.Data.Entities.MediaMembership.Create(albumId) };
        database.Context.Add(externalTrack);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();

        var undoPreview = await service.PreviewUndoAsync(operationId);
        Assert.Contains(audio.Id, undoPreview.RevertibleItemIds);
        Assert.Contains(albumId, undoPreview.RetainedStructureIds);
        Assert.DoesNotContain(albumId, undoPreview.DeletableStructureIds);

        var undo = await service.UndoPreparedAsync(new MediaOrganizationUndoRequest { OperationId = operationId });
        Assert.Equal(1, undo.CommittedCount);
        Assert.True(await database.Context.MediaItems.AsNoTracking().AnyAsync(item => item.Id == albumId));
        Assert.Equal(
            albumId,
            ((await database.Context.MusicTracks.AsNoTracking()
                .SingleAsync(item => item.Id == externalTrack.Id)).Membership == null ? (Guid?)null : (await database.Context.MusicTracks.AsNoTracking()
                .SingleAsync(item => item.Id == externalTrack.Id)).Membership.ParentId));
        Assert.True(await database.Context.AudioItems.AsNoTracking().AnyAsync(item => item.Id == audio.Id));
    }


    [Fact]
    public async Task Stale_item_is_excluded_while_other_valid_items_commit_atomically()
    {
        await using var database = await TestDatabase.CreateAsync();
        var first = new AudioBook { Name = "First" };
        var second = new AudioBook { Name = "Second" };
        database.Context.AddRange(first, second);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var service = new MediaOrganizationService(database.Context);
        var inputs = (await service.GetSuggestionInputsAsync(
            new MediaOrganizationSuggestionInputQuery { ItemIds = [first.Id, second.Id], Take = 10 }))
            .Items.ToDictionary(item => item.ItemId);
        var request = new MediaOrganizationPreviewRequest
        {
            Assignments =
            [
                Keep(first.Id, inputs[first.Id].Revision),
                Keep(second.Id, inputs[second.Id].Revision)
            ]
        };
        var preview = await service.PreviewAsync(request);
        await database.Context.AudioBooks
            .Where(item => item.Id == first.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.VolumeNumber, 9));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CommitAsync(
            new MediaOrganizationCommitRequest
            {
                PreviewToken = "forged-token",
                PreviewRequest = request
            }));

        var result = await service.CommitAsync(new MediaOrganizationCommitRequest
        {
            PreviewToken = preview.PreviewToken,
            PreviewRequest = request
        });
        Assert.Equal(1, result.CommittedCount);
        Assert.Equal(1, result.ExcludedCount);
        Assert.Equal(first.Id, Assert.Single(result.Conflicts).ItemId);
        Assert.False(await database.Context.MediaOrganizationResolutions.AnyAsync(value =>
            value.ItemId == first.Id));
        Assert.True(await database.Context.MediaOrganizationResolutions.AnyAsync(value =>
            value.ItemId == second.Id));
    }

    [Fact]
    public async Task Import_preview_generates_internal_revision_and_cancel_has_no_write()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new MediaOrganizationService(database.Context);
        var item = new AudioItem
        {
            Name = "Imported"
        }.WithMediaFile(Path.GetFullPath("imported.flac"));
        var organization = new MediaOrganizationPreviewRequest
        {
            Assignments =
            [
                new MediaOrganizationAssignment
                {
                    ItemId = item.Id,
                    TargetKind = MediaItemKind.AudioRecording
                }
            ]
        };
        var request = new MediaOrganizationImportPreviewRequest
        {
            Items = [item.ToProbeRequest()],
            Organization = organization
        };

        var preview = await service.PreviewImportAsync(request);
        Assert.Equal(1, preview.ValidCount);
        Assert.False(await database.Context.MediaItems.AnyAsync());

        var committed = await service.CommitImportAsync(new MediaOrganizationImportCommitRequest
        {
            PreviewToken = preview.PreviewToken,
            PreviewRequest = request
        });
        Assert.True(
            committed.CommittedCount == 1,
            string.Join(" | ", committed.Conflicts.Select(value =>
                $"{value.ConflictKind}: {value.ConflictMessage}")));
        Assert.True(await database.Context.AudioRecordings.AsNoTracking().AnyAsync(value => value.Id == item.Id));
        var importedFileId = await database.Context.VersionParts.Where(part => part.Version.ItemId == item.Id)
            .Select(part => part.FileId).SingleAsync();

        var importedPart = await database.Context.VersionParts.SingleAsync(part => part.FileId == importedFileId);
        Assert.Equal(MediaFileAssociationSource.User, importedPart.AssociationSource);
        Assert.Equal(MediaOrganizationConfidence.Exact, importedPart.AssociationConfidence);
        database.Context.ChangeTracker.Clear();
        var duplicatePreview = await service.PreviewImportAsync(request);
        Assert.Equal(0, duplicatePreview.ValidCount);
        Assert.Equal("The imported path already exists in the media library.", Assert.Single(duplicatePreview.Items).ConflictMessage);

        var other = new AudioItem
        {
            Name = "Confirmed other audio"
        }.WithMediaFile(Path.GetFullPath("confirmed-other.flac"));
        var otherOrganization = new MediaOrganizationPreviewRequest
        {
            Assignments =
            [
                new MediaOrganizationAssignment
                {
                    ItemId = other.Id,
                    TargetKind = MediaItemKind.Audio,
                    Resolution = MediaOrganizationResolutionKind.KeepCurrent
                }
            ]
        };
        var otherRequest = new MediaOrganizationImportPreviewRequest
        {
            Items = [other.ToProbeRequest()],
            Organization = otherOrganization
        };
        var otherPreview = await service.PreviewImportAsync(otherRequest);
        var otherCommit = await service.CommitImportAsync(new MediaOrganizationImportCommitRequest
        {
            PreviewToken = otherPreview.PreviewToken,
            PreviewRequest = otherRequest
        });
        Assert.Equal(1, otherCommit.CommittedCount);
        // Confirming an organizational choice does not classify general audio.
        var pendingOther = Assert.Single((await service.SearchInboxAsync(new MediaOrganizationQuery
        {
            SearchText = other.Name,
            Take = 10
        })).Items);
        Assert.Null(pendingOther.PrimaryCategory);

        var changed = new AudioItem
        {
            Name = "Changed after preview"
        }.WithMediaFile(Path.GetFullPath("changed-after-preview.flac"));
        var changedOrganization = new MediaOrganizationPreviewRequest
        {
            Assignments =
            [
                new MediaOrganizationAssignment
                {
                    ItemId = changed.Id,
                    TargetKind = MediaItemKind.AudioRecording
                }
            ]
        };
        var changedRequest = new MediaOrganizationImportPreviewRequest
        {
            Items = [changed.ToProbeRequest()],
            Organization = changedOrganization
        };
        var changedPreview = await service.PreviewImportAsync(changedRequest);
        changed.Name = "Mutated after preview";
        var changedAfterPreviewRequest = new MediaOrganizationImportPreviewRequest
        {
            Items = [changed.ToProbeRequest()],
            Organization = changedOrganization
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CommitImportAsync(
            new MediaOrganizationImportCommitRequest
            {
                PreviewToken = changedPreview.PreviewToken,
                PreviewRequest = changedAfterPreviewRequest
            }));
        Assert.False(await database.Context.MediaItems.AsNoTracking().AnyAsync(value => value.Id == changed.Id));

        var contested = new AudioItem
        {
            Name = "Contested"
        }.WithMediaFile(Path.GetFullPath("contested.flac"));
        var contestedOrganization = new MediaOrganizationPreviewRequest
        {
            Assignments =
            [
                new MediaOrganizationAssignment
                {
                    ItemId = contested.Id,
                    TargetKind = MediaItemKind.AudioRecording
                }
            ]
        };
        var contestedRequest = new MediaOrganizationImportPreviewRequest
        {
            Items = [contested.ToProbeRequest()],
            Organization = contestedOrganization
        };
        var contestedPreview = await service.PreviewImportAsync(contestedRequest);
        database.Context.AudioItems.Add(new AudioItem { Name = "Won race" }
            .WithMediaFile(contested.PrimaryFile().Path));
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CommitImportAsync(new MediaOrganizationImportCommitRequest
        {
            PreviewToken = contestedPreview.PreviewToken,
            PreviewRequest = contestedRequest
        }));
        Assert.False(await database.Context.MediaItems.AsNoTracking().AnyAsync(value => value.Id == contested.Id));
        var refreshedContestedPreview = await service.PreviewImportAsync(contestedRequest);
        Assert.NotEqual(contestedPreview.PreviewToken, refreshedContestedPreview.PreviewToken);
        var excluded = await service.CommitImportAsync(new MediaOrganizationImportCommitRequest
        {
            PreviewToken = refreshedContestedPreview.PreviewToken,
            PreviewRequest = contestedRequest
        });
        Assert.Equal(0, excluded.CommittedCount);
        Assert.Equal(1, excluded.ExcludedCount);
        Assert.False(await database.Context.MediaItems.AsNoTracking().AnyAsync(value => value.Id == contested.Id));
    }

    [Fact]
    public async Task Startup_interruption_marks_active_suggestion_task_and_items_terminal()
    {
        await using var database = await TestDatabase.CreateAsync();
        var track = new Music { Name = "Track" };
        database.Context.Add(track);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var service = new MediaOrganizationService(database.Context);
        var task = await service.RefreshSuggestionsAsync(new MediaOrganizationSuggestionRefreshRequest
        {
            Trigger = MediaOrganizationSuggestionTrigger.Manual,
            CompleteTask = false,
            Items =
            [
                new MediaOrganizationSuggestionRefreshItem
                {
                    ItemId = track.Id,
                    EvidenceFingerprint = "pending",
                    EvidencePayloadJson = "{}"
                }
            ]
        });
        Assert.Equal(MediaOrganizationSuggestionTaskStatus.Running, task.Status);

        Assert.Equal(1, await new MediaOrganizationSuggestionTaskQueue(database.Context).InterruptActiveAsync());
        Assert.Equal(
            MediaOrganizationSuggestionTaskStatus.Interrupted,
            (await database.Context.MediaOrganizationSuggestionTasks.AsNoTracking()
                .SingleAsync(value => value.Id == task.TaskId)).Status);
        Assert.Equal(
            MediaOrganizationSuggestionItemStatus.Completed,
            (await database.Context.MediaOrganizationSuggestionTaskItems.AsNoTracking()
                .SingleAsync(value => value.MediaOrganizationSuggestionTaskId == task.TaskId)).Status);
    }

    private static MediaOrganizationAssignment Keep(Guid itemId, string revision)
    {
        return new MediaOrganizationAssignment
        {
            ItemId = itemId,
            ExpectedRevision = revision,
            TargetKind = MediaItemKind.AudioBook,
            Resolution = MediaOrganizationResolutionKind.KeepIndependent
        };
    }

    private static MediaLibraryRoot CreateRoot(MediaLibrary library, string path)
    {
        return new MediaLibraryRoot
        {
            MediaLibrary = library,
            Name = Path.GetFileName(path),
            Path = path
            
        };
    }
}
