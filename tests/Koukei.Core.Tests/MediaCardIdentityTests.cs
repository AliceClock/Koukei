using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;

namespace Koukei.Core.Tests;

public sealed class MediaCardIdentityTests
{
    [Fact]
    public async Task Cards_read_only_the_first_linked_thumbnail_but_details_preserve_candidates()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("thumbnail-candidates.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Thumbnail candidates" };
        for (var index = 10; index >= 1; index--)
            movie.Images.Add(new() { ImageType = LinkedImageType.Thumb, ImageIndex = index,
                MediaFile = new() { Path = temp.GetPath($"thumb-{index}.jpg") } });
        movie.Images.Add(new() { ImageType = LinkedImageType.Thumb, ImageIndex = 0 });
        db.Add(movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaLibraryService(db);
        var card = Assert.Single((await service.SearchAsync(new())).Items);
        Assert.Equal(temp.GetPath("thumb-1.jpg"), card.DerivedThumbnailPath);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(11, (await service.GetAsync(movie.Id))!.Images.Count);
    }

    [Fact]
    public async Task Collection_members_share_card_credit_and_attachment_rules_without_changing_identity()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("member-cards.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var series = new MovieSeries { Name = "Collection" };
        var file = new MediaFile { Path = temp.GetPath("movie.mkv") };
        file.AttachmentLinks.Add(new() { Role = MediaFileRole.Subtitle,
            AttachmentFile = new() { Path = temp.GetPath("movie.srt"), Availability = MediaFileAvailability.Available } });
        file.AttachmentLinks.Add(new() { Role = MediaFileRole.Subtitle, SortOrder = 1,
            AttachmentFile = new() { Path = temp.GetPath("missing.srt"), Availability = MediaFileAvailability.Missing } });
        var person = new Person { Name = "Identity" };
        var movie = new Movie { Name = "Member", Membership = MediaMembership.ForParent(series),
            Versions = [MediaVersion.ForFile(file.Id)], RelatedPeople =
            [new() { Person = person, Role = RoleKind.Artist, CreditedAs = "Credit" },
             new() { Person = person, Role = RoleKind.Actor, RoleName = "Character" }] };
        db.Add(file); db.Add(movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var card = Assert.Single((await new MediaCollectionService(db).GetItemsAsync(new() { CollectionId = series.Id })).Items);
        Assert.Equal(movie.Id, card.Id);
        Assert.Equal(series.Id, card.ParentId);
        Assert.Equal("Credit", Assert.Single(card.Credits).CreditedAs);
        Assert.Equal(file.Id, card.PrimaryFile!.Id);
        Assert.Equal(temp.GetPath("movie.srt"), Assert.Single(card.PrimaryFile!.Attachments).Path);
        Assert.Empty(db.ChangeTracker.Entries());
        var detail = await new MediaLibraryService(db).GetAsync(movie.Id);
        Assert.Equal(2, detail!.RelatedPeople.Count);
        Assert.Equal(2, detail.GetPrimaryFile()!.AttachmentLinks.Count);
    }

    [Fact]
    public async Task Cards_only_read_usable_attachments_while_details_keep_unavailable_files()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("attachment-availability.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var file = new MediaFile { Path = temp.GetPath("movie.mkv") };
        var states = Enum.GetValues<MediaFileAvailability>();
        foreach (var state in states)
            file.AttachmentLinks.Add(new()
            {
                AttachmentFile = new() { Path = temp.GetPath($"{state}.srt"), Availability = state },
                Role = MediaFileRole.Subtitle, SortOrder = (int)state
            });
        var movies = Enumerable.Range(0, 2).Select(index => new Movie
        {
            Name = $"Movie {index}", Versions = [MediaVersion.ForFile(file.Id)]
        }).ToArray();
        db.Add(file); db.AddRange(movies); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaLibraryService(db);
        foreach (var card in (await service.SearchAsync(new())).Items
                     .Concat(await service.GetSimilarAsync(movies[0].Id)))
        {
            var attachments = card.PrimaryFile!.Attachments;
            Assert.Equal(2, attachments.Count);
            Assert.All(attachments, link => Assert.True(link.Availability is
                MediaFileAvailability.Available or MediaFileAvailability.Unmanaged));
        }
        Assert.Empty(db.ChangeTracker.Entries());
        var detail = await service.GetAsync(movies[0].Id);
        Assert.Equal(states.Length, detail!.GetPrimaryFile()!.AttachmentLinks.Count);
    }

    [Fact]
    public async Task Cards_keep_direct_membership_and_terminal_ancestry_after_explicit_loading()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("ancestry.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var series = new Koukei.Data.Entities.Video.TV.TvSeries { Name = "Series" };
        var season = new Koukei.Data.Entities.Video.TV.TvSeason { Name = "Season", Membership = MediaMembership.ForParent(series) };
        var episode = new Koukei.Data.Entities.Video.TV.TvEpisode { Name = "Episode", Membership = MediaMembership.ForParent(season) };
        db.Add(episode); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var card = Assert.Single((await new MediaLibraryService(db).SearchAsync(new() { Kind = MediaItemKind.TvEpisode })).Items);
        Assert.Equal(season.Id, card.ParentId);
        Assert.Equal(series.Id, card.RootAncestorId);
        Assert.Equal(MediaItemKind.TvSeries, card.RootAncestorKind);
        Assert.Equal("Series", card.RootAncestorName);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cards_choose_one_stable_image_per_used_purpose_while_details_keep_all_images(bool manuallySelected)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("images.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var asset = new ArtworkAsset { ContentHash = new string('a', 64),
            RelativePath = $"Images/{new string('a', 64)}.png", ContentType = "image/png", FileSize = 128 };
        var movie = new Movie { Name = "Artwork choices" };
        foreach (var type in Enum.GetValues<LinkedImageType>())
            for (var index = 0; index < 3; index++)
                movie.Artwork.Add(new() { Asset = asset, ImageType = type, ImageIndex = 2 - index,
                    IsUserSelected = manuallySelected && index == 0 });
        var expected = movie.Artwork.Where(image => image.ImageType != LinkedImageType.Logo)
            .GroupBy(image => image.ImageType).ToDictionary(group => group.Key,
                group => group.OrderByDescending(image => image.IsUserSelected)
                    .ThenBy(image => image.ImageIndex).ThenBy(image => image.Id).First().Id);
        db.Add(movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaLibraryService(db);
        var card = Assert.Single((await service.SearchAsync(new())).Items);
        Assert.Equal(4, card.Artwork.Count);
        Assert.All(card.Artwork, image =>
        {
            Assert.Equal(expected[image.ImageType], image.Id);
            Assert.NotNull(image.Path);
        });
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(15, (await service.GetAsync(movie.Id))!.Artwork.Count);
    }

    [Theory]
    [InlineData(MediaItemKind.MusicAlbum)]
    [InlineData(MediaItemKind.Music)]
    [InlineData(MediaItemKind.MusicVideo)]
    [InlineData(MediaItemKind.Book)]
    [InlineData(MediaItemKind.BookSeries)]
    [InlineData(MediaItemKind.AudioBook)]
    [InlineData(MediaItemKind.AudioBookSeries)]
    public async Task Card_query_matches_primary_credit_projection_for_each_media_kind(MediaItemKind kind)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("roles.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        MediaItem item = kind switch
        {
            MediaItemKind.MusicAlbum => new Koukei.Data.Entities.Audio.Music.MusicAlbum(),
            MediaItemKind.Book => new Koukei.Data.Entities.Document.Book.Book(),
            MediaItemKind.BookSeries => new Koukei.Data.Entities.Document.Book.BookSeries(),
            MediaItemKind.AudioBookSeries => new Koukei.Data.Entities.Audio.AudioBook.AudioBookSeries(),
            _ => MediaItemFactory.CreatePlayable(kind)
        };
        item.Name = "Credit projection";
        var person = new Person { Name = "Identity" };
        foreach (var role in new[] { RoleKind.Artist, RoleKind.AlbumArtist, RoleKind.Author, RoleKind.Narrator })
            item.RelatedPeople.Add(new() { Person = person, Role = role, CreditedAs = role.ToString() });
        db.Add(item); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaLibraryService(db);
        var card = Assert.Single((await service.SearchAsync(new())).Items);
        var expected = MediaCreditProjection.PrimaryRole(kind);
        Assert.Equal(expected, Assert.Single(card.Credits).Role);
        Assert.Equal(expected.ToString(), card.Artist);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(4, (await service.GetAsync(item.Id))!.RelatedPeople.Count);
    }

    [Fact]
    public async Task Cards_load_streams_only_for_the_resumed_part_and_follow_default_changes()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("streams.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var files = Enumerable.Range(0, 3).Select(i => new MediaFile
        {
            Path = temp.GetPath($"part{i}.mkv"),
            MediaStreams = [new VideoStreamInfo { StreamIndex = 0, Codec = $"codec{i}" }]
        }).ToArray();
        foreach (var file in files)
            file.AttachmentLinks.Add(new()
            {
                AttachmentFile = new() { Path = Path.ChangeExtension(file.Path, ".srt") },
                Role = MediaFileRole.Subtitle
            });
        var version = MediaVersion.ForFile(files[0].Id);
        var resumed = new VersionPart { FileId = files[1].Id, SortOrder = 1 };
        version.Parts.Add(resumed);
        version.UserState = new() { PartId = resumed.Id, PlaybackPositionTicks = 100 };
        var alternate = MediaVersion.ForFile(files[2].Id, false);
        var movie = new Movie { Name = "Multiple parts", Versions = [version, alternate] };
        db.AddRange(files); db.Add(movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaLibraryService(db);
        var card = Assert.Single((await service.SearchAsync(new())).Items);
        Assert.Equal(files[1].Id, card.PrimaryFile!.Id);
        Assert.Equal("codec1", Assert.Single(card.PrimaryFile!.Streams).Codec);
        Assert.Equal(Path.ChangeExtension(files[1].Path, ".srt"),
            Assert.Single(card.PrimaryFile!.Attachments).Path);
        Assert.Empty(db.ChangeTracker.Entries());

        var persisted = await db.Set<MediaVersion>().FindAsync(version.Id);
        persisted!.UserState!.PlaybackPositionTicks = 0;
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        card = Assert.Single((await service.SearchAsync(new())).Items);
        Assert.Equal(files[0].Id, card.PrimaryFile!.Id);
        Assert.Equal("codec0", Assert.Single(card.PrimaryFile!.Streams).Codec);
        Assert.Equal(Path.ChangeExtension(files[0].Path, ".srt"),
            Assert.Single(card.PrimaryFile!.Attachments).Path);
        Assert.Empty(db.ChangeTracker.Entries());
        var detail = await service.GetAsync(movie.Id);
        Assert.All(detail!.Versions.SelectMany(v => v.Parts), part =>
        {
            Assert.Single(part.File.MediaStreams);
            Assert.Single(part.File.AttachmentLinks);
        });
    }

    [Fact]
    public async Task Shared_read_graph_preserves_work_identity_and_reuses_file_and_person_without_tracking()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("cards.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var file = new MediaFile { Path = temp.GetPath("shared.mkv") };
        var person = new Person { Name = "Same person" };
        var library = new MediaLibrary { Name = "Movies" };
        var movies = Enumerable.Range(0, 4).Select(i => new Movie
        {
            Name = "Same work", LibraryMemberships = [new() { Library = library }],
            Versions = [MediaVersion.ForFile(file.Id)],
            RelatedPeople = [new() { Person = person, Role = RoleKind.Artist, RoleName = $"Role {i}" },
                new() { Person = person, Role = RoleKind.Actor, RoleName = $"Character {i}" }]
        }).ToArray();
        db.Add(file); db.AddRange(movies); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaLibraryService(db);
        var page = await service.SearchAsync(new() { Take = 60 });
        Verify(page.Items, 4);
        Verify(await service.GetSimilarAsync(movies[0].Id), 3);
        Assert.Empty(db.ChangeTracker.Entries());
        var detail = await service.GetAsync(movies[0].Id);
        Assert.Equal(2, detail!.RelatedPeople.Count);
        Assert.Contains(detail.RelatedPeople, link => link.Role == RoleKind.Actor);

        static void Verify(IReadOnlyList<Koukei.Data.Dtos.MediaLibraryCard> items, int count)
        {
            Assert.Equal(count, items.Count);
            Assert.Equal(count, items.Select(item => item.Id).Distinct().Count());
            var firstFile = items[0].PrimaryFile;
            var firstPerson = items[0].Credits.Single().PersonId;
            Assert.All(items, item =>
            {
                Assert.Same(firstFile, item.PrimaryFile);
                Assert.Equal(firstPerson, item.Credits.Single().PersonId);
            });
            Assert.Equal(count, items.Select(item => item.Credits.Single().RoleName).Distinct().Count());
        }
    }
}
