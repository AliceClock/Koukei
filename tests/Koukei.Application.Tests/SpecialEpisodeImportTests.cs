using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Application.Workspaces;

namespace Koukei.Application.Tests;

public sealed class SpecialEpisodeImportTests
{
    [Theory]
    [InlineData("Show [12.5].mkv", "12.5", 1, null, "special", 12)]
    [InlineData("Show [OVA02].mkv", "OVA02", 0, 2, "ova", null)]
    [InlineData("Show S01E00.mkv", null, 1, 0, null, null)]
    public void Prefill_and_draft_preserve_special_episode_fields(string name, string? label, int season,
        int? episode, string? type, int? after)
    {
        var group = Group(name);
        MediaImportLocalPrefill.Apply(group, group.Files[0]);
        var restored = MediaImportGroupDraft.Capture(group).Restore();
        Assert.Equal("Show", restored.CollectionName);
        Assert.Equal(label, restored.EpisodeNumberText); Assert.Equal(type, restored.EpisodeType);
        Assert.Equal(season, restored.ParentIndexNumber); Assert.Equal(episode, restored.IndexNumber);
        Assert.Equal(after, restored.AirsAfterEpisodeNumber);
        Assert.Equal(after is null ? null : season, restored.AirsAfterSeasonNumber);
        if (label is not null) Assert.Contains(label, restored.ReviewDescription);
    }

    [Fact]
    public void Fractional_episodes_are_distinct_from_regular_episodes_and_from_each_other()
    {
        var groups = new[] { Group("Show S01E12.mkv"), Group("Show S01E12.5.mkv"), Group("Show S01E12.75.mkv") };
        Assert.Empty(new MediaImportGroupingAdvisor().Suggest(groups));
        var same = new[] { Group("Show S01E12.5.1080p.mkv"), Group("Show S01E12.5.720p.mkv") };
        Assert.Single(new MediaImportGroupingAdvisor().Suggest(same));
    }

    [Fact]
    public void Explicit_special_number_edits_survive_per_file_restore()
    {
        var group = Group("Show [12.5].mkv");
        MediaImportLocalPrefill.Apply(group, group.Files[0]);
        group.EpisodeNumberText = "SP1"; group.EditedFields.Add("EpisodeNumberText");
        group.AirsAfterEpisodeNumber = 7; group.EditedFields.Add("AirsAfterEpisodeNumber");
        MediaImportLocalPrefill.CaptureUserValues(group);
        var split = Group("Show [12.5].mkv");
        MediaImportLocalPrefill.RestoreUserValues(split, group.Files[0].UserValues);
        MediaImportLocalPrefill.Apply(split, split.Files[0]);
        Assert.Equal("SP1", split.EpisodeNumberText); Assert.Equal(7, split.AirsAfterEpisodeNumber);
    }

    [Fact]
    public void Nfo_fractional_label_prevents_filename_integer_fallback()
    {
        var group = Group("Show S01E12.mkv");
        group.Files[0].LocalMetadata!.Item = Koukei.Metadata.Local.ImportLocalMetadataReader.Parse(
            new Dictionary<string, string> { ["episode"] = "12.5", ["season"] = "1" }, "nfo");
        MediaImportLocalPrefill.Apply(group, group.Files[0]);
        Assert.Equal("12.5", group.EpisodeNumberText); Assert.Null(group.IndexNumber);
    }

    [Fact]
    public void Explicit_nfo_ordering_does_not_mix_with_filename_fractional_ordering()
    {
        var group = Group("Show S01E12.5.mkv");
        group.Files[0].LocalMetadata!.Item = Koukei.Metadata.Local.ImportLocalMetadataReader.Parse(
            new Dictionary<string, string> { ["airsbefore_season"] = "2", ["airsbefore_episode"] = "1" }, "nfo");
        MediaImportLocalPrefill.Apply(group, group.Files[0]);
        Assert.Equal(2, group.AirsBeforeSeasonNumber); Assert.Equal(1, group.AirsBeforeEpisodeNumber);
        Assert.Null(group.AirsAfterSeasonNumber); Assert.Null(group.AirsAfterEpisodeNumber);
    }

    [Fact]
    public void Organization_suggestions_do_not_truncate_a_fractional_number_to_a_regular_episode()
    {
        var computation = Assert.Single(new MediaOrganizationSuggestionEngine().Compute(
            [new() { ItemId = Guid.NewGuid(), Name = "Show S01E12.5", Path = @"C:\shows\Show S01E12.5.mkv",
                Category = MediaLibraryCategory.OtherVideo }], []));
        Assert.DoesNotContain(computation.Suggestions, suggestion => suggestion.IndexNumber == 12);
    }

    private static MediaImportGroupViewModel Group(string name)
    {
        var file = new MediaImportFileViewModel(Path.Combine(Path.GetTempPath(), name))
        { LocalMetadata = new(), DetectedKind = MediaLibraryItemKind.Video };
        var version = new MediaImportVersionViewModel(); version.Files.Add(file);
        var group = new MediaImportGroupViewModel { Category = MediaLibraryCategory.TvEpisode, DetectedKind = MediaLibraryItemKind.Video };
        group.AttachVersion(version); return group;
    }
}
