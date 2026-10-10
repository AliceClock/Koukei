using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class MediaCollectionSelectionUiContractTests
{
    [Fact]
    public void Album_tracks_expose_both_single_and_batch_library_removal_without_losing_details()
    {
        var document = XDocument.Load(Path.Combine(RepositoryPaths.UiProjectDirectory,
            "Pages", "MediaCollectionDetailPage.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var template = document.Descendants().Single(element => (string?)element.Attribute(x + "Key") == "AlbumTrackTemplate");
        var more = template.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "AlbumTrackMore");
        Assert.Contains(more.Descendants(), element => (string?)element.Attribute("Click") == "MemberDetailsButton_Click");
        Assert.Contains(more.Descendants(), element => (string?)element.Attribute("Click") == "DeleteTrackMenuFlyoutItem_Click");
        Assert.Contains(document.Descendants(), element =>
            (string?)element.Attribute("Click") == "DeleteSelectedTracksButton_Click" &&
            (string?)element.Attribute("AutomationProperties.AutomationId") == "AlbumRemoveSelectedTracks");
    }

    [Fact]
    public void Media_library_exposes_one_organization_action_for_single_and_batch_selection()
    {
        var document = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml"));

        var organizationCommands = document
            .Descendants()
            .Where(element => element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "Click" &&
                attribute.Value is "OrganizeMediaMenuFlyoutItem_Click" or
                    "OrganizeSelectedMediaButton_Click"))
            .ToArray();

        Assert.Equal(3, organizationCommands.Length);
        Assert.Contains(organizationCommands, element =>
            element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "AutomationProperties.AutomationId" &&
                attribute.Value == "MediaOrganizationSelectionCommand"));
        Assert.DoesNotContain(document.Descendants().Attributes(), attribute =>
            attribute.Name.LocalName == "Click" &&
            attribute.Value is "ManageCollectionMenuFlyoutItem_Click" or
                "ManageSelectedCollectionButton_Click" or
                "ChangeCategoryMenuFlyoutItem_Click");
    }

    [Fact]
    public void Collection_picker_supports_existing_new_remove_and_tv_seasons()
    {
        var document = XDocument.Load(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Dialogs",
            "MediaCollectionPickerDialog.xaml"));
        var automationIds = document.Root!
            .DescendantsAndSelf()
            .Attributes()
            .Where(attribute =>
                attribute.Name.LocalName == "AutomationProperties.AutomationId")
            .Select(attribute => attribute.Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("MediaCollectionPickerDialog", automationIds);
        Assert.Contains("MediaCollectionPickerAction", automationIds);
        Assert.Contains("MediaCollectionPickerCollection", automationIds);
        Assert.Contains("MediaCollectionPickerSeries", automationIds);
        Assert.Contains("MediaCollectionPickerSeason", automationIds);
        Assert.Contains("MediaCollectionPickerNewSeasonName", automationIds);
        Assert.Contains("MediaCollectionPickerNewSeasonNumber", automationIds);

        var source = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Dialogs",
            "MediaCollectionPickerDialog.xaml.cs"));
        Assert.Contains(
            "MediaCollectionPickerChoiceKind.CreateNew",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "RemoveFromCollection: true",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "MediaCollectionKind.TvSeason",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "ParentCollectionId == seriesId",
            source,
            StringComparison.Ordinal);
        Assert.Contains("_preferredCollectionId", source, StringComparison.Ordinal);
        Assert.Contains("_preferredSeasonId", source, StringComparison.Ordinal);
        Assert.Contains("RemoveRadioButton.Visibility = _canRemove", source, StringComparison.Ordinal);
        Assert.Contains(
            "choiceList.First(choice => choice.ChoiceKind == fallbackKind)",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "SeasonPicker.SelectedItem = null",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain("choiceList[0]", source, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Task.WhenAll(seriesTask, seasonsTask)",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Collection_selection_dispatches_every_supported_kind_atomically()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryPaths.UiProjectDirectory,
            "Pages",
            "MediaLibraryPage.xaml.cs"));

        Assert.Contains(
            "lifecycle.AssignCollectionAsync",
            source,
            StringComparison.Ordinal);
        foreach (var kind in new[]
        {
            "MediaCollectionKind.MusicAlbum",
            "MediaCollectionKind.AudioBookSeries",
            "MediaCollectionKind.Radio",
            "MediaCollectionKind.MovieSeries",
            "MediaCollectionKind.TvSeries"
        })
        {
            Assert.Contains(kind, source, StringComparison.Ordinal);
        }

        Assert.Contains(
            "TryGetCompatibleCollectionCategory",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "item.CollectionId",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "item.SeasonId",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryPage_ManageCollectionMixedSelection",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "RefreshAfterLibraryMutationAsync",
            source,
            StringComparison.Ordinal);
    }

}
