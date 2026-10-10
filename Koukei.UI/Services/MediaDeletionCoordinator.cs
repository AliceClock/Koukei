using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Services;

/// <summary>One confirmation and completion flow for all record and membership deletions.</summary>
internal static class MediaDeletionCoordinator
{
    public static async Task<MediaDeletionResult?> ConfirmAndDeleteAsync(XamlRoot xamlRoot,
        MediaDeletionRequest request, CancellationToken cancellationToken = default, string? automationId = null)
    {
        var services = App.Services ?? throw new InvalidOperationException("Application services are unavailable.");
        using var scope = services.CreateScope();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        var preview = await lifecycle.PreviewDeleteAsync(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var resources = new ResourceLoader();
        var key = request.Operation switch
        {
            MediaDeletionOperation.LibraryRecords => "Lifecycle_DeleteMediaDescription",
            MediaDeletionOperation.CollectionStructure => "Lifecycle_DeleteStructureDescription",
            MediaDeletionOperation.Playlists => "Lifecycle_DeletePlaylistDescription",
            _ => "Lifecycle_RemoveMembershipDescription"
        };
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = resources.GetString("Lifecycle_DeleteTitle"),
            Content = new TextBlock
            {
                Text = string.Format(CultureInfo.CurrentCulture, resources.GetString(key),
                    preview.MediaCount, preview.CollectionCount, preview.PlaylistCount,
                    preview.MembershipCount, preview.PreservedMediaCount, preview.FileCount),
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = resources.GetString("LibraryPage_DeleteDialog_DeleteButton"),
            CloseButtonText = resources.GetString("MediaCollection_CancelAction"),
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(dialog, automationId ?? "MediaDeletionConfirmation");
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var result = await lifecycle.DeleteAsync(request, preview.Token, cancellationToken);
            var playback = services.GetService<PlaybackCoordinator>();
            foreach (var id in result.DeletedMediaIds) playback?.DetachQueueItemFromLibrary(id);
            return result;
        }
        catch (MediaDeletionChangedException ex)
        {
            throw new InvalidOperationException(resources.GetString("Lifecycle_DeletionChanged"), ex);
        }
    }
}
