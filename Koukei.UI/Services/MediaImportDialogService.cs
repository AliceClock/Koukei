using System;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.UI.Navigation;

namespace Koukei.UI.Services;

/// <summary>
/// Entry point for the single modeless import workspace. The caller token only
/// controls launch; the user-owned workspace controls its own operation lifetime.
/// </summary>
public sealed class MediaImportDialogService
{
    private readonly MediaImportCompletionHandler _completionHandler = new();

    public Task<DirectMediaImportResult> OpenAsync(
        Microsoft.UI.Xaml.XamlRoot xamlRoot,
        MediaLibraryItemKind family = MediaLibraryItemKind.Unknown,
        MediaLibraryCategory? defaultCategory = null,
        Guid? playlistId = null,
        CancellationToken cancellationToken = default) =>
        OpenWorkspaceAsync(xamlRoot, MediaImportWindowStartMode.None,
            family, defaultCategory, playlistId, null, cancellationToken);

    public Task<DirectMediaImportResult> ImportFilesAsync(
        Microsoft.UI.Xaml.XamlRoot xamlRoot,
        MediaLibraryItemKind family = MediaLibraryItemKind.Unknown,
        MediaLibraryCategory? defaultCategory = null,
        Guid? playlistId = null,
        CancellationToken cancellationToken = default) =>
        OpenWorkspaceAsync(xamlRoot, MediaImportWindowStartMode.Files,
            family, defaultCategory, playlistId, null, cancellationToken);

    public Task<DirectMediaImportResult> ImportFolderAsync(
        Microsoft.UI.Xaml.XamlRoot xamlRoot,
        MediaLibraryItemKind family = MediaLibraryItemKind.Unknown,
        MediaLibraryCategory? defaultCategory = null,
        Guid? playlistId = null,
        CancellationToken cancellationToken = default) =>
        OpenWorkspaceAsync(xamlRoot, MediaImportWindowStartMode.Folder,
            family, defaultCategory, playlistId, null, cancellationToken);

    public Task<DirectMediaImportResult> OpenRelatedVideoAsync(
        Microsoft.UI.Xaml.XamlRoot xamlRoot,
        Guid ownerItemId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        if (ownerItemId == Guid.Empty) throw new ArgumentException("A related-video owner is required.", nameof(ownerItemId));
        return OpenWorkspaceAsync(xamlRoot, MediaImportWindowStartMode.None,
            MediaLibraryItemKind.Video, MediaLibraryCategory.OtherVideo,
            null, ownerItemId, cancellationToken);
    }

    public Task<DirectMediaImportResult> ScanFolderAsync(
        Microsoft.UI.Xaml.XamlRoot xamlRoot, string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        return _completionHandler.HandleAsync(MediaImportWindow.ShowFolderScanAsync(path), itemIds =>
            MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute(itemIds: itemIds)));
    }

    private Task<DirectMediaImportResult> OpenWorkspaceAsync(
        Microsoft.UI.Xaml.XamlRoot xamlRoot,
        MediaImportWindowStartMode startMode,
        MediaLibraryItemKind family,
        MediaLibraryCategory? defaultCategory,
        Guid? playlistId,
        Guid? relatedOwnerItemId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        cancellationToken.ThrowIfCancellationRequested();
        var completion = MediaImportWindow.ShowAsync(
            startMode, family, defaultCategory, playlistId, relatedOwnerItemId);

        // All entry points share the same completion, including repeated activations.
        return _completionHandler.HandleAsync(completion, itemIds =>
            MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute(
                family: family is MediaLibraryItemKind.Audio or MediaLibraryItemKind.Video ? family : null,
                itemIds: itemIds)));
    }
}
