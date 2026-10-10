using System.Xml;
using Koukei.Metadata.Local;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Tests;

public sealed class LocalMetadataTests
{
    [Fact]
    public async Task NfoReader_UsesLastAliasValueLikeJellyfin()
    {
        using var directory = new TemporaryDirectory("nfo-alias");
        await File.WriteAllTextAsync(
            Path.Combine(directory.Path, "movie.nfo"),
            "<movie><plot>old</plot><overview>new</overview></movie>");

        var result = await new NfoMetadataProvider().ReadAsync(new MetadataLookup(
            Guid.NewGuid(),
            MetadataMediaKind.Movie,
            "Example",
            Path: Path.Combine(directory.Path, "Example.mkv")));

        Assert.NotNull(result.Value);
        Assert.Equal("new", result.Value[MetadataField.Overview].Get<string>());
    }

    [Fact]
    public async Task NfoWriterAndReader_RoundTripCoreFieldsAndProviderIds()
    {
        using var directory = new TemporaryDirectory("nfo-roundtrip");
        var target = Path.Combine(directory.Path, "movie.nfo");
        var document = new MetadataDocument(
            MetadataMediaKind.Movie,
            new MetadataSource(MetadataSourceKind.User, "user"),
            new Dictionary<MetadataField, MetadataValue>
            {
                [MetadataField.Name] = MetadataValue.Provided("Example"),
                [MetadataField.Overview] = MetadataValue.Provided("Overview"),
                [MetadataField.Artist] = MetadataValue.Provided("Artist"),
                [MetadataField.Album] = MetadataValue.Provided("Album"),
                [MetadataField.Genres] = MetadataValue.Provided(new[] { "Drama", "Mystery" })
            },
            new Dictionary<string, string> { ["tmdb"] = "42" });

        await new NfoMetadataWriter().WriteAsync(target, document, new NfoWriteOptions(Enabled: true));
        var result = await new NfoMetadataProvider().ReadAsync(new MetadataLookup(
            Guid.NewGuid(),
            MetadataMediaKind.Movie,
            "Example",
            Path: Path.Combine(directory.Path, "Example.mkv")));

        Assert.NotNull(result.Value);
        Assert.Equal("Example", result.Value[MetadataField.Name].Get<string>());
        Assert.Equal("Artist", result.Value[MetadataField.Artist].Get<string>());
        Assert.Equal("Album", result.Value[MetadataField.Album].Get<string>());
        Assert.Equal("42", result.Value.ExternalIds["tmdb"]);
        Assert.Equal(["Drama", "Mystery"], result.Value[MetadataField.Genres].Get<IReadOnlyCollection<string>>());
    }

    [Fact]
    public async Task NfoReader_ProhibitsDocumentTypeDefinitions()
    {
        using var directory = new TemporaryDirectory("nfo-dtd");
        var target = Path.Combine(directory.Path, "movie.nfo");
        await File.WriteAllTextAsync(target, "<!DOCTYPE movie [<!ENTITY xxe SYSTEM 'file:///etc/passwd'>]><movie><title>&xxe;</title></movie>");
        var provider = new NfoMetadataProvider();

        await Assert.ThrowsAsync<XmlException>(async () => await provider.ReadAsync(new MetadataLookup(
            Guid.NewGuid(),
            MetadataMediaKind.Movie,
            "Example",
            Path: Path.Combine(directory.Path, "Example.mkv"))));
    }

    [Fact]
    public async Task NfoReader_ExposesLocalAndRemoteArtworkWithNfoPriority()
    {
        using var directory = new TemporaryDirectory("nfo-artwork");
        var localPoster = Path.Combine(directory.Path, "poster.jpg");
        await File.WriteAllBytesAsync(localPoster, [0xFF, 0xD8, 0xFF, 0x00]);
        await File.WriteAllTextAsync(
            Path.Combine(directory.Path, "movie.nfo"),
            "<movie><thumb aspect='poster'>poster.jpg</thumb>" +
            "<fanart><thumb>https://images.example.test/backdrop.jpg</thumb></fanart></movie>");

        var result = await new NfoMetadataProvider().ReadAsync(new MetadataLookup(
            Guid.NewGuid(),
            MetadataMediaKind.Movie,
            "Example",
            Path: Path.Combine(directory.Path, "Example.mkv")));

        Assert.NotNull(result.Value);
        var poster = result.Value[MetadataField.PrimaryImage].Get<MetadataImageCandidate>();
        Assert.NotNull(poster);
        Assert.True(poster.IsLocal);
        Assert.Equal(Path.GetFullPath(localPoster), poster.Uri.LocalPath);
        var backdrops = result.Value[MetadataField.BackdropImages]
            .Get<IReadOnlyCollection<MetadataImageCandidate>>();
        var backdrop = Assert.Single(backdrops!);
        Assert.Equal("https://images.example.test/backdrop.jpg", backdrop.Uri.AbsoluteUri);
    }

