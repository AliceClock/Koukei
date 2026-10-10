using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class MediaCreditAssociationBusTests
{
    [Fact]
    public async Task Candidate_cursor_crosses_bus_boundary_without_repeating_namesakes()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("candidate-cursor");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "credits.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        db.AddRange(Enumerable.Range(0, 65).Select(_ => new Person { Name = "Namesake" }));
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaCreditAssociationBus>();
        var first = await bus.SearchPeopleAsync("Namesake", cancellationToken: token);
        Assert.Equal(60, first.Items.Count); Assert.NotNull(first.NextCursor);
        var last = await bus.SearchPeopleAsync("Namesake", first.NextCursor, cancellationToken: token);
        Assert.Equal(5, last.Items.Count); Assert.Null(last.NextCursor);
        Assert.Equal(65, first.Items.Concat(last.Items).Select(person => person.Id).Distinct().Count());
        Assert.Equal(65, last.TotalCount);
    }

    [Fact]
    public async Task Local_import_preserves_track_and_album_credit_identities_and_never_repopulates_a_managed_clear()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("credit-import");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "credits.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var mediaPath = Path.Combine(directory.Path, "song.flac");
        var writer = new Koukei.Metadata.Local.NfoMetadataWriter();
        foreach (var album in new[] { false, true })
        {
            var kind = album ? Koukei.Metadata.Models.MetadataMediaKind.MusicAlbum : Koukei.Metadata.Models.MetadataMediaKind.MusicTrack;
            var role = album ? Koukei.Metadata.Models.MetadataPersonKind.AlbumArtist : Koukei.Metadata.Models.MetadataPersonKind.Artist;
            var person = new Koukei.Metadata.Models.MetadataPerson("Canonical artist", role,
                ProviderIds: new Dictionary<string, string> { ["musicbrainz"] = "mb-artist" }, CreditedAs: album ? "Album credit" : "Track credit");
            await writer.WriteAsync(Path.Combine(directory.Path, album ? "album.nfo" : "song.nfo"),
                new(kind, new(Koukei.Metadata.Models.MetadataSourceKind.User, "user"),
                    new Dictionary<Koukei.Metadata.Models.MetadataField, Koukei.Metadata.Models.MetadataValue>
                    { [Koukei.Metadata.Models.MetadataField.People] = Koukei.Metadata.Models.MetadataValue.Provided(new[] { person }) }), new(true), token);
        }
        var albumId = Guid.NewGuid();
        var request = new MediaImportCommitRequest
        {
            DetectedKind = MediaLibraryItemKind.Audio, Category = MediaLibraryCategory.Music, Title = "Song",
            Artist = "Raw A & B", NewAlbumDraftId = albumId, NewAlbumName = "Album",
            File = new MediaFileProbeResult { Path = mediaPath, Extension = ".flac" }
        };
        var imports = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
        var result = await imports.CommitPreparedAsync(request, token);
        Assert.Equal(MediaImportCommitStatus.Imported, result.Status); Assert.Empty(result.Warnings);
        db.ChangeTracker.Clear();
        var personId = Assert.Single(await db.People.ToListAsync(token)).Id;
        var associations = scope.ServiceProvider.GetRequiredService<IMediaCreditAssociationBus>();
        var trackEditor = await associations.GetEditorAsync(result.MediaItemId!.Value, token);
        var albumEditor = await associations.GetEditorAsync(albumId, token);
        Assert.Equal("Track credit", Assert.Single(trackEditor.Credits).CreditedAs);
        Assert.Equal(MediaCreditRole.Artist, trackEditor.Credits[0].Role);
        Assert.Equal("Album credit", Assert.Single(albumEditor.Credits).CreditedAs);
        Assert.Equal(MediaCreditRole.AlbumArtist, albumEditor.Credits[0].Role);
        Assert.Equal(personId, albumEditor.Credits[0].PersonId);
        await associations.SaveAsync(new(trackEditor.ItemId, trackEditor.Revision, []), token);
        await imports.CommitPreparedAsync(request, token);
        Assert.Empty((await associations.GetEditorAsync(trackEditor.ItemId, token)).Credits);
    }

    [Fact]
    public async Task Ambiguous_local_import_keeps_the_media_and_reports_person_review_without_creating_a_namesake()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("credit-import-ambiguous");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "credits.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        db.People.Add(new() { Name = "Ambiguous" }); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        await File.WriteAllTextAsync(Path.Combine(directory.Path, "movie.nfo"),
            "<movie><actor><name>Ambiguous</name><role>Character</role></actor></movie>", token);
        var result = await scope.ServiceProvider.GetRequiredService<IMediaImportBus>().CommitPreparedAsync(new()
        {
            DetectedKind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.Movie, Title = "Film",
            File = new MediaFileProbeResult { Path = Path.Combine(directory.Path, "movie.mkv"), Extension = ".mkv" }
        }, token);
        Assert.Equal(MediaImportCommitStatus.Imported, result.Status);
        Assert.Contains(result.Warnings, warning => warning.Code == "CreditAssociation_IdentityRequired");
        db.ChangeTracker.Clear(); Assert.Single(await db.People.ToListAsync(token)); Assert.Empty(await db.ItemPeople.ToListAsync(token));
    }

    [Theory]
    [InlineData(MediaItemKind.Music)]
    [InlineData(MediaItemKind.MusicAlbum)]
    [InlineData(MediaItemKind.Movie)]
    [InlineData(MediaItemKind.Book)]
    [InlineData(MediaItemKind.AudioBook)]
    public void Local_snapshot_exports_empty_people_as_a_complete_relationship_set(MediaItemKind kind)
    {
        var document = MetadataBusMapper.ToCurrentDocument(new Koukei.Data.Dtos.MetadataItemSnapshot
        { ItemId = Guid.NewGuid(), ItemKind = kind, Name = "No credits" });
        var people = document[Koukei.Metadata.Models.MetadataField.People];
        Assert.True(people.IsProvided);
        Assert.True(people.IsEmpty);
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<Koukei.Metadata.Models.MetadataPerson>>(people.Value));
    }

    [Fact]
    public void Historical_artist_lock_protects_the_entire_people_projection_unit()
    {
        var snapshot = new Koukei.Data.Dtos.MetadataItemSnapshot
        {
            ItemKind = MediaItemKind.Music,
            FieldLocks = [new(Koukei.Data.Enums.MetadataField.Artist, DateTimeOffset.UtcNow)]
        };
        var locks = MetadataBusMapper.ToCoreLocks(snapshot);
        Assert.Contains(Koukei.Metadata.Models.MetadataField.People, locks);
        Assert.Contains(Koukei.Metadata.Models.MetadataField.Artist, locks);
    }

    [Fact]
    public void Display_groups_keep_identity_order_namesakes_and_distinct_author_narrator_roles()
    {
        var author = Guid.NewGuid(); var namesake = Guid.NewGuid();
        var groups = MediaCreditPresentation.Group(new[]
        {
            new MediaCredit { PersonId = namesake, Name = "Same", Role = MediaCreditRole.Author, SortOrder = 2 },
            new MediaCredit { PersonId = author, Name = "Same", CreditedAs = "Pen name", Role = MediaCreditRole.Author, SortOrder = 0 },
            new MediaCredit { PersonId = author, Name = "Same", CreditedAs = "Voice", Role = MediaCreditRole.Narrator, SortOrder = 3 },
            new MediaCredit { PersonId = author, Name = "Same", CreditedAs = "Other", Role = MediaCreditRole.Author, RoleName = "Co-author", SortOrder = 1 }
        });
        Assert.Equal("Pen name, Same", groups.Single(x => x.Role == MediaCreditRole.Author).DisplayText);
        Assert.Equal(new[] { author, namesake }, groups.Single(x => x.Role == MediaCreditRole.Author).People.Select(x => x.PersonId));
        Assert.Equal("Voice", groups.Single(x => x.Role == MediaCreditRole.Narrator).DisplayText);
    }

    [Fact]
    public void Metadata_person_mapping_preserves_every_role_and_both_local_and_provider_ids()
    {
        var id = Guid.NewGuid();
        foreach (var role in Enum.GetValues<RoleKind>())
        {
            var source = new Koukei.Data.Dtos.MetadataPersonValue("Person", role, 8, RoleName: "Specific work",
                PersonId: id, ProviderIds: new Dictionary<string, string> { ["tmdb"] = "42" }, CreditedAs: "Stage name", LocalDatabaseId: id);
            var mapped = MetadataBusMapper.ToDataPerson(MetadataBusMapper.ToCorePerson(source));
            Assert.Equal(role, mapped.Role); Assert.Equal(id, mapped.PersonId);
            Assert.Equal(8, mapped.SortOrder); Assert.Equal("Specific work", mapped.RoleName);
            Assert.Equal("42", mapped.ProviderIds!["tmdb"]); Assert.Equal("Stage name", mapped.CreditedAs); Assert.Equal(id, mapped.LocalDatabaseId);
        }
    }

    [Fact]
    public async Task Editor_round_trips_every_role_and_namesakes_and_reports_cross_scope_conflicts()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("association-bus");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "credits.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var person = new Person { Name = "Same name" };
        var movie = new Movie { Name = "Film" };
        db.AddRange(person, movie); await db.SaveChangesAsync(token);
        var bus = scope.ServiceProvider.GetRequiredService<IMediaCreditAssociationBus>();
        var initial = await bus.GetEditorAsync(movie.Id, token);
        Assert.Empty(initial.Credits);
        Assert.Equal(MediaCreditRole.Actor, initial.SuggestedRoles[0]);
        Assert.Equal(0, Assert.Single((await bus.SearchPeopleAsync("Same", cancellationToken: token)).Items).WorkCount);
        var rows = Enum.GetValues<MediaCreditRole>().Select(role => new MediaCreditAssociationEntry(person.Id, null, role, role.ToString())).ToArray();
        await bus.SaveAsync(new(movie.Id, initial.Revision, rows), token);
        var saved = await bus.GetEditorAsync(movie.Id, token);
        Assert.Equal(Enum.GetValues<RoleKind>().Select(x => x.ToString()).Order(), saved.Credits.Select(x => x.Role.ToString()).Order());
        Assert.All(saved.Credits, credit => Assert.Equal(person.Id, credit.PersonId));
        Assert.Equal(1, Assert.Single((await bus.SearchPeopleAsync("Same", cancellationToken: token)).Items).WorkCount);
        await using var second = services.CreateAsyncScope();
        var competing = second.ServiceProvider.GetRequiredService<IMediaCreditAssociationBus>();
        var version = await competing.GetEditorAsync(movie.Id, token);
        var namesakeId = Guid.NewGuid();
        await competing.SaveAsync(new(movie.Id, version.Revision, [new(namesakeId, person.Name, MediaCreditRole.Author, null)]), token);
        var conflict = await Assert.ThrowsAsync<MediaCreditAssociationException>(() => bus.SaveAsync(new(movie.Id, saved.Revision, rows), token));
        Assert.Equal("Conflict", conflict.Code);
        Assert.Equal(2, (await bus.SearchPeopleAsync("Same", cancellationToken: token)).TotalCount);
        Assert.Equal(namesakeId, Assert.Single((await bus.GetEditorAsync(movie.Id, token)).Credits).PersonId);
        await second.ServiceProvider.GetRequiredService<KoukeiDbContext>().MediaItems.IgnoreAutoIncludes().Where(x => x.Id == movie.Id).ExecuteDeleteAsync(token);
        Assert.Equal("Deleted", (await Assert.ThrowsAsync<MediaCreditAssociationException>(() => bus.GetEditorAsync(movie.Id, token))).Code);
    }

}
