using Koukei.Metadata.Matching;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Tests;

public sealed class MetadataMatchingTests
{
    [Fact]
    public void ExactExternalId_IsCertainEvenWhenTitleDiffers()
    {
        var request = new MetadataSearchRequest(
            MetadataMediaKind.Movie,
            "A title",
            ExternalIds: new Dictionary<string, string> { ["tmdb"] = "42" });
        var candidate = new MetadataCandidate("tmdb", "42", MetadataMediaKind.Movie, "Different title");

        var result = Assert.Single(new MetadataCandidateScorer().Rank(request, [candidate]));

        Assert.Equal(1, result.Score);
        Assert.Equal(MetadataMatchClassification.ExactIdentifier, result.Classification);
    }

    [Fact]
    public void KindMismatch_IsRejected()
    {
        var request = new MetadataSearchRequest(MetadataMediaKind.Movie, "Shared title");
        var candidate = new MetadataCandidate("tmdb", "42", MetadataMediaKind.TvSeries, "Shared title");

        Assert.Empty(new MetadataCandidateScorer().Rank(request, [candidate]));
    }

    [Fact]
    public void SimilarTopCandidates_AreMarkedAmbiguous()
    {
        var request = new MetadataSearchRequest(MetadataMediaKind.Movie, "The Example", 2024);
        var candidates = new[]
        {
            new MetadataCandidate("tmdb", "1", MetadataMediaKind.Movie, "The Example", Year: 2024),
            new MetadataCandidate("tmdb", "2", MetadataMediaKind.Movie, "The Example", Year: 2024)
        };

        var result = new MetadataCandidateScorer().Rank(request, candidates);

        Assert.Equal(MetadataMatchClassification.Ambiguous, result[0].Classification);
        Assert.Equal(0, result[0].GapToNext);
    }

    [Fact]
    public void Normalizer_KeepsBestCandidateTrimsValuesClampsScoreAndRejectsInsecureImages()
    {
        var candidate = new MetadataCandidate(
            " tmdb ",
            " 1 ",
            MetadataMediaKind.Movie,
            " First ",
            OriginalTitle: " ",
            Overview: " Plot ",
            ImageUri: new Uri("http://example.test/a.jpg"),
            ExternalIds: new Dictionary<string, string>
            {
                [" imdb "] = " tt1 ",
                ["empty"] = " "
            },
            ProviderScore: 4);

        var result = Assert.Single(MetadataCandidateNormalizer.NormalizeAndDeduplicate([
            new MetadataCandidate("TMDB", "1", MetadataMediaKind.Movie, "Lower score", ProviderScore: 0.2), candidate]));

        Assert.Equal("tmdb", result.ProviderKey);
        Assert.Equal("1", result.ProviderItemId);
        Assert.Equal("First", result.Title);
        Assert.Null(result.OriginalTitle);
        Assert.Equal("Plot", result.Overview);
        Assert.Null(result.ImageUri);
        Assert.Equal(1, result.ProviderScore);
        Assert.Equal("tt1", result.ExternalIds!["imdb"]);
        Assert.False(result.ExternalIds.ContainsKey("empty"));
    }

    [Theory]
    [InlineData("Amélie", "amelie")]
    [InlineData("  Spider-Man: No Way Home ", "spider man no way home")]
    [InlineData(null, "")]
    public void TextNormalizer_NormalizesDiacriticsPunctuationAndWhitespace(string? value, string expected)
    {
        Assert.Equal(expected, MetadataTextNormalizer.Normalize(value));
    }

    [Fact]
    public void ExactTitleYearAndProviderRank_IsHighConfidenceWhenCandidateLeads()
    {
        var request = new MetadataSearchRequest(MetadataMediaKind.Movie, "Example", 2024);
        var candidates = new[]
        {
            new MetadataCandidate("tmdb", "1", MetadataMediaKind.Movie, "Example", Year: 2024, ProviderScore: 1),
            new MetadataCandidate("tmdb", "2", MetadataMediaKind.Movie, "Other", Year: 1980)
        };

        var result = new MetadataCandidateScorer().Rank(request, candidates);

        Assert.Equal(MetadataMatchClassification.HighConfidence, result[0].Classification);
        Assert.True(result[0].GapToNext >= 0.10);
    }
}