    [Fact]
    public async Task LocalImageDiscovery_ReturnsKnownNamesOnly()
    {
        using var directory = new TemporaryDirectory("local-images");
        await File.WriteAllBytesAsync(Path.Combine(directory.Path, "poster.jpg"), [1, 2, 3]);
        await File.WriteAllBytesAsync(Path.Combine(directory.Path, "random.jpg"), [1, 2, 3]);

        var result = await new LocalImageDiscovery().DiscoverAsync(new MetadataLookup(
            Guid.NewGuid(),
            MetadataMediaKind.Movie,
            "Example",
            Path: Path.Combine(directory.Path, "Example.mkv")));

        var image = Assert.Single(result);
        Assert.Equal(MetadataImageType.Primary, image.Type);
        Assert.True(image.IsLocal);
        Assert.EndsWith("poster.jpg", image.Uri.LocalPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NfoReader_MissingSidecar_ReturnsNoValue()
    {
        using var directory = new TemporaryDirectory("nfo-missing");

        var result = await new NfoMetadataProvider().ReadAsync(new MetadataLookup(
            Guid.NewGuid(),
            MetadataMediaKind.Movie,
            "Example",
            Path: Path.Combine(directory.Path, "Example.mkv")));

        Assert.False(result.HasValue);
        Assert.Null(result.Value);
    }

    [Fact]
    public void NfoPathResolver_MoviePrefersMovieSidecarThenFileSidecar()
    {
        using var directory = new TemporaryDirectory("nfo-paths");
        var mediaPath = Path.Combine(directory.Path, "Example.mkv");

        var candidates = NfoPathResolver.GetCandidates(mediaPath, MetadataMediaKind.Movie);

        Assert.Equal(
            [Path.Combine(directory.Path, "movie.nfo"), Path.Combine(directory.Path, "Example.nfo")],
            candidates);
    }

    [Fact]
    public async Task NfoWriter_Disabled_DoesNotCreateFile()
    {
        using var directory = new TemporaryDirectory("nfo-disabled");
        var target = Path.Combine(directory.Path, "movie.nfo");
        var document = new MetadataDocument(
            MetadataMediaKind.Movie,
            new MetadataSource(MetadataSourceKind.User, "user"));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new NfoMetadataWriter().WriteAsync(target, document, new NfoWriteOptions()));

        Assert.False(File.Exists(target));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    [Fact]
    public async Task NfoWriter_ReplacingExistingFile_CreatesBackup()
    {
        using var directory = new TemporaryDirectory("nfo-backup");
        var target = Path.Combine(directory.Path, "movie.nfo");
        await File.WriteAllTextAsync(target, "<movie><title>Old</title></movie>");
        var document = new MetadataDocument(
            MetadataMediaKind.Movie,
            new MetadataSource(MetadataSourceKind.User, "user"),
            new Dictionary<MetadataField, MetadataValue>
            {
                [MetadataField.Name] = MetadataValue.Provided("New")
            });

        await new NfoMetadataWriter().WriteAsync(
            target,
            document,
            new NfoWriteOptions(Enabled: true, CreateBackup: true));

        Assert.Contains("<title>New</title>", await File.ReadAllTextAsync(target), StringComparison.Ordinal);
        Assert.Contains("<title>Old</title>", await File.ReadAllTextAsync(target + ".bak"), StringComparison.Ordinal);
        Assert.DoesNotContain(
            Directory.EnumerateFiles(directory.Path),
            path => Path.GetFileName(path).EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
    }
}
