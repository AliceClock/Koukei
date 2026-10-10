using Koukei.Metadata.Local;

namespace Koukei.Metadata.Tests;

public sealed class ImportLocalMetadataTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "koukei-import-" + Guid.NewGuid());
    private string Media(string name = "track.flac") { Directory.CreateDirectory(directory); return Path.Combine(directory, name); }

    [Fact]
    public async Task Every_category_reads_title_year_and_normalized_tags()
    {
        var result = await ImportLocalMetadataReader.ReadAsync(Media(), new Dictionary<string,string>
        { ["TITLE"] = " Track ", ["DATE"] = "2021-07-09", ["ALBUM_ARTIST"] = "Various Artists", ["TRACKNUMBER"] = "03/12", ["DISC"] = "2/3" });
        foreach (var category in new[] { "Movie", "TvEpisode", "Music", "MusicVideo", "AudioBook",
            "RadioEpisode", "AudioRecording", "VideoRecording", "OtherAudio", "OtherVideo" })
        {
            var fields = result.ForCategory(category);
            Assert.Equal("Track", fields["Title"].Value); Assert.Equal("2021", fields["ProductionYear"].Value);
            Assert.Equal("3", fields["Track"].Value); Assert.Equal("2", fields["Disc"].Value);
            Assert.Equal("Various Artists", fields["AlbumArtist"].Value);
        }
    }

    [Theory]
    [InlineData(" ", "not-a-date", "-1", "3/2")]
    [InlineData("", "2021-99-50", "0", "abc")]
    public async Task Invalid_or_empty_values_do_not_become_defaults(string title, string year, string track, string disc)
    {
        var result = await ImportLocalMetadataReader.ReadAsync(Media(), new Dictionary<string,string>
        { ["title"] = title, ["year"] = year, ["track"] = track, ["disc"] = disc });
        Assert.Empty(result.Item);
    }

    [Fact]
    public async Task File_nfo_overrides_tags_but_album_title_never_overrides_track_title()
    {
        var path = Media();
        await File.WriteAllTextAsync(Path.ChangeExtension(path, ".nfo"), "<song><title>NFO song</title><track>04/12</track></song>");
        await File.WriteAllTextAsync(Path.Combine(directory, "album.nfo"), "<album><title>Album</title><albumartist>Ensemble</albumartist><year>1998</year></album>");
        var result = await ImportLocalMetadataReader.ReadAsync(path, new Dictionary<string,string> { ["title"] = "Tag song", ["year"] = "2001" });
        var fields = result.ForCategory("Music");
        Assert.Equal("NFO song", fields["Title"].Value); Assert.Equal("Album", fields["Album"].Value);
        Assert.Equal("2001", fields["ProductionYear"].Value); Assert.Equal("4", fields["Track"].Value);
        Assert.EndsWith("track.nfo", fields["Title"].Source);
    }

    [Fact]
    public async Task Disc_parent_and_nearest_show_are_bounded_and_keep_child_identity()
    {
        Media(); var disc = Path.Combine(directory, "Disc 2"); Directory.CreateDirectory(disc);
        await File.WriteAllTextAsync(Path.Combine(directory, "album.nfo"), "<album><title>Release</title></album>");
        await File.WriteAllTextAsync(Path.Combine(directory, "tvshow.nfo"), "<tvshow><title>Show</title></tvshow>");
        var result = await ImportLocalMetadataReader.ReadAsync(Path.Combine(disc, "track.flac"), new Dictionary<string,string>());
        Assert.Equal("Release", result.ForCategory("Music")["Album"].Value);
        Assert.False(result.ForCategory("Music").ContainsKey("Title"));
        Assert.Equal("Show", result.ForCategory("TvEpisode")["CollectionName"].Value);
        Assert.Equal(directory, result.AlbumDirectory);
    }

    [Fact]
    public async Task Damaged_or_unsafe_nfo_is_nonblocking_and_never_resolves_entities()
    {
        var path = Media();
        await File.WriteAllTextAsync(Path.ChangeExtension(path, ".nfo"), "<!DOCTYPE song [<!ENTITY x SYSTEM 'file:///secret'>]><song><title>&x;</title></song>");
        var result = await ImportLocalMetadataReader.ReadAsync(path, new Dictionary<string,string> { ["title"] = "Usable" });
        Assert.Single(result.Issues); Assert.Equal("Usable", result.Item["Title"].Value);
    }

    [Fact]
    public async Task Movie_specific_file_wins_then_movie_nfo_then_tags_and_parent_titles_are_not_item_titles()
    {
        var path = Media("film.mkv");
        await File.WriteAllTextAsync(Path.Combine(directory, "movie.nfo"), "<movie><title>Movie NFO</title><set><name>Collection</name></set></movie>");
        var result = await ImportLocalMetadataReader.ReadAsync(path, new Dictionary<string,string> { ["title"] = "Embedded" });
        Assert.Equal("Movie NFO", result.ForCategory("Movie")["Title"].Value);
        Assert.Equal("Collection", result.ForCategory("Movie")["CollectionName"].Value);
        await File.WriteAllTextAsync(Path.ChangeExtension(path, ".nfo"), "<movie><title>File NFO</title></movie>");
        result = await ImportLocalMetadataReader.ReadAsync(path, new Dictionary<string,string> { ["title"] = "Embedded" });
        Assert.Equal("File NFO", result.ForCategory("Movie")["Title"].Value);
        var song = Media("album.flac");
        await File.WriteAllTextAsync(Path.ChangeExtension(song, ".nfo"), "<album><title>Album only</title></album>");
        result = await ImportLocalMetadataReader.ReadAsync(song, new Dictionary<string,string>());
        Assert.False(result.ForCategory("Music").ContainsKey("Title"));
        Assert.Equal("Album only", result.ForCategory("Music")["Album"].Value);
    }

    [Fact]
    public async Task Nearest_parent_and_two_level_boundary_are_respected()
    {
        Media(); var nested = Path.Combine(directory, "one", "two", "three"); Directory.CreateDirectory(nested);
        await File.WriteAllTextAsync(Path.Combine(directory, "tvshow.nfo"), "<tvshow><title>Outside boundary</title></tvshow>");
        var path = Path.Combine(nested, "episode.mkv");
        var result = await ImportLocalMetadataReader.ReadAsync(path, new Dictionary<string,string>());
        Assert.False(result.ForCategory("TvEpisode").ContainsKey("CollectionName"));
        await File.WriteAllTextAsync(Path.Combine(directory, "one", "tvshow.nfo"), "<tvshow><title>Two levels</title></tvshow>");
        await File.WriteAllTextAsync(Path.Combine(directory, "one", "two", "tvshow.nfo"), "<tvshow><title>Nearest</title></tvshow>");
        result = await ImportLocalMetadataReader.ReadAsync(path, new Dictionary<string,string>());
        Assert.Equal("Nearest", result.ForCategory("TvEpisode")["CollectionName"].Value);
    }

    [Theory]
    [InlineData("AudioBook", "series", "media")]
    [InlineData("RadioEpisode", "podcast", "media")]
    [InlineData("AudioBook", "series", "audiobookseries")]
    public async Task Series_parent_accepts_existing_writer_and_keeps_episode_title(string category, string filename, string root)
    {
        var path = Media();
        await File.WriteAllTextAsync(Path.Combine(directory, filename + ".nfo"), $"<{root}><title>Parent title</title><author>Author</author></{root}>");
        var result = await ImportLocalMetadataReader.ReadAsync(path, new Dictionary<string,string> { ["title"] = "Part" });
        var fields = result.ForCategory(category);
        Assert.Equal("Parent title", fields["CollectionName"].Value); Assert.Equal("Part", fields["Title"].Value); Assert.False(fields.ContainsKey("Artist")); // A series author is not a direct credit for its child.
    }

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
