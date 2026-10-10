using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Pages;

/// <summary>
/// The version card's commands in the 文件 section: merge other media in as versions of the open item, or split
/// one version off into a media item of its own. Only library records change; files are never touched.
/// </summary>
public sealed partial class MediaOrganizationPage
{
    private async void ManagementMergeVersions_Click(object sender, RoutedEventArgs e)
    {
        if (_metadataEditor is null || Services is null || XamlRoot is null || ManagementWriteBusy) return;
        var targetId = _metadataEditor.ItemId;
        var current = _itemCache.GetValueOrDefault(targetId)?.Source;
        var picked = (await PickMediaAsync(Text("Management_MergeVersionsTitle", "Merge as versions of this media"),
                current?.Family ?? MediaLibraryItemKind.Unknown, multiple: true, Text("Management_MergeVersionsConfirm", "Merge")))
            .Where(item => item.ItemId != targetId && (current is null || item.Category == current.Category))
            .ToArray();
        if (picked.Length == 0) return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = string.Format(CultureInfo.CurrentCulture, Text("Management_MergeVersionsAskFormat", "Merge {0} items as versions?"), picked.Length),
            Content = new TextBlock
            {
                Text = Text("Management_MergeVersionsDescription",
                    "Their files become versions of this media and their own records are removed, including their information and images. The files themselves are not changed."),
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = Text("Management_MergeVersionsConfirm", "Merge"),
            CloseButtonText = Text("Metadata_Common_Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        SetBusy(true);
        var merged = 0;
        try
        {
            foreach (var source in picked)
            {
                using var scope = Services.CreateScope();
                var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
                var target = await library.GetDetailAsync(targetId) ?? throw new InvalidOperationException(Text("Management_ItemMissing", "This media item no longer exists."));
                if (await library.GetDetailAsync(source.ItemId) is not { } detail) continue;
                await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().MergeVersionsAsync(targetId, target.Revision, detail.Id, detail.Revision);
                // The emptied item has no files left; only its record is removed.
                var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
                var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [detail.Id] };
                var preview = await lifecycle.PreviewDeleteAsync(request);
                await lifecycle.DeleteAsync(request, preview.Token);
                merged++;
            }
            ShowMediaNotice(ManagementFilesNotice,
                string.Format(CultureInfo.CurrentCulture, Text("Management_MergedVersionsFormat", "Merged {0} items as versions"), merged),
                Text("Management_MergedVersionsDetail", "Choose the default version above if needed."), undo: null);
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_VersionsFailed", "The versions were not changed"), error.Message, InfoBarSeverity.Error);
        }
        finally
        {
            SetBusy(false);
            await ReloadAfterVersionChangeAsync();
        }
    }

    private async Task SplitVersionAsync(MediaFileSummary file)
    {
        if (_metadataEditor is null || Services is null || ManagementWriteBusy || file.VersionId is not { } versionId) return;
        var itemId = _metadataEditor.ItemId;
        SetBusy(true);
        try
        {
            using var scope = Services.CreateScope();
            var detail = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(itemId)
                ?? throw new InvalidOperationException(Text("Management_ItemMissing", "This media item no longer exists."));
            var splitId = await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().SplitVersionAsync(itemId, versionId, detail.Revision);
            ShowMediaNotice(ManagementFilesNotice, Text("Management_SplitVersionDone", "Split into separate media"), FileNameOf(file), async () =>
            {
                // Undo merges it back and removes the item the split created.
                using var undo = Services.CreateScope();
                var library = undo.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
                var owner = await library.GetDetailAsync(itemId) ?? throw new InvalidOperationException(Text("Management_ItemMissing", "This media item no longer exists."));
                var split = await library.GetDetailAsync(splitId) ?? throw new InvalidOperationException(Text("Management_ItemMissing", "This media item no longer exists."));
                await undo.ServiceProvider.GetRequiredService<IMediaFileBus>().MergeVersionsAsync(itemId, owner.Revision, splitId, split.Revision);
                var lifecycle = undo.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
                var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [splitId] };
                await lifecycle.DeleteAsync(request, (await lifecycle.PreviewDeleteAsync(request)).Token);
                await LoadPageAsync(true);
            });
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_VersionsFailed", "The versions were not changed"), error.Message, InfoBarSeverity.Error);
        }
        finally
        {
            SetBusy(false);
            await ReloadAfterVersionChangeAsync();
        }
    }

    /// <summary>Merging and splitting add or remove items, so the list reloads along with the open item.</summary>
    private async Task ReloadAfterVersionChangeAsync()
    {
        // In the preview, the items that will be added follow the files.
        if (Preview is { } preview) await preview.Library.SyncItemsAsync();
        await ReloadAfterMediaChangeAsync();
        await LoadPageAsync(true);
        UpdateManagementUi();
    }
}
