using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Local;
using Koukei.Metadata.Matching;
using Koukei.Metadata.Merging;
using Koukei.Metadata.Providers;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Core = Koukei.Metadata.Models;
using DataField = Koukei.Data.Enums.MetadataField;
using BusField = Koukei.Application.Models.MetadataField;

namespace Koukei.Application.Tests;

public sealed class MetadataScraperBusTests
{
    [Fact]
    public async Task Metadata_editor_bus_round_trips_episode_fields()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("special-episode-editor");
        await using var services = CreateServices(Path.Combine(directory.Path, "db.sqlite"), new FakeMetadataProvider());
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var episode = new Koukei.Data.Entities.Video.TV.TvEpisode { Name = "Recap", IndexNumber = 1, ParentIndexNumber = 0 };
        db.Add(episode); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var editor = (await bus.GetItemEditorAsync(episode.Id, token))!;
        await bus.SaveItemEditorAsync(new()
        {
            Item = editor with { EpisodeNumberText = "12.5", EpisodeType = "recap", AirsAfterSeasonNumber = 1, AirsAfterEpisodeNumber = 12 },
            ChangedFields = new HashSet<BusField> { BusField.EpisodeNumberText, BusField.EpisodeType,
                BusField.AirsAfterSeasonNumber, BusField.AirsAfterEpisodeNumber },
            LockedFields = new HashSet<MetadataField>()
        }, token);
        var saved = (await bus.GetItemEditorAsync(episode.Id, token))!;
        Assert.Equal("12.5", saved.EpisodeNumberText); Assert.Equal("recap", saved.EpisodeType);
        Assert.Equal(1, saved.AirsAfterSeasonNumber); Assert.Equal(12, saved.AirsAfterEpisodeNumber);
        Assert.Equal(1, saved.IndexNumber); Assert.Equal(0, saved.ParentIndexNumber);
    }


    [Fact]
    public async Task Metadata_commit_owner_notifies_for_manual_and_provider_saves_only_after_success()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("metadata-notifications");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), new FakeMetadataProvider());
        await EnsureReadyAsync(services, token); await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var movie = new Movie { Name = "Original" }; db.Add(movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        var editor = (await metadata.GetItemEditorAsync(movie.Id, token))!;
        var saved = await metadata.SaveItemEditorAsync(new MetadataEditRequest
        { Item = editor with { Name = "Manual" }, ChangedFields = new HashSet<BusField> { BusField.Name }, LockedFields = new HashSet<BusField>() }, token);
        Assert.Equal(baseline + 1, changes.Revision);
        await metadata.SaveItemEditorAsync(new MetadataEditRequest
        { Item = saved, ChangedFields = new HashSet<BusField>(), LockedFields = new HashSet<BusField>() }, token);
        Assert.Equal(baseline + 1, changes.Revision);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => metadata.SaveItemEditorAsync(new MetadataEditRequest
        { Item = editor with { Name = "Stale" }, ChangedFields = new HashSet<BusField> { BusField.Name }, LockedFields = new HashSet<BusField>() }, token));
        Assert.Equal(baseline + 1, changes.Revision);
        async Task<MetadataApplyPreview> Preview() => await metadata.PreviewAsync(new()
        { ItemId = movie.Id, ProviderKey = FakeMetadataProvider.ProviderKey, ExternalId = "42", Mode = MetadataApplyMode.ReplaceSelected,
            ImagePolicy = MetadataImagePolicy.KeepExisting }, token);
        var preview = await Preview();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectMetadata BEFORE UPDATE OF Name ON MediaItems WHEN NEW.Name = 'Remote title' BEGIN SELECT RAISE(ABORT, 'Injected failure'); END;", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => metadata.ApplyAsync(new()
        { Preview = preview, SelectedFields = new HashSet<BusField> { BusField.Name } }, token));
        Assert.Equal(baseline + 1, changes.Revision);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectMetadata;", token);
        await metadata.ApplyAsync(new() { Preview = preview, SelectedFields = new HashSet<BusField> { BusField.Name } }, token);
        Assert.Equal(baseline + 2, changes.Revision);
        await metadata.ApplyAsync(new() { Preview = await Preview(), SelectedFields = new HashSet<BusField>() }, token);
        Assert.Equal(baseline + 2, changes.Revision);
        var current = (await metadata.GetItemEditorAsync(movie.Id, token))!;
        await using (var transaction = await db.Database.BeginTransactionAsync(token))
        {
            await metadata.SaveItemEditorAsync(new MetadataEditRequest
            { Item = current with { Name = "Uncommitted" }, ChangedFields = new HashSet<BusField> { BusField.Name }, LockedFields = new HashSet<BusField>() }, token);
            Assert.Equal(baseline + 2, changes.Revision); await transaction.RollbackAsync(token);
        }
        Assert.Equal("Remote title", (await metadata.GetItemEditorAsync(movie.Id, token))!.Name);
        Assert.Equal(current.Revision, (await metadata.GetItemEditorAsync(movie.Id, token))!.Revision);
        Assert.Equal(baseline + 2, changes.Revision);
    }

    [Fact]
    public async Task New_album_library_versions_survive_the_editor_contract()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("metadata-album-library");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), new FakeMetadataProvider());
        await EnsureReadyAsync(services, token); await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var library = new Koukei.Data.Entities.MediaLibrary { Name = "Library" };
        var old = new Koukei.Data.Entities.Audio.Music.MusicAlbum { Name = "Old" };
        var track = new Koukei.Data.Entities.Audio.Music.Music { Name = "Track", AlbumTitle = old.Name,
            Membership = Koukei.Data.Entities.MediaMembership.ForParent(old), LibraryMemberships = [new() { Library = library }] };
        db.Add(track); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var editor = (await metadata.GetItemEditorAsync(track.Id, token))!;
        Assert.Equal(library.Revision, editor.LibraryRevisions[library.Id]);
        var draftId = Guid.NewGuid();
        var request = new MetadataEditRequest { Item = editor with
            { ExistingAlbumId = null, NewAlbumDraftId = draftId, NewAlbumName = "New" },
            ChangedFields = new HashSet<BusField> { BusField.Album }, LockedFields = new HashSet<BusField>() };
        await db.MediaLibraries.Where(x => x.Id == library.Id).ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Revision, x => x.Revision + 1), token);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => metadata.SaveItemEditorAsync(request, token));
        Assert.False(await db.MusicAlbums.AnyAsync(x => x.Id == draftId, token));
        var current = (await metadata.GetItemEditorAsync(track.Id, token))!;
        var saved = await metadata.SaveItemEditorAsync(request with { Item = request.Item with { LibraryRevisions = current.LibraryRevisions } }, token);
        Assert.Equal(draftId, saved.ExistingAlbumId);
        Assert.Equal(current.LibraryRevisions[library.Id] + 1, saved.LibraryRevisions[library.Id]);
        Assert.True(await db.LibraryMemberships.AnyAsync(x => x.ItemId == draftId && x.LibraryId == library.Id, token));
    }

    [Fact]
    public async Task Album_versions_survive_editor_mapping_and_reject_stale_target_and_track_updates()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("metadata-album-versions");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), new FakeMetadataProvider());
        await EnsureReadyAsync(services, token); await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var old = new Koukei.Data.Entities.Audio.Music.MusicAlbum { Name = "Old" };
        var target = new Koukei.Data.Entities.Audio.Music.MusicAlbum { Name = "Target" };
        var track = new Koukei.Data.Entities.Audio.Music.Music { Name = "Track", AlbumTitle = old.Name,
            Membership = Koukei.Data.Entities.MediaMembership.ForParent(old) };
        db.AddRange(track, target); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var editor = (await metadata.GetItemEditorAsync(track.Id, token))!;
        Assert.Equal(old.Revision, editor.RelatedRevisions[old.Id]);
        var versions = editor.RelatedRevisions.ToDictionary(x => x.Key, x => x.Value);
        versions.Add(target.Id, target.Revision);
        await db.MusicAlbums.Where(x => x.Id == target.Id).ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Revision, x => x.Revision + 1), token);
        var request = new MetadataEditRequest { Item = editor with { ExistingAlbumId = target.Id, RelatedRevisions = versions },
            ChangedFields = new HashSet<BusField> { BusField.Album }, LockedFields = new HashSet<BusField>() };
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => metadata.SaveItemEditorAsync(request, token));
        Assert.Equal(old.Id, (await metadata.GetItemEditorAsync(track.Id, token))!.ExistingAlbumId);
        versions[target.Id] = (await metadata.GetItemEditorAsync(target.Id, token))!.Revision;
        var moved = await metadata.SaveItemEditorAsync(request, token);
        Assert.Equal(target.Id, moved.ExistingAlbumId); Assert.True(moved.RelatedRevisions[target.Id] > versions[target.Id]);
        var album = (await metadata.GetItemEditorAsync(target.Id, token))!;
        Assert.Equal(moved.Revision, album.RelatedRevisions[track.Id]);
        await db.MusicTracks.Where(x => x.Id == track.Id).ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Revision, x => x.Revision + 1), token);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => metadata.SaveItemEditorAsync(new MetadataEditRequest
        { Item = album with { Name = "Rename" }, ChangedFields = new HashSet<BusField> { BusField.Name }, LockedFields = new HashSet<BusField>() }, token));
        Assert.Equal("Target", (await metadata.GetItemEditorAsync(target.Id, token))!.Name);
    }

    [Fact]
    public async Task Qualified_source_identity_survives_editor_and_detail_and_rejects_ambiguity()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("qualified-source");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), new FakeMetadataProvider());
        await EnsureReadyAsync(services, token);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var movie = new Movie { Name = "Local identity" }; db.Add(movie); await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var editor = (await metadata.GetItemEditorAsync(movie.Id, token))!;
        var saved = await metadata.SaveItemEditorAsync(new MetadataEditRequest
        {
            Item = editor with { ExternalIds = [new("tmdb", "42", true, "Movie")] },
            ChangedFields = new HashSet<BusField> { BusField.ExternalIds }, LockedFields = new HashSet<BusField>()
        }, token);
        Assert.Equal("movie", Assert.Single(saved.ExternalIds).ResourceType);
        var detail = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(movie.Id, token);
        Assert.Equal("movie", Assert.Single(detail!.ExternalIds).ResourceType);
        await Assert.ThrowsAsync<ArgumentException>(() => metadata.SaveItemEditorAsync(new MetadataEditRequest
        {
            Item = saved with { ExternalIds = [new("tmdb", "42", true, "movie"), new("tmdb", "42", false, "tv")] },
            ChangedFields = new HashSet<BusField> { BusField.ExternalIds }, LockedFields = new HashSet<BusField>()
        }, token));
        var unchanged = (await metadata.GetItemEditorAsync(movie.Id, token))!;
        Assert.Equal(saved.Revision, unchanged.Revision);
        Assert.Equal("movie", Assert.Single(unchanged.ExternalIds).ResourceType);
    }

    [Fact]
    public async Task Job_history_bus_preserves_summary_fields_scope_and_cursor()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("metadata-job-cursor");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), new FakeMetadataProvider());
        await EnsureReadyAsync(services, token);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var library = new Koukei.Data.Entities.MediaLibrary { Name = "Library" };
        var stamp = DateTimeOffset.UtcNow;
        var jobs = Enumerable.Range(0, 3).Select(_ => new Koukei.Data.Entities.MetadataRefreshJob
        { MediaLibrary = library, CreatedAt = stamp, TotalItems = 3, CompletedItems = 1, FailedItems = 1,
            AmbiguousItems = 1, CompletedAt = stamp.AddSeconds(2), ErrorMessage = "Diagnostic",
            Status = Koukei.Data.Enums.MetadataRefreshJobStatus.CompletedWithErrors }).ToArray();
        db.Add(library);
        db.AddRange(jobs);
        var firstItem = new Movie { Name = "Namesake" };
        var secondItem = new Movie { Name = "Namesake" };
        jobs[0].Items.Add(new Koukei.Data.Entities.MetadataRefreshJobItem
        { Item = firstItem, ProviderKey = "tmdb", ExternalId = "123", CandidateScore = 0.9,
            ChangeSummaryJson = "{\"OutcomeCode\":\"offline\"}", ErrorMessage = "offline" });
        jobs[0].Items.Add(new Koukei.Data.Entities.MetadataRefreshJobItem { Item = secondItem });
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var first = await bus.GetJobsAsync(library.Id, take: 1, cancellationToken: token);
        Assert.Equal(3, first.TotalCount);
        Assert.NotNull(first.NextCursor);
        var last = await bus.GetJobsAsync(library.Id, first.NextCursor, 2, token);
        Assert.Null(last.NextCursor);
        Assert.Equal(1, last.Skip);
        Assert.Equal(jobs.Select(x => x.Id).Order(), first.Items.Concat(last.Items).Select(x => x.Id).Order());
        var card = Assert.Single(first.Items);
        Assert.Equal(MetadataJobStatus.PartiallyCompleted, card.Status);
        var detail = await bus.GetJobAsync(card.Id, token);
        Assert.NotNull(detail);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(detail.Summary), System.Text.Json.JsonSerializer.Serialize(card));
        var namedDetail = await bus.GetJobAsync(jobs[0].Id, token);
        Assert.NotNull(namedDetail);
        Assert.Equal(2, namedDetail.Items.Count);
        Assert.All(namedDetail.Items, item => Assert.Equal("Namesake", item.ItemName));
        Assert.Equal(new[] { firstItem.Id, secondItem.Id }.Order(), namedDetail.Items.Select(x => x.ItemId).Order());
        var identified = namedDetail.Items.Single(x => x.ItemId == firstItem.Id);
        Assert.Equal("tmdb", identified.ProviderKey); Assert.Equal("123", identified.ExternalId);
        Assert.Equal("offline", identified.OutcomeCode); Assert.Equal("offline", identified.Error);
        await Assert.ThrowsAsync<ArgumentException>(() => bus.GetJobsAsync(cursor: first.NextCursor, cancellationToken: token));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Books_preview_local_nfo_without_network_and_confirmed_clear_stays_managed(bool series)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("book-nfo");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), new FakeMetadataProvider(), new NfoMetadataProvider());
        await EnsureReadyAsync(services, token);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        Koukei.Data.Entities.MediaItem item = series
            ? new Koukei.Data.Entities.Document.Book.BookSeries { Name = "Series" }
            : new Koukei.Data.Entities.Document.Book.Book { Name = "Book" };
        var path = Path.Combine(directory.Path, series ? "series.nfo" : "book.epub");
        var sourceFile = new Koukei.Data.Entities.MediaFile { Path = path, FileName = Path.GetFileName(path) };
        if (series) item.MetadataDocument = new() { File = sourceFile };
        else { item.SetDefaultFileId(sourceFile.Id); item.Versions.Single().Parts.Single().File = sourceFile; }
        db.Add(item); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var origin = await db.DatabaseIdentities.Select(x => x.OriginId).SingleAsync(token);
        var associations = scope.ServiceProvider.GetRequiredService<IMediaCreditAssociationBus>();
        var initial = await associations.GetEditorAsync(item.Id, token);
        Assert.Equal(CreditPresentationKind.Book, initial.PresentationKind);
        var personId = Guid.NewGuid();
        await associations.SaveAsync(new(item.Id, initial.Revision, [new(personId, "Identity", MediaCreditRole.Author, null, "Old pen name")]), token);
        var kind = series ? Core.MetadataMediaKind.BookSeries : Core.MetadataMediaKind.Book;
        var nfoPath = Path.Combine(directory.Path, series ? "series.nfo" : "book.nfo");
        var writer = new NfoMetadataWriter();
        Core.MetadataDocument Document(Core.MetadataPerson[] people) => new(kind, new(Core.MetadataSourceKind.User, "user"),
            new Dictionary<Core.MetadataField, Core.MetadataValue> { [Core.MetadataField.People] = Core.MetadataValue.Provided(people) });
        await writer.WriteAsync(nfoPath, Document([new("Identity", Core.MetadataPersonKind.Author, LocalPersonId: personId,
            CreditedAs: "New pen name", LocalDatabaseId: origin)]), new(true), token);
        var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        async Task<MetadataApplyPreview> Preview() => await metadata.PreviewAsync(new()
        { ItemId = item.Id, ProviderKey = "nfo", ExternalId = "local", Mode = MetadataApplyMode.ReplaceSelected, ImagePolicy = MetadataImagePolicy.KeepExisting }, token);
        var preview = await Preview();
        var peopleChange = Assert.Single(preview.FieldChanges, x => x.Field == BusField.People);
        Assert.True(peopleChange.IsLocked);
        Assert.Equal("New pen name", Assert.Single(peopleChange.ProposedPeople!).CreditedAs);
        await writer.WriteAsync(nfoPath, Document([new("Identity", Core.MetadataPersonKind.Author, LocalPersonId: personId,
            CreditedAs: "Changed after preview", LocalDatabaseId: origin)]), new(true), token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => metadata.ApplyAsync(new() { Preview = preview,
            SelectedFields = new HashSet<BusField> { BusField.People }, OverwriteLockedFields = true }, token));
        await writer.WriteAsync(nfoPath, Document([new("Identity", Core.MetadataPersonKind.Author, LocalPersonId: personId,
            CreditedAs: "New pen name", LocalDatabaseId: origin)]), new(true), token);
        preview = await Preview();
        await metadata.ApplyAsync(new() { Preview = preview, SelectedFields = new HashSet<BusField> { BusField.People }, OverwriteLockedFields = true }, token);
        Assert.Equal("New pen name", Assert.Single((await associations.GetEditorAsync(item.Id, token)).Credits).CreditedAs);
        await writer.WriteAsync(nfoPath, Document([]), new(true), token);
        preview = await Preview();
        Assert.Contains(preview.FieldChanges, x => x.Field == BusField.People);
        await metadata.ApplyAsync(new() { Preview = preview, SelectedFields = new HashSet<BusField> { BusField.People }, OverwriteLockedFields = true }, token);
        db.ChangeTracker.Clear();
        Assert.Empty((await associations.GetEditorAsync(item.Id, token)).Credits);
        Assert.False((await scope.ServiceProvider.GetRequiredService<MetadataStore>().GetItemSnapshotAsync(item.Id, token))!.People.Any());
    }

    [Fact]
    public async Task External_nfo_credit_conflict_blocks_online_people_but_keeps_other_fields_reviewable()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("nfo-conflict-bus");
        var provider = new FakeMetadataProvider { People = [new("Online", Core.MetadataPersonKind.Actor)] };
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), provider, new NfoMetadataProvider());
        await EnsureReadyAsync(services, token);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var person = new Koukei.Data.Entities.Person { Name = "Existing" };
        var movie = new Movie { Name = "Film" };
        movie.RelatedPeople.Add(new() { Person = person, Role = Koukei.Data.Enums.RoleKind.Actor });
        var mediaPath = Path.Combine(directory.Path, "movie.mkv");
        var sourceFile = new Koukei.Data.Entities.MediaFile { Path = mediaPath , FileName = "movie.mkv" };
        movie.SetDefaultFileId(sourceFile.Id); movie.Versions.Single().Parts.Single().File = sourceFile;
        db.Add(movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var nfoPath = Path.Combine(directory.Path, "movie.nfo");
        await new NfoMetadataWriter().WriteAsync(nfoPath, new(Core.MetadataMediaKind.Movie, new(Core.MetadataSourceKind.User, "user"),
            new Dictionary<Core.MetadataField, Core.MetadataValue> { [Core.MetadataField.People] = Core.MetadataValue.Provided(new[] { new Core.MetadataPerson("Existing", Core.MetadataPersonKind.Actor) }) }), new(true), token);
        var xml = System.Xml.Linq.XDocument.Load(nfoPath); xml.Root!.Element("actor")!.Element("name")!.Value = "Externally changed"; xml.Save(nfoPath);
        var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var preview = await metadata.PreviewAsync(new() { ItemId = movie.Id, ProviderKey = "fake", ExternalId = "remote-1",
            Mode = MetadataApplyMode.ReplaceSelected, ImagePolicy = MetadataImagePolicy.KeepExisting }, token);
        Assert.Contains("CreditAssociation_NfoConflict", preview.Warnings);
        Assert.DoesNotContain(preview.FieldChanges, x => x.Field == BusField.People && x.WillApply);
        var result = await metadata.ApplyAsync(new() { Preview = preview, SelectedFields = new HashSet<BusField> { BusField.People, BusField.Overview } }, token);
        Assert.Contains("CreditAssociation_NfoConflict", result.Warnings);
        db.ChangeTracker.Clear();
        Assert.Equal(person.Id, Assert.Single(await db.ItemPeople.ToListAsync(token)).PersonId);
        Assert.Equal("Remote overview", (await db.Movies.SingleAsync(token)).Overview);
    }

    [Fact]
    public async Task Ambiguous_people_are_preserved_while_other_preview_fields_apply_and_manual_locks_survive()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("metadata-people");
        var provider = new FakeMetadataProvider { People = [new("Ambiguous", Core.MetadataPersonKind.Actor)] };
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), provider);
        await EnsureReadyAsync(services, token);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var old = new Koukei.Data.Entities.Person { Name = "Original person" };
        var movie = new Movie { Name = "Film" };
        movie.RelatedPeople.Add(new() { Person = old, Role = Koukei.Data.Enums.RoleKind.Actor });
        db.AddRange(movie, new Koukei.Data.Entities.Person { Name = "Ambiguous" }); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        async Task<MetadataApplyPreview> Preview() => await metadata.PreviewAsync(new()
        { ItemId = movie.Id, ProviderKey = "fake", ExternalId = "remote-1", Mode = MetadataApplyMode.ReplaceSelected, ImagePolicy = MetadataImagePolicy.KeepExisting }, token);
        var preview = await Preview();
        Assert.True(preview.RequiresPersonSelection);
        Assert.False(Assert.Single(preview.FieldChanges, x => x.Field == BusField.People).WillApply);
        var applied = await metadata.ApplyAsync(new() { Preview = preview, SelectedFields = new HashSet<BusField> { BusField.People, BusField.Overview } }, token);
        Assert.Contains("CreditAssociation_IdentityRequired", applied.Warnings);
        db.ChangeTracker.Clear();
        Assert.Equal(old.Id, Assert.Single(await db.ItemPeople.ToListAsync(token)).PersonId);
        Assert.Equal("Remote overview", (await db.Movies.SingleAsync(token)).Overview);
        var associations = scope.ServiceProvider.GetRequiredService<IMediaCreditAssociationBus>();
        var editor = await associations.GetEditorAsync(movie.Id, token);
        await associations.SaveAsync(new(movie.Id, editor.Revision, [new(old.Id, null, MediaCreditRole.Director, "Manual")]), token);
        db.ChangeTracker.Clear();
        var generic = (await metadata.GetItemEditorAsync(movie.Id, token))!;
        await metadata.SaveItemEditorAsync(new() { Item = generic, ChangedFields = new HashSet<BusField>(), LockedFields = new HashSet<BusField>() }, token);
        db.ChangeTracker.Clear();
        Assert.Contains((await metadata.GetItemEditorAsync(movie.Id, token))!.LockedFields, x => x == BusField.People);
        provider.People = [new("Remote person", Core.MetadataPersonKind.Actor, ProviderIds: new Dictionary<string,string> { ["tmdb"] = "42" })];
        preview = await Preview();
        Assert.False(preview.RequiresPersonSelection);
        Assert.True(Assert.Single(preview.FieldChanges, x => x.Field == BusField.People).IsLocked);
        await Assert.ThrowsAsync<InvalidOperationException>(() => metadata.ApplyAsync(new() { Preview = preview, SelectedFields = new HashSet<BusField> { BusField.People } }, token));
        await metadata.ApplyAsync(new() { Preview = preview, SelectedFields = new HashSet<BusField> { BusField.People }, OverwriteLockedFields = true }, token);
        db.ChangeTracker.Clear();
        var snapshot = (await scope.ServiceProvider.GetRequiredService<MetadataStore>().GetItemSnapshotAsync(movie.Id, token))!;
        var credit = Assert.Single(snapshot.People);
        Assert.NotEqual(old.Id, credit.PersonId); Assert.Equal("42", credit.ProviderIds!["tmdb"]);
    }

    [Fact]
    public async Task Search_ranks_deduplicates_reports_provider_state_and_uses_exact_ids()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("metadata-bus-search");
        var provider = new FakeMetadataProvider();
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), provider);
        await EnsureReadyAsync(services, cancellationToken);

        await using var scope = services.CreateAsyncScope();
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var item = await files.ImportFileFixtureAsync(CreateMovie("Original title", Path.Combine(directory.Path, "movie.mkv")),
            cancellationToken: cancellationToken);
        var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();

        var providers = await metadata.GetProvidersAsync(itemId: item.Id, cancellationToken: cancellationToken);
        var info = Assert.Single(providers);
        Assert.Equal(FakeMetadataProvider.ProviderKey, info.Key);
        Assert.True(info.SupportsSearch);
        Assert.True(info.SupportsFetch);
        Assert.True(info.SupportsImages);
        Assert.False(info.IsLocal);
        Assert.True(info.IsConfigured);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            metadata.GetProvidersAsync(Guid.NewGuid(), cancellationToken));
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var unsupported = new Koukei.Data.Entities.Image.Photo.Photo { Name = "Unsupported" };
        db.Add(unsupported);
        await db.SaveChangesAsync(cancellationToken);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            metadata.GetProvidersAsync(unsupported.Id, cancellationToken));

        var ranked = await metadata.SearchAsync(new MetadataSearchRequest
        {
            ItemId = item.Id,
            Query = "Remote title"
        }, cancellationToken);
        var candidate = Assert.Single(ranked);
        Assert.Equal("remote-1", candidate.ExternalId);
        Assert.Equal("Remote title", candidate.Name);
        Assert.Contains(candidate.Warnings, value => value.Contains("cached", StringComparison.OrdinalIgnoreCase));

        var exact = await metadata.SearchAsync(new MetadataSearchRequest
        {
            ItemId = item.Id,
            Query = "Unrelated text",
            ExternalIds = [new MetadataExternalId(FakeMetadataProvider.ProviderKey, "remote-1")]
        }, cancellationToken);
        Assert.True(Assert.Single(exact).IsExactIdMatch);
    }

    [Fact]
    public async Task Preview_and_apply_respect_locks_are_selective_and_preserve_non_metadata_relations()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("metadata-bus-apply");
        var provider = new FakeMetadataProvider();
        var local = new ThrowingLocalMetadataProvider();
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), provider, local);
        await EnsureReadyAsync(services, cancellationToken);

        await using var scope = services.CreateAsyncScope();
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var collections = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
        var playlists = scope.ServiceProvider.GetRequiredService<IPlaylistBus>();
        var item = await files.ImportFileFixtureAsync(CreateMovie("Original title", Path.Combine(directory.Path, "movie.mkv")),
            cancellationToken: cancellationToken);
        await media.SetFavoriteAsync(item.Id, true, cancellationToken);
        var playlist = await playlists.CreateAsync("Keep me", cancellationToken: cancellationToken);
        Assert.Equal(1, (await playlists.AddItemsAsync(playlist.Id, [item.Id], playlist.Revision, cancellationToken)).AddedCount);
        var series = await collections.CreateAsync(MediaCollectionKind.MovieSeries, "Series",
            cancellationToken: cancellationToken);
        Assert.Equal(1, (await collections.ApplyAssignmentAsync(new Koukei.Application.Models.MediaCollectionAssignment
        {
            ExpectedRevisions = await collections.ReadAssignmentRevisionsAsync([item.Id, series.Id], cancellationToken),
            CollectionKind = MediaCollectionKind.MovieSeries,
            ItemIds = [item.Id],
            ExistingCollectionId = series.Id
        }, cancellationToken)).AffectedCount);

        var store = scope.ServiceProvider.GetRequiredService<MetadataStore>();
        await store.SetFieldLocksAsync(item.Id, (await store.GetItemSnapshotAsync(item.Id))!.Revision, [DataField.Overview], cancellationToken);
        var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var preview = await metadata.PreviewAsync(new MetadataPreviewRequest
        {
            ItemId = item.Id,
            ProviderKey = FakeMetadataProvider.ProviderKey,
            ExternalId = "remote-1",
            Mode = MetadataApplyMode.FillMissing,
            ImagePolicy = MetadataImagePolicy.KeepExisting
        }, cancellationToken);

        var overview = Assert.Single(preview.FieldChanges, change => change.Field == BusField.Overview);
        Assert.True(overview.IsLocked);
        Assert.False(overview.WillApply);
        Assert.Contains(preview.Warnings, value => value.Contains("Local NFO", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(preview.Warnings, value => value.Contains("cached", StringComparison.OrdinalIgnoreCase));
        Assert.True(Assert.Single(preview.FieldChanges,
            change => change.Field == BusField.ProductionYear).WillApply);

        var result = await metadata.ApplyAsync(new MetadataApplyRequest
        {
            Preview = preview,
            SelectedFields = new HashSet<BusField> { BusField.ProductionYear }
        }, cancellationToken);
        Assert.Equal(1, result.ChangedFieldCount);
        Assert.False(result.StructureChanged);
        Assert.Contains(result.Warnings, value => value.Contains("Local NFO", StringComparison.OrdinalIgnoreCase));

        var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        context.ChangeTracker.Clear();
        var persisted = await context.Movies.AsNoTracking()
            .Include(movie => movie.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File)
                .ThenInclude(file => file.MediaStreams)
            .SingleAsync(movie => movie.Id == item.Id, cancellationToken);
        var persistedFile = Assert.Single(Assert.Single(persisted.Versions).Parts).File;
        Assert.Equal("Original title", persisted.Name);
        Assert.Equal(Path.GetFullPath(Path.Combine(directory.Path, "movie.mkv")), persistedFile.Path);
        Assert.Equal(2024, persisted.ProductionYear);
        Assert.Equal(series.Id, (persisted.Membership == null ? (Guid?)null : persisted.Membership.ParentId));
        Assert.Single(persistedFile.MediaStreams);
        Assert.True((await context.UserMediaStates.AsNoTracking()
            .SingleAsync(state => state.ItemId == item.Id, cancellationToken)).IsFavorite);
        Assert.True(await context.PlaylistItems.AsNoTracking()
            .AnyAsync(link => link.ItemId == item.Id && link.PlaylistId == playlist.Id, cancellationToken));
        Assert.Empty(await context.MediaMetadataExternalIds.AsNoTracking()
            .Where(value => value.ItemId == item.Id).ToListAsync(cancellationToken));

        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => metadata.ApplyAsync(
            new MetadataApplyRequest
            {
                Preview = preview,
                SelectedFields = new HashSet<BusField> { BusField.ProductionYear }
            }, cancellationToken));
    }

    [Fact]
    public async Task Apply_rejects_changed_provider_documents_and_editor_can_explicitly_modify_locked_fields()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("metadata-bus-concurrency");
        var provider = new FakeMetadataProvider();
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), provider);
        await EnsureReadyAsync(services, cancellationToken);

        await using var scope = services.CreateAsyncScope();
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var item = await files.ImportFileFixtureAsync(CreateMovie("Original", Path.Combine(directory.Path, "movie.mkv")),
            cancellationToken: cancellationToken);
        scope.ServiceProvider.GetRequiredService<KoukeiDbContext>().ChangeTracker.Clear();
        var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var preview = await metadata.PreviewAsync(new MetadataPreviewRequest
        {
            ItemId = item.Id,
            ProviderKey = FakeMetadataProvider.ProviderKey,
            ExternalId = "remote-1",
            Mode = MetadataApplyMode.FillMissing,
            ImagePolicy = MetadataImagePolicy.KeepExisting
        }, cancellationToken);
        provider.Year = 2025;
        await Assert.ThrowsAsync<InvalidOperationException>(() => metadata.ApplyAsync(
            new MetadataApplyRequest
            {
                Preview = preview,
                SelectedFields = new HashSet<BusField> { BusField.ProductionYear }
            }, cancellationToken));

        var store = scope.ServiceProvider.GetRequiredService<MetadataStore>();
        await store.SetFieldLocksAsync(item.Id, (await store.GetItemSnapshotAsync(item.Id))!.Revision, [DataField.Name, DataField.ExternalIds], cancellationToken);
        var editor = Assert.IsType<MetadataItemEditor>(await metadata.GetItemEditorAsync(item.Id, cancellationToken));
        var saved = await metadata.SaveItemEditorAsync(new MetadataEditRequest
        {
            Item = editor with
            {
                Name = "User title",
                ExternalIds = [new MetadataExternalId(FakeMetadataProvider.ProviderKey, "manual-id", true)]
            },
            ChangedFields = new HashSet<BusField> { BusField.Name, BusField.ExternalIds },
            LockedFields = new HashSet<BusField> { BusField.Name, BusField.ExternalIds }
        }, cancellationToken);
        Assert.Equal("User title", saved.Name);
        Assert.Contains(BusField.Name, saved.LockedFields);
        Assert.Contains(BusField.ExternalIds, saved.LockedFields);
        Assert.Equal("manual-id", Assert.Single(saved.ExternalIds).Value);
    }

    [Fact]
    public async Task Image_apply_rejects_forged_candidates_and_only_writes_reviewed_fresh_images()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("metadata-bus-images");
        var provider = new FakeMetadataProvider();
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), provider);
        await EnsureReadyAsync(services, cancellationToken);

        await using var scope = services.CreateAsyncScope();
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var item = await files.ImportFileFixtureAsync(CreateMovie("Original", Path.Combine(directory.Path, "movie.mkv")),
            cancellationToken: cancellationToken);
        scope.ServiceProvider.GetRequiredService<KoukeiDbContext>().ChangeTracker.Clear();
        var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var preview = await metadata.PreviewAsync(new MetadataPreviewRequest
        {
            ItemId = item.Id,
            ProviderKey = FakeMetadataProvider.ProviderKey,
            ExternalId = "remote-1",
            ImagePolicy = MetadataImagePolicy.FillMissing
        }, cancellationToken);
        var selected = Assert.Single(preview.Images, image => image.IsSelected);

        await Assert.ThrowsAsync<InvalidOperationException>(() => metadata.ApplyAsync(
            new MetadataApplyRequest
            {
                Preview = preview,
                SelectedImages = [selected with { Url = "https://attacker.invalid/forged.jpg" }]
            }, cancellationToken));
        var context = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        Assert.False(await context.MediaArtwork.AsNoTracking()
            .AnyAsync(image => image.ItemId == item.Id, cancellationToken));

        var applied = await metadata.ApplyAsync(new MetadataApplyRequest
        {
            Preview = preview,
            SelectedImages = [selected]
        }, cancellationToken);
        Assert.Equal(1, applied.ChangedImageCount);
        var image = await context.MediaArtwork.AsNoTracking()
            .Include(value => value.Asset)
            .SingleAsync(value => value.ItemId == item.Id, cancellationToken);
        Assert.EndsWith("metadata-image.jpg", image.Asset.Path);
        Assert.Equal(64, image.Asset.ContentHash.Length);
        Assert.Equal(FakeMetadataProvider.ProviderKey, image.ProviderKey);
        Assert.True(image.IsUserSelected);
    }

    [Fact]
    public async Task Metadata_http_cache_is_durable_across_service_providers()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("metadata-bus-cache");
        var databasePath = Path.Combine(directory.Path, "koukei.db");
        var entry = new MetadataHttpCacheEntry(
            "{\"value\":1}"u8.ToArray(),
            "application/json",
            "\"etag\"",
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddHours(1));

        await using (var first = new ServiceCollection().AddKoukeiApplication(databasePath).BuildServiceProvider())
        {
            await EnsureReadyAsync(first, cancellationToken);
            await first.GetRequiredService<IMetadataHttpCache>()
                .SetAsync("fake:012345", entry, cancellationToken);
        }

        await using (var second = new ServiceCollection().AddKoukeiApplication(databasePath).BuildServiceProvider())
        {
            await EnsureReadyAsync(second, cancellationToken);
            var restored = await second.GetRequiredService<IMetadataHttpCache>()
                .GetAsync("fake:012345", cancellationToken);
            Assert.NotNull(restored);
            Assert.Equal(entry.Content, restored.Content);
            Assert.Equal(entry.ETag, restored.ETag);
            Assert.InRange(
                (entry.ExpiresAt - restored.ExpiresAt).Duration(),
                TimeSpan.Zero,
                TimeSpan.FromMilliseconds(1));
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Prepared_provider_images_retry_without_network_and_outer_rollback_preserves_original(bool borrow)
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("metadata-prepared-bus");
        var provider = new FakeMetadataProvider(); await using var services = CreateServices(Path.Combine(directory.Path, "db.sqlite"), provider);
        await using var scope = services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var movie = new Movie { Name = "Original" };
        db.Add(movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var preview = await bus.PreviewAsync(new() { ItemId = movie.Id, ProviderKey = FakeMetadataProvider.ProviderKey,
            ExternalId = "42", Mode = MetadataApplyMode.ReplaceSelected, ImagePolicy = MetadataImagePolicy.ReplaceSelected }, token);
        var fields = new HashSet<BusField> { BusField.Name, BusField.ProductionYear, BusField.Images };
        var selectedImages = preview.Images.Take(1).ToList(); Assert.Single(selectedImages);
        var request = new MetadataApplyRequest { Preview = preview, SelectedFields = fields, SelectedImages = selectedImages };
        using var prepared = await bus.PrepareApplyAsync(request, token);
        var calls = provider.FetchCalls + provider.ImageCalls; provider.Year = 1990; fields.Clear(); selectedImages.Clear();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        Assert.Equal(movie.Id, prepared.ItemId); Assert.Equal(movie.Revision, prepared.ExpectedRevision);
        Assert.Empty(await db.ArtworkAssets.ToArrayAsync(token)); Assert.Equal("Original", (await bus.GetItemEditorAsync(movie.Id, token))!.Name);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        if (borrow)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => bus.PrepareApplyAsync(request, token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => bus.ApplyAsync(request, token));
            Assert.Equal(calls, provider.FetchCalls + provider.ImageCalls);
        }
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectProviderPrepared BEFORE INSERT ON MediaArtwork BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => bus.ApplyPreparedAsync(prepared, token));
        Assert.Contains("failure", failure.InnerException!.Message);
        Assert.Equal(baseline, changes.Revision); Assert.Empty(await db.ArtworkAssets.ToArrayAsync(token));
        Assert.Equal("Original", (await bus.GetItemEditorAsync(movie.Id, token))!.Name);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectProviderPrepared", token);
        var result = await bus.ApplyPreparedAsync(prepared, token);
        Assert.Equal(2, result.ChangedFieldCount); Assert.Equal(1, result.ChangedImageCount);
        var editor = (await bus.GetItemEditorAsync(movie.Id, token))!;
        Assert.Equal("Remote title", editor.Name); Assert.Equal(2024, editor.ProductionYear);
        Assert.Single(await db.ArtworkAssets.ToArrayAsync(token)); Assert.Single(await db.MediaArtwork.ToArrayAsync(token));
        Assert.Equal(calls, provider.FetchCalls + provider.ImageCalls); Assert.Equal(baseline + (borrow ? 0 : 1), changes.Revision);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => bus.ApplyPreparedAsync(prepared, token));
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Equal("Original", (await bus.GetItemEditorAsync(movie.Id, token))!.Name);
            Assert.Empty(await db.ArtworkAssets.ToArrayAsync(token)); Assert.Equal(baseline, changes.Revision);
        }
        prepared.Dispose(); prepared.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => bus.ApplyPreparedAsync(prepared, token));
    }

    [Fact]
    public async Task Prepared_no_change_request_checks_version_and_disposal_without_notification_or_revision_bump()
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("metadata-prepared-noop");
        await using var services = CreateServices(Path.Combine(directory.Path, "db.sqlite"), new FakeMetadataProvider());
        await using var scope = services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var movie = new Movie { Name = "Original" };
        db.Add(movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var preview = await bus.PreviewAsync(new() { ItemId = movie.Id, ProviderKey = FakeMetadataProvider.ProviderKey, ExternalId = "42" }, token);
        using var prepared = await bus.PrepareApplyAsync(new() { Preview = preview }, token);
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        Assert.Equal(0, (await bus.ApplyPreparedAsync(prepared, token)).ChangedFieldCount);
        Assert.Equal(movie.Revision, (await bus.GetItemEditorAsync(movie.Id, token))!.Revision); Assert.Equal(baseline, changes.Revision);
        await scope.ServiceProvider.GetRequiredService<MetadataStore>().SetFieldLocksAsync(movie.Id, movie.Revision, [DataField.Name], token);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => bus.ApplyPreparedAsync(prepared, token)); Assert.Equal(baseline, changes.Revision);
        prepared.Dispose(); await Assert.ThrowsAsync<ObjectDisposedException>(() => bus.ApplyPreparedAsync(prepared, token));
    }

    [Fact]
    public async Task A_local_image_replaces_one_type_and_removing_it_reports_the_previous_path()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("management-images");
        await using var services = CreateServices(Path.Combine(directory.Path, "koukei.db"), new FakeMetadataProvider());
        await EnsureReadyAsync(services, token); await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var movie = new Movie { Name = "Movie" }; db.Add(movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var metadata = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>();
        var picture = Path.Combine(directory.Path, "poster.jpg");
        await File.WriteAllBytesAsync(picture, [0xff, 0xd8, 0xff, 0xe0, 1, 2, 3, 4], token);
        var before = (await metadata.GetItemEditorAsync(movie.Id, token))!.Revision;
        var baseline = changes.Revision;

        Assert.Null(await metadata.SetItemImageAsync(movie.Id, MediaArtworkKind.Poster, picture, token));
        Assert.Equal(baseline + 1, changes.Revision);
        var detail = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(movie.Id, token);
        var poster = Assert.Single(detail!.Artwork, artwork => artwork.Kind == MediaArtworkKind.Poster);
        Assert.DoesNotContain(detail.Artwork, artwork => artwork.Kind == MediaArtworkKind.Backdrop);
        Assert.True((await metadata.GetItemEditorAsync(movie.Id, token))!.Revision > before);

        // Removing returns the replaced path so the editor can offer undo; removing nothing changes nothing.
        Assert.Equal(poster.Path, await metadata.SetItemImageAsync(movie.Id, MediaArtworkKind.Poster, null, token));
        Assert.Empty((await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(movie.Id, token))!.Artwork);
        var removed = changes.Revision;
        Assert.Null(await metadata.SetItemImageAsync(movie.Id, MediaArtworkKind.Poster, null, token));
        Assert.Equal(removed, changes.Revision);
        await Assert.ThrowsAsync<FileNotFoundException>(() => metadata.SetItemImageAsync(movie.Id, MediaArtworkKind.Logo, Path.Combine(directory.Path, "missing.png"), token));
    }

    private static ServiceProvider CreateServices(
        string databasePath,
        FakeMetadataProvider provider,
        params IMetadataProvider[] additionalProviders)
    {
        var services = new ServiceCollection().AddKoukeiApplication(databasePath);
        services.AddSingleton<IMetadataProvider>(provider);
        foreach (var additional in additionalProviders)
        {
            services.AddSingleton(typeof(IMetadataProvider), additional);
        }

        services.AddSingleton<MetadataProviderRegistry>();
        services.AddSingleton<MetadataCandidateScorer>();
        services.AddSingleton<MetadataMergePlanner>();
        services.AddSingleton<IMetadataCredentialProvider, EmptyCredentialProvider>();
        services.AddSingleton<LocalImageDiscovery>();
        services.AddSingleton<IMetadataImageStore>(new FakeImageStore(Path.Combine(Path.GetDirectoryName(databasePath)!, "Assets", "Images")));
        services.AddSingleton<NfoMetadataWriter>();
        return services.BuildServiceProvider();
    }

    private static async Task EnsureReadyAsync(
        ServiceProvider services,
        CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>()
            .EnsureReadyAsync(cancellationToken);
    }

    private static MediaImportRequest CreateMovie(string name, string path) =>
        MediaImportRequestFactory.Create(
            name,
            path,
            MediaLibraryItemKind.Video,
            MediaLibraryCategory.Movie,
            extension: ".mkv",
            streams:
            [
                new Koukei.Application.Models.MediaStreamProbeResult
                {
                    Kind = MediaLibraryStreamKind.Video,
                    StreamIndex = 0,
                    Codec = "h264",
                    Width = 1920,
                    Height = 1080
                }
            ]);

    private sealed class EmptyCredentialProvider : IMetadataCredentialProvider
    {
        public ValueTask<string?> GetCredentialAsync(
            string providerKey,
            CancellationToken cancellationToken = default) => ValueTask.FromResult<string?>(null);
    }

    private sealed class FakeImageStore(string root) : IMetadataImageStore
    {
        public ValueTask<StoredMetadataImage> StoreAsync(
            Core.MetadataImageCandidate candidate,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(root);
            var path = Path.Combine(root, "metadata-image.jpg");
            byte[] bytes = [0xff, 0xd8, 0xff, 0xe0, 1, 2, 3, 4];
            File.WriteAllBytes(path, bytes);
            return ValueTask.FromResult(new StoredMetadataImage(path,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant(),
                "image/jpeg", bytes.Length, candidate.Width, candidate.Height));
        }
    }

    private sealed class ThrowingLocalMetadataProvider : ILocalMetadataProvider
    {
        public string Key => NfoMetadataProvider.ProviderKey;

        public string DisplayName => "Local NFO";

        public MetadataProviderCapabilities Capabilities => MetadataProviderCapabilities.LocalMetadata;

        public IReadOnlySet<Core.MetadataMediaKind> SupportedMediaKinds { get; } =
            new HashSet<Core.MetadataMediaKind> { Core.MetadataMediaKind.Movie };

        public ValueTask<Core.MetadataProviderResult<Core.MetadataDocument>> ReadAsync(
            Core.MetadataLookup lookup,
            CancellationToken cancellationToken = default) =>
            throw new InvalidDataException("Malformed NFO");
    }

    private sealed class FakeMetadataProvider :
        IMetadataSearchProvider,
        IMetadataFetchProvider,
        IMetadataImageProvider
    {
        public const string ProviderKey = "fake";

        public int FetchCalls { get; private set; }
        public int ImageCalls { get; private set; }
        public int Year { get; set; } = 2024;
        public IReadOnlyList<Core.MetadataPerson>? People { get; set; }

        public Core.MetadataSearchRequest? LastSearch { get; private set; }

        public string Key => ProviderKey;

        public string DisplayName => "Fake Provider";

        public MetadataProviderCapabilities Capabilities =>
            MetadataProviderCapabilities.Search |
            MetadataProviderCapabilities.Fetch |
            MetadataProviderCapabilities.Images;

        public IReadOnlySet<Core.MetadataMediaKind> SupportedMediaKinds { get; } =
            new HashSet<Core.MetadataMediaKind>
            {
                Core.MetadataMediaKind.Movie,
                Core.MetadataMediaKind.MovieSeries
            };

        public ValueTask<Core.MetadataProviderResult<IReadOnlyList<Core.MetadataCandidate>>> SearchAsync(
            Core.MetadataSearchRequest request,
            CancellationToken cancellationToken = default)
        {
            LastSearch = request;
            IReadOnlyList<Core.MetadataCandidate> candidates =
            [
                new Core.MetadataCandidate(Key, "remote-1", request.MediaKind, "Remote title",
                    Year: Year, ExternalIds: new Dictionary<string, string> { [Key] = "remote-1" },
                    ProviderScore: 0.2),
                new Core.MetadataCandidate(Key, "remote-1", request.MediaKind, "Remote title",
                    Year: Year, ExternalIds: new Dictionary<string, string> { [Key] = "remote-1" },
                    ProviderScore: 0.9)
            ];
            return ValueTask.FromResult(new Core.MetadataProviderResult<IReadOnlyList<Core.MetadataCandidate>>(
                candidates,
                IsFromCache: true,
                IsStale: true));
        }

        public ValueTask<Core.MetadataProviderResult<Core.MetadataDocument>> FetchAsync(
            Core.MetadataFetchRequest request,
            CancellationToken cancellationToken = default)
        {
            FetchCalls++;
            var fields = new Dictionary<Core.MetadataField, Core.MetadataValue>
            {
                [Core.MetadataField.Name] = Core.MetadataValue.Provided("Remote title"),
                [Core.MetadataField.Overview] = Core.MetadataValue.Provided("Remote overview"),
                [Core.MetadataField.ProductionYear] = Core.MetadataValue.Provided(Year),
                [Core.MetadataField.PrimaryImage] = Core.MetadataValue.Provided(
                    new Core.MetadataImageCandidate(
                        Core.MetadataImageType.Primary,
                        new Uri("https://images.example.test/poster.jpg"),
                        Key,
                        Width: 1000,
                        Height: 1500))
            };
            if (People is not null) fields[Core.MetadataField.People] = Core.MetadataValue.Provided(People);
            var document = new Core.MetadataDocument(
                request.MediaKind,
                new Core.MetadataSource(Core.MetadataSourceKind.RemoteProvider, Key,
                    request.ProviderItemId, DateTimeOffset.UtcNow),
                fields,
                new Dictionary<string, string> { [Key] = request.ProviderItemId });
            return ValueTask.FromResult(new Core.MetadataProviderResult<Core.MetadataDocument>(
                document,
                IsFromCache: true,
                IsStale: true));
        }

        public ValueTask<Core.MetadataProviderResult<IReadOnlyList<Core.MetadataImageCandidate>>> GetImagesAsync(
            Core.MetadataImageRequest request,
            CancellationToken cancellationToken = default)
        {
            ImageCalls++;
            IReadOnlyList<Core.MetadataImageCandidate> images =
            [
                new Core.MetadataImageCandidate(
                    Core.MetadataImageType.Primary,
                    new Uri("https://images.example.test/poster.jpg"),
                    Key,
                    Width: 1000,
                    Height: 1500)
            ];
            return ValueTask.FromResult(new Core.MetadataProviderResult<IReadOnlyList<Core.MetadataImageCandidate>>(
                images));
        }
    }
}
