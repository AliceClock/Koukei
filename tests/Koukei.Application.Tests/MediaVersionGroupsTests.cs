using Koukei.Application.Models;

namespace Koukei.Application.Tests;

public sealed class MediaVersionGroupsTests
{
    [Fact]
    public void Default_selection_includes_only_parts_of_the_explicit_version()
    {
        var defaultVersion = Guid.NewGuid();
        var first = File(defaultVersion, "Same", 0);
        var second = File(defaultVersion, "Same", 1);
        var unrelated = File(Guid.NewGuid(), "Same", 0);
        var selected = MediaVersionGroups.DefaultFiles([unrelated, second, first], second.Id);
        Assert.Equal(new[] { first.Id, second.Id }, selected.Select(file => file.Id));
    }

    [Fact]
    public void Equal_labels_never_merge_distinct_versions_or_unassigned_files()
    {
        var files = new[]
        {
            File(Guid.NewGuid(), "Same", 0), File(Guid.NewGuid(), "Same", 1),
            File(null, "Same", 0), File(null, "Same", 1)
        };
        Assert.Equal(4, MediaVersionGroups.FromFiles(files).Count);
    }

    [Fact]
    public void Explicit_identity_groups_parts_in_stable_order_even_with_different_labels()
    {
        var version = Guid.NewGuid();
        var first = File(version, "Before rename", 0);
        var second = File(version, "After rename", 1);
        var group = Assert.Single(MediaVersionGroups.FromFiles([second, first]));
        Assert.Equal(new[] { first.Id, second.Id }, group.Select(file => file.Id));
    }

    private static MediaFileSummary File(Guid? version, string label, int part) => new()
    {
        Id = Guid.NewGuid(), VersionId = version, VersionPartId = Guid.NewGuid(),
        VersionLabel = label, EditionName = "Edition", PartIndex = part
    };
}
