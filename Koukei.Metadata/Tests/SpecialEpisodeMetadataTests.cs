using Koukei.Metadata.Local;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Tests;

public sealed class SpecialEpisodeMetadataTests
{
    [Theory]
    [InlineData("Show S00E01.mkv", 0, 1, null, "special", null)]
    [InlineData("Show S01E00.mkv", 1, 0, null, null, null)]
    [InlineData("Show S01E12.720p.mkv", 1, 12, null, null, null)]
    [InlineData("Show S01E12.1080p.mkv", 1, 12, null, null, null)]
    [InlineData("Show [SP01].mkv", 0, 1, "SP01", "special", null)]
    [InlineData("Show OVA 02.mkv", 0, 2, "OVA02", "ova", null)]
    [InlineData("Show [OAD].mkv", 0, null, "OAD", "oad", null)]
    [InlineData("Show [12.5].mkv", 1, null, "12.5", "special", 12)]
    [InlineData("Show S02E12.5.mkv", 2, null, "12.5", "special", 12)]
    [InlineData("Show [01A].mkv", 1, null, "01A", "special", 1)]
    public void Filename_parser_keeps_provider_number_separate_from_display_label(string path, int season,
        int? episode, string? label, string? type, int? anchor)
    {
        var parsed = Assert.IsType<ParsedEpisodeNumber>(EpisodeNumberParser.ParseFileName(path));
        Assert.Equal("Show", parsed.SeriesName); Assert.Equal(season, parsed.Season);
        Assert.Equal(episode, parsed.Episode); Assert.Equal(label, parsed.NumberText);
        Assert.Equal(type, parsed.EpisodeType); Assert.Equal(anchor, parsed.AfterEpisode);
    }

    [Theory]
    [InlineData("Show [2024].mkv")]
    [InlineData("Show [1080p].mkv")]
    [InlineData("Show [720p].mkv")]
    [InlineData("Show [x265].mkv")]
    public void Filename_parser_ignores_years_codecs_and_resolution(string path) =>
        Assert.Null(EpisodeNumberParser.ParseFileName(path));

    [Fact]
    public async Task Nfo_round_trip_keeps_canonical_numbers_labels_types_and_ordering()
    {
        using var directory = new TemporaryDirectory("episode-numbering");
        var path = Path.Combine(directory.Path, "special.nfo");
        var document = new MetadataDocument(MetadataMediaKind.TvEpisode,
            new(MetadataSourceKind.User, "user"), new Dictionary<MetadataField, MetadataValue>
            {
                [MetadataField.Name] = MetadataValue.Provided("Recap"),
                [MetadataField.IndexNumber] = MetadataValue.Provided(1),
                [MetadataField.ParentIndexNumber] = MetadataValue.Provided(0),
                [MetadataField.EpisodeNumberText] = MetadataValue.Provided("12.5"),
                [MetadataField.EpisodeType] = MetadataValue.Provided("recap"),
                [MetadataField.AirsAfterSeasonNumber] = MetadataValue.Provided(1),
                [MetadataField.AirsAfterEpisodeNumber] = MetadataValue.Provided(12)
            });
        await new NfoMetadataWriter().WriteAsync(path, document, new(Enabled: true));
        var result = await new NfoMetadataProvider().ReadAsync(new(Guid.NewGuid(), MetadataMediaKind.TvEpisode,
            "Recap", Path: Path.Combine(directory.Path, "special.mkv")));
        Assert.NotNull(result.Value);
        Assert.Equal(1, result.Value[MetadataField.IndexNumber].Get<int>());
        Assert.Equal(0, result.Value[MetadataField.ParentIndexNumber].Get<int>());
        Assert.Equal("12.5", result.Value[MetadataField.EpisodeNumberText].Get<string>());
        Assert.Equal("recap", result.Value[MetadataField.EpisodeType].Get<string>());
        Assert.Equal(1, result.Value[MetadataField.AirsAfterSeasonNumber].Get<int>());
        Assert.Equal(12, result.Value[MetadataField.AirsAfterEpisodeNumber].Get<int>());
    }

    [Fact]
    public async Task Nfo_non_integer_episode_is_preserved_without_fabricating_a_provider_number()
    {
        using var directory = new TemporaryDirectory("fractional-episode");
        await File.WriteAllTextAsync(Path.Combine(directory.Path, "special.nfo"),
            "<episodedetails><season>1</season><episode>12.5</episode></episodedetails>");
        var result = await new NfoMetadataProvider().ReadAsync(new(Guid.NewGuid(), MetadataMediaKind.TvEpisode,
            "Recap", Path: Path.Combine(directory.Path, "special.mkv")));
        Assert.NotNull(result.Value);
        Assert.False(result.Value[MetadataField.IndexNumber].IsProvided);
        Assert.Equal("12.5", result.Value[MetadataField.EpisodeNumberText].Get<string>());
        var prefill = ImportLocalMetadataReader.Parse(new Dictionary<string, string> { ["episode"] = "12.5", ["season"] = "1" }, "nfo");
        Assert.False(prefill.ContainsKey("Episode")); Assert.Equal("12.5", prefill["EpisodeNumberText"].Value);
        Assert.Equal("0", ImportLocalMetadataReader.Parse(new Dictionary<string, string> { ["episode"] = "0" }, "nfo")["Episode"].Value);
    }

    [Fact]
    public async Task Nfo_explicit_empty_anchor_clears_an_existing_value()
    {
        using var directory = new TemporaryDirectory("clear-episode-anchor");
        var path = Path.Combine(directory.Path, "special.nfo");
        await File.WriteAllTextAsync(path, "<episodedetails><airsafter_season>1</airsafter_season><airsafter_episode>12</airsafter_episode><custom>keep</custom></episodedetails>");
        var document = new MetadataDocument(MetadataMediaKind.TvEpisode, new(MetadataSourceKind.User, "user"),
            new Dictionary<MetadataField, MetadataValue>
            {
                [MetadataField.AirsAfterSeasonNumber] = MetadataValue.Empty(),
                [MetadataField.AirsAfterEpisodeNumber] = MetadataValue.Empty()
            });
        await new NfoMetadataWriter().WriteAsync(path, document, new(Enabled: true));
        var result = await new NfoMetadataProvider().ReadAsync(new(Guid.NewGuid(), MetadataMediaKind.TvEpisode,
            "Special", Path: Path.Combine(directory.Path, "special.mkv")));
        Assert.NotNull(result.Value);
        Assert.True(result.Value[MetadataField.AirsAfterSeasonNumber].IsProvided);
        Assert.Null(result.Value[MetadataField.AirsAfterSeasonNumber].Value);
        Assert.True(result.Value[MetadataField.AirsAfterEpisodeNumber].IsProvided);
        Assert.Null(result.Value[MetadataField.AirsAfterEpisodeNumber].Value);
        Assert.Contains("<custom>keep</custom>", await File.ReadAllTextAsync(path));
    }
}
