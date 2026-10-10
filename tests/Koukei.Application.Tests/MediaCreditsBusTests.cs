using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Enums;
using Koukei.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class MediaCreditsBusTests
{
    [Fact]
    public async Task Studio_directory_bus_exposes_cursors_and_keeps_same_name_unlinked_entities()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("studio-cursors");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "credits.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var studios = Enumerable.Range(0, 3).Select(i => new Studio { Name = "Same", Disambiguation = "Company " + i }).ToArray();
        db.AddRange(studios);
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaCreditsBus>();
        var first = await bus.SearchStudiosAsync(new() { IncludeUnlinked = true, Take = 1 }, token);
        Assert.NotNull(first.NextCursor);
        var second = await bus.SearchStudiosAsync(new() { IncludeUnlinked = true, Take = 2, Cursor = first.NextCursor }, token);
        Assert.Equal(1, second.Skip);
        Assert.Null(second.NextCursor);
        Assert.Equal(studios.Select(x => x.Id).Order(), first.Items.Concat(second.Items).Select(x => x.Id).Order());
        Assert.All(first.Items.Concat(second.Items), x => Assert.Equal(0, x.WorkCount));
        await Assert.ThrowsAsync<ArgumentException>(() => bus.SearchStudiosAsync(new() { Cursor = first.NextCursor }, token));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Credits_keep_ids_all_roles_and_collection_navigation_without_writes()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("credits-bus");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "credits.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var person = new Person { Name = "Multi-role person" };
        var studio = new Studio { Name = "Company" };
        var movie = new Movie { Name = "Film" };
        var roles = Enum.GetValues<RoleKind>();
        foreach (var role in roles) movie.RelatedPeople.Add(new() { Person = person, Role = role, SortOrder = (int)role });
        movie.Studios.Add(new() { Studio = studio });
        var album = new MusicAlbum { Name = "Album" };
        album.RelatedPeople.Add(new() { Person = person, Role = RoleKind.AlbumArtist });
        var book = new Koukei.Data.Entities.Document.Book.Book { Name = "Book" };
        book.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Author });
        var photo = new Koukei.Data.Entities.Image.Photo.Photo { Name = "Photo" };
        photo.Studios.Add(new() { Studio = studio });
        db.AddRange(movie, album, book, photo);
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaCreditsBus>();
        var entry = Assert.Single((await bus.SearchPeopleAsync(new(), token)).Items);
        Assert.Equal(person.Id, entry.Id);
        Assert.Equal(3, entry.WorkCount);
        Assert.Equal(roles.Select(role => role.ToString()).Order(), entry.Roles.Select(role => role.ToString()).Order());
        var works = await bus.GetPersonWorksAsync(person.Id, new(), token);
        var firstPage = await bus.GetPersonWorksAsync(person.Id, new() { Take = 1 }, token);
        Assert.NotNull(firstPage.NextCursor);
        var nextPage = await bus.GetPersonWorksAsync(person.Id, new() { Take = 2, Cursor = firstPage.NextCursor }, token);
        Assert.Null(nextPage.NextCursor);
        Assert.Equal(works.Items.Select(x => x.Id), firstPage.Items.Concat(nextPage.Items).Select(x => x.Id));
        var albumWork = Assert.Single(works.Items, work => work.Id == album.Id);
        Assert.Equal(MediaCollectionKind.MusicAlbum, albumWork.CollectionKind);
        Assert.Equal(MediaLibraryCategory.Music, albumWork.Category);
        Assert.True(albumWork.CanOpenDetails);
        Assert.False(Assert.Single(works.Items, work => work.Id == book.Id).CanOpenDetails);
        Assert.Single((await bus.GetPersonWorksAsync(person.Id, new() { Family = MediaCreditWorkFamily.Other }, token)).Items);
        Assert.Single((await bus.GetStudioWorksAsync(studio.Id, new() { Family = MediaCreditWorkFamily.Images }, token)).Items);
        Assert.Equal(2, (await bus.GetStudioAsync(studio.Id, token))!.WorkCount);
        var detail = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(movie.Id, token);
        Assert.NotNull(detail);
        Assert.Equal(studio.Name, Assert.Single(detail.StudioNames));
        Assert.Equal(studio.Id, Assert.Single(detail.Studios).StudioId);
        Assert.Equal(roles.Length, detail.People.Count);
        Assert.Equal(roles.Length, detail.People.Select(credit => credit.Role).Distinct().Count());
        Assert.False(db.ChangeTracker.HasChanges());
        Assert.Null(await bus.GetPersonAsync(Guid.NewGuid(), token));
    }
}
