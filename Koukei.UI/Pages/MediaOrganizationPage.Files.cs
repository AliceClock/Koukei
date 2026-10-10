using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Koukei.UI.Pages;

/// <summary>
/// The 图片 and 文件 sections. Unlike information, these changes are written immediately and can be
/// undone from the notice that follows; nothing here deletes a file on disk.
/// </summary>
public sealed partial class MediaOrganizationPage
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif"];
    private static readonly string[] AttachmentExtensions = [".srt", ".ass", ".ssa", ".vtt", ".sub", ".idx", ".sup", ".lrc", ".nfo", ".txt"];
    private string? _managementFilePath;
    private Guid? _managementOwnerFileId;
    private Func<Task>? _mediaUndo;
    private Guid? _mediaNoticeItemId;

    private void PopulateManagementFiles(MediaItemDetail? detail, string? fallbackPath)
    {
        ManagementVersions.Clear();
        ManagementAttachments.Clear();
        // A reload after an image or attachment change keeps its undo notice; opening another item clears it.
        if (detail?.Id != _mediaNoticeItemId)
        {
            ManagementImagesNotice.IsOpen = false;
            ManagementFilesNotice.IsOpen = false;
            _mediaUndo = null;
            _mediaNoticeItemId = null;
        }
        PopulateManagementImages(detail);

        var playable = detail?.Files.Where(file => file.Role == MediaFileRole.Playable).ToArray() ?? [];
        var primary = playable.FirstOrDefault(file => file.IsPreferred || file.Id == detail!.PreferredFileId) ?? playable.FirstOrDefault();
        _managementOwnerFileId = primary?.Id;
        _managementFilePath = primary?.Path ?? (string.IsNullOrWhiteSpace(detail?.Path) ? fallbackPath : detail!.Path);
        ManagementFileNameText.Text = primary is not null ? FileNameOf(primary) : Path.GetFileName(_managementFilePath ?? string.Empty);
        ManagementFilePathText.Text = string.IsNullOrWhiteSpace(_managementFilePath) ? string.Empty : Path.GetDirectoryName(_managementFilePath) ?? _managementFilePath;
        ManagementFileFormatText.Text = primary is not null ? FileDetail(primary) : string.Empty;
        var missing = primary?.Availability == MediaAvailability.Missing;
        ManagementFileStatusText.Text = primary is not null ? AvailabilityName(primary.Availability) : string.Empty;
        ManagementFileStatusGlyph.Glyph = missing ? "" : "";
        ManagementRevealFileButton.Visibility = missing ? Visibility.Collapsed : Visibility.Visible;
        ManagementRevealFileButton.IsEnabled = !string.IsNullOrWhiteSpace(_managementFilePath);

        ManagementDefaultVersionMenu.Items.Clear();
        for (var index = 0; index < playable.Length; index++)
        {
            var file = playable[index];
            var isDefault = file.IsPreferred || file.Id == detail!.PreferredFileId;
            var title = !string.IsNullOrWhiteSpace(file.VersionLabel) ? file.VersionLabel!
                : !string.IsNullOrWhiteSpace(file.EditionName) ? file.EditionName!
                : string.Format(CultureInfo.CurrentCulture, Text("MediaVersionSelector_VersionNumber", "Version {0}"), index + 1);
            // With several versions, each can be split off from its own menu.
            ManagementVersions.Add(new ManagementFileRowViewModel(file, "", title, FileNameOf(file) + Separator + FileDetail(file),
                isDefault ? Text("MediaVersionSelector_Default", "Default") : null, attention: false, 
                moreName: playable.Length > 1 ? string.Format(CultureInfo.CurrentCulture, Text("Management_MoreActionsFormat", "More actions: {0}"), title) : null));
            if (file.VersionId is { } versionId)
            {
                var option = new ToggleMenuFlyoutItem { Text = title, IsChecked = isDefault, Tag = versionId };
                option.Click += ManagementDefaultVersion_Click;
                ManagementDefaultVersionMenu.Items.Add(option);
            }
        }
        // The card is there whenever the item has a file, so other media can be merged in as versions.
        ManagementVersionsCard.Visibility = playable.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ManagementDefaultVersionButton.Visibility = ManagementVersionList.Visibility = playable.Length > 1 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var file in detail?.Files.Where(file => file.Role != MediaFileRole.Playable && file.Role != MediaFileRole.Artwork)
                     .OrderBy(file => file.Role).ThenBy(file => file.FileName) ?? Enumerable.Empty<MediaFileSummary>())
        {
            var isMissing = file.Availability == MediaAvailability.Missing;
            var name = FileNameOf(file);
            ManagementAttachments.Add(new ManagementFileRowViewModel(file, RoleGlyph(file.Role), name, RoleName(file.Role) + Separator + FileDetail(file),
                isMissing ? Text("Management_FileMissing", "File missing") : null, attention: isMissing,
                moreName: string.Format(CultureInfo.CurrentCulture, Text("Management_MoreActionsFormat", "More actions: {0}"), name)));
        }
        var hasAttachments = ManagementAttachments.Count > 0;
        ManagementAttachmentList.Visibility = hasAttachments ? Visibility.Visible : Visibility.Collapsed;
        ManagementAttachmentsEmpty.Visibility = detail is not null && !hasAttachments ? Visibility.Visible : Visibility.Collapsed;
        ManagementAttachmentCountText.Text = hasAttachments
            ? string.Format(CultureInfo.CurrentCulture, Text("Management_AttachmentCountFormat", "{0} · {1} files"), ManagementFileNameText.Text, ManagementAttachments.Count)
            : string.Empty;
        ManagementAddAttachmentButton.IsEnabled = _managementOwnerFileId is not null;
        ManagementAttachmentsCard.AllowDrop = _managementOwnerFileId is not null;
    }

    /* ---- 图片 ---- */

    private IReadOnlyList<MediaArtworkKind> ImageKindsFor(MediaItemDetail detail) => detail.Kind == MediaLibraryItemKind.Video
        ? [MediaArtworkKind.Poster, MediaArtworkKind.Backdrop, MediaArtworkKind.Logo, MediaArtworkKind.Banner, MediaArtworkKind.Thumbnail]
        : [MediaArtworkKind.Poster, MediaArtworkKind.Backdrop];

    private void PopulateManagementImages(MediaItemDetail? detail)
    {
        ManagementImageGallery.Children.Clear();
        ManagementAddImageMenu.Items.Clear();
        if (detail is null)
        {
            ManagementImageCountText.Text = string.Empty;
            return;
        }

        var template = (DataTemplate)Resources["ManagementImageSlotTemplate"];
        var scale = XamlRoot?.RasterizationScale ?? 1;
        var kinds = ImageKindsFor(detail).Union(detail.Artwork.Select(artwork => artwork.Kind)).ToArray();
        var count = 0;
        foreach (var kind in kinds)
        {
            var artwork = detail.Artwork.Where(value => value.Kind == kind && !string.IsNullOrWhiteSpace(value.Path))
                .OrderBy(value => value.Index).FirstOrDefault();
            var width = (double)Microsoft.UI.Xaml.Application.Current.Resources[kind == MediaArtworkKind.Poster
                ? "KoukeiManagementImagePosterWidth" : "KoukeiManagementImageWideWidth"];
            var slot = new ManagementImageSlotViewModel(kind, ArtworkKindName(kind, detail.Kind), artwork?.Path, width,
                artwork is null ? null : CreateArtworkThumbnail(artwork.Path, (int)Math.Ceiling(width * scale)),
                Text("Management_ImageNotSet", "Not set"),
                string.Format(CultureInfo.CurrentCulture, Text("Management_AddImageFormat", "Add {0}"), ArtworkKindName(kind, detail.Kind)),
                Text("Management_ImageActionsFormat", "{0}, {1}, open image actions"));
            if (artwork is not null) count++;
            ManagementImageGallery.Children.Add(new ContentControl { Content = slot, ContentTemplate = template, IsTabStop = false });

            var add = new MenuFlyoutItem { Text = ArtworkKindName(kind, detail.Kind) + "…", Tag = kind, Icon = new FontIcon { Glyph = "" } };
            add.Click += async (_, _) => await ChooseLocalImageAsync(kind);
            ManagementAddImageMenu.Items.Add(add);
        }
        ManagementImageCountText.Text = string.Format(CultureInfo.CurrentCulture, Text("Management_ImageCountFormat", "{0} images"), count);
    }

    private void ManagementSlotImage_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is Image { Source: BitmapImage bitmap, DataContext: ManagementImageSlotViewModel slot } && bitmap.PixelWidth > 0)
            slot.SizeText = string.Format(CultureInfo.CurrentCulture, "{0} × {1}", bitmap.PixelWidth, bitmap.PixelHeight);
    }

    private void ManagementImageSlot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ManagementImageSlotViewModel slot } button) return;
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        AddMenuItem(menu, slot.IsEmpty ? Text("Management_ChooseLocalImage", "Choose a local image…") : Text("Management_ReplaceLocalImage", "Replace with a local image…"),
            "", async () => await ChooseLocalImageAsync(slot.Kind));
        AddMenuItem(menu, Text("Management_FindOnline", "Find online…"), "", async () => await ShowMetadataImagesAsync());
        if (!slot.IsEmpty)
        {
            if (File.Exists(slot.Path)) AddMenuItem(menu, Text("Management_RevealInExplorer", "Show in File Explorer"), "", () => { Reveal(slot.Path!); return Task.CompletedTask; });
            menu.Items.Add(new MenuFlyoutSeparator());
            AddMenuItem(menu, Text("Management_RemoveImage", "Remove"), "", async () => await SetImageAsync(slot.Kind, null));
        }
        menu.ShowAt(button);
    }

    private async Task ChooseLocalImageAsync(MediaArtworkKind kind)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        foreach (var extension in ImageExtensions) picker.FileTypeFilter.Add(extension);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle());
        if (await picker.PickSingleFileAsync() is { } file) await SetImageAsync(kind, file.Path);
    }

    private async Task SetImageAsync(MediaArtworkKind kind, string? path)
    {
        if (_metadataEditor is null || Services is null || ManagementWriteBusy) return;
        var itemId = _metadataEditor.ItemId;
        SetBusy(true);
        try
        {
            using var scope = Services.CreateScope();
            var previous = await scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>().SetItemImageAsync(itemId, kind, path);
            var kindName = ArtworkKindName(kind, _metadataDetail?.Kind ?? MediaLibraryItemKind.Unknown);
            ShowMediaNotice(ManagementImagesNotice,
                string.Format(CultureInfo.CurrentCulture, path is null ? Text("Management_ImageRemovedFormat", "{0} removed") : Text("Management_ImageUpdatedFormat", "{0} updated"), kindName),
                Text("Management_ImageNoticeBody", "The library uses it right away. The file on disk is not deleted."),
                previous == path ? null : async () =>
                {
                    using var undoScope = Services.CreateScope();
                    await undoScope.ServiceProvider.GetRequiredService<IMetadataScraperBus>().SetItemImageAsync(itemId, kind, previous);
                });
            await ReloadAfterMediaChangeAsync();
        }
        catch (Exception error)
        {
            ShowStatus(Text("LibraryPage_MetadataImagesFailedTitle", "Could not update images"), error.Message, InfoBarSeverity.Error);
        }
        finally { SetBusy(false); }
    }

    /* ---- 文件 ---- */

    private void ManagementFileMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ManagementFileRowViewModel row } button) return;
        var file = row.File;
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        if (ManagementVersions.Contains(row))
        {
            AddMenuItem(menu, Text("Management_OpenFile", "Open"), "", () => { Open(file.Path); return Task.CompletedTask; });
            AddMenuItem(menu, Text("Management_RevealInExplorer", "Show in File Explorer"), "", () => { Reveal(file.Path); return Task.CompletedTask; });
            menu.Items.Add(new MenuFlyoutSeparator());
            AddMenuItem(menu, Text("Management_SplitVersion", "Split into separate media"), "", async () => await SplitVersionAsync(file));
            menu.ShowAt(button);
            return;
        }
        if (file.Availability == MediaAvailability.Missing)
        {
            AddMenuItem(menu, Text("Management_Relocate", "Locate…"), "", async () => await RelocateAttachmentAsync(file));
        }
        else
        {
            AddMenuItem(menu, Text("Management_OpenFile", "Open"), "", () => { Open(file.Path); return Task.CompletedTask; });
            AddMenuItem(menu, Text("Management_RevealInExplorer", "Show in File Explorer"), "", () => { Reveal(file.Path); return Task.CompletedTask; });
        }
        var change = new MenuFlyoutSubItem { Text = Text("Management_ChangeType", "Change type"), Icon = new FontIcon { Glyph = "" } };
        foreach (var role in new[] { MediaFileRole.Subtitle, MediaFileRole.Lyrics, MediaFileRole.Metadata, MediaFileRole.Other })
        {
            var option = new ToggleMenuFlyoutItem { Text = RoleName(role), IsChecked = role == file.Role };
            option.Click += async (_, _) => await ChangeAttachmentRoleAsync(file, role);
            change.Items.Add(option);
        }
        menu.Items.Add(change);
        menu.Items.Add(new MenuFlyoutSeparator());
        AddMenuItem(menu, Text("Management_Unlink", "Unlink (keeps the file)"), "", async () => await RemoveAttachmentAsync(file));
        menu.ShowAt(button);
    }

    private async void ManagementAddAttachment_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        foreach (var extension in AttachmentExtensions) picker.FileTypeFilter.Add(extension);
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle());
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0) await AddAttachmentsAsync(files.Select(file => file.Path).ToArray());
    }

    private void ManagementAttachments_DragOver(object sender, DragEventArgs e)
    {
        if (_managementOwnerFileId is null || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        // Handled here, so the add window does not also take the drop as new sources.
        e.Handled = true;
        e.AcceptedOperation = DataPackageOperation.Link;
        e.DragUIOverride.Caption = Text("Management_DropAttachments", "Add as attachments");
    }

    private async void ManagementAttachments_Drop(object sender, DragEventArgs e)
    {
        if (_managementOwnerFileId is null || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var items = await e.DataView.GetStorageItemsAsync();
        var paths = items.OfType<StorageFile>().Select(file => file.Path).ToArray();
        if (paths.Length > 0) await AddAttachmentsAsync(paths);
    }

    private static MediaFileRole RoleForPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".srt" or ".ass" or ".ssa" or ".vtt" or ".sub" or ".idx" or ".sup" => MediaFileRole.Subtitle,
        ".lrc" => MediaFileRole.Lyrics,
        ".nfo" => MediaFileRole.Metadata,
        _ => MediaFileRole.Other
    };

    private Task AddAttachmentsAsync(IReadOnlyList<string> paths) => EditAttachmentsAsync(async (bus, ownerFileId) =>
    {
        foreach (var path in paths)
            await bus.AddAttachmentAsync(await bus.GetAttachmentEditStateAsync(ownerFileId), RoleForPath(path), path);
        return (string.Format(CultureInfo.CurrentCulture, Text("Management_AttachmentsAddedFormat", "{0} attachments added"), paths.Count),
            Text("Management_AttachmentsAddedBody", "New subtitles appear in the subtitle choices during playback."),
            async () =>
            {
                using var scope = Services!.CreateScope();
                var undo = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
                var added = (await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(_metadataEditor!.ItemId))?.Files
                    .Where(file => paths.Contains(file.Path, StringComparer.OrdinalIgnoreCase)) ?? [];
                foreach (var file in added) await undo.RemoveAttachmentAsync(await undo.GetAttachmentEditStateAsync(ownerFileId), file.Id);
            });
    });

    private Task RemoveAttachmentAsync(MediaFileSummary file) => EditAttachmentsAsync(async (bus, ownerFileId) =>
    {
        await bus.RemoveAttachmentAsync(await bus.GetAttachmentEditStateAsync(ownerFileId), file.Id);
        return (string.Format(CultureInfo.CurrentCulture, Text("Management_AttachmentUnlinkedFormat", "{0} unlinked"), FileNameOf(file)),
            Text("Management_AttachmentUnlinkedBody", "The file itself was not deleted."),
            async () =>
            {
                using var scope = Services!.CreateScope();
                var undo = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
                await undo.AddAttachmentAsync(await undo.GetAttachmentEditStateAsync(ownerFileId), file.Role, file.Path);
            });
    });

    private Task ChangeAttachmentRoleAsync(MediaFileSummary file, MediaFileRole role) => role == file.Role ? Task.CompletedTask : EditAttachmentsAsync(async (bus, ownerFileId) =>
    {
        await bus.ChangeAttachmentRoleAsync(await bus.GetAttachmentEditStateAsync(ownerFileId), file.Id, role);
        return (string.Format(CultureInfo.CurrentCulture, Text("Management_AttachmentRoleFormat", "{0} is now used as {1}"), FileNameOf(file), RoleName(role)),
            string.Empty,
            async () =>
            {
                using var scope = Services!.CreateScope();
                var undo = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
                await undo.ChangeAttachmentRoleAsync(await undo.GetAttachmentEditStateAsync(ownerFileId), file.Id, file.Role);
            });
    });

    private async Task RelocateAttachmentAsync(MediaFileSummary file)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        picker.FileTypeFilter.Add(Path.GetExtension(file.Path) is { Length: > 0 } extension ? extension : "*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle());
        if (await picker.PickSingleFileAsync() is not { } picked) return;
        // Relinking replaces the missing file with the located one under the same role.
        await EditAttachmentsAsync(async (bus, ownerFileId) =>
        {
            await bus.RemoveAttachmentAsync(await bus.GetAttachmentEditStateAsync(ownerFileId), file.Id);
            await bus.AddAttachmentAsync(await bus.GetAttachmentEditStateAsync(ownerFileId), file.Role, picked.Path);
            return (string.Format(CultureInfo.CurrentCulture, Text("Management_AttachmentRelocatedFormat", "{0} located"), picked.Name), string.Empty, null);
        });
    }

    private async Task EditAttachmentsAsync(Func<IMediaFileBus, Guid, Task<(string Title, string Body, Func<Task>? Undo)>> edit)
    {
        if (_managementOwnerFileId is not { } ownerFileId || Services is null || ManagementWriteBusy) return;
        SetBusy(true);
        try
        {
            using var scope = Services.CreateScope();
            var (title, body, undo) = await edit(scope.ServiceProvider.GetRequiredService<IMediaFileBus>(), ownerFileId);
            ShowMediaNotice(ManagementFilesNotice, title, body, undo);
            await ReloadAfterMediaChangeAsync();
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_AttachmentsFailed", "Attachments were not changed"), error.Message, InfoBarSeverity.Error);
        }
        finally { SetBusy(false); }
    }

    private async void ManagementDefaultVersion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleMenuFlyoutItem { Tag: Guid versionId } || _metadataEditor is null || Services is null || ManagementWriteBusy) return;
        SetBusy(true);
        try
        {
            using var scope = Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().SetDefaultVersionAsync(_metadataEditor.ItemId, versionId, _metadataEditor.Revision);
            await ReloadAfterMediaChangeAsync();
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_DefaultVersionFailed", "The default version was not changed"), error.Message, InfoBarSeverity.Error);
        }
        finally { SetBusy(false); }
    }

    private void ManagementRevealFile_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_managementFilePath)) Reveal(_managementFilePath);
    }

    /* ---- 撤销 ---- */

    private void ShowMediaNotice(InfoBar notice, string title, string body, Func<Task>? undo)
    {
        _mediaUndo = undo;
        _mediaNoticeItemId = _metadataEditor?.ItemId;
        notice.Title = title;
        notice.Message = body;
        ((Button)notice.ActionButton).Visibility = undo is null ? Visibility.Collapsed : Visibility.Visible;
        notice.IsOpen = true;
        // The command may sit further down the section; scroll so the result and its undo are seen.
        DispatcherQueue.TryEnqueue(() => { if (notice.IsOpen && !_detached) notice.StartBringIntoView(); });
    }

    private async void ManagementMediaUndo_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaUndo is not { } undo || ManagementWriteBusy) return;
        _mediaUndo = null;
        ManagementImagesNotice.IsOpen = ManagementFilesNotice.IsOpen = false;
        SetBusy(true);
        try
        {
            await undo();
            await ReloadAfterMediaChangeAsync();
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_UndoFailed", "The change could not be undone"), error.Message, InfoBarSeverity.Error);
        }
        finally { SetBusy(false); }
    }

    /* ---- helpers ---- */

    private static void AddMenuItem(MenuFlyout menu, string text, string glyph, Func<Task> action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += async (_, _) => await action();
        menu.Items.Add(item);
    }

    private nint WindowHandle() => WinRT.Interop.WindowNative.GetWindowHandle(Preview?.Host ?? MediaOrganizationWindow.Active ?? App.MainWindow);

    private void Reveal(string path)
    {
        try
        {
            if (File.Exists(path))
                Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Path.GetDirectoryName(path) is { } folder && Directory.Exists(folder))
                Process.Start("explorer.exe", $"\"{folder}\"");
            else
                ShowStatus(Text("Management_RevealFileMissing", "The file or its folder could not be found."), path, InfoBarSeverity.Warning);
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_RevealFileMissing", "The file or its folder could not be found."), error.Message, InfoBarSeverity.Warning);
        }
    }

    private void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception error) { ShowStatus(Text("Management_OpenFileFailed", "The file could not be opened"), error.Message, InfoBarSeverity.Warning); }
    }

    private const string Separator = " · ";

    private static string FileNameOf(MediaFileSummary file) =>
        string.IsNullOrWhiteSpace(file.FileName) ? Path.GetFileName(file.Path) : file.FileName;

    private static string FileDetail(MediaFileSummary file)
    {
        var format = !string.IsNullOrWhiteSpace(file.Container) ? file.Container!.ToUpperInvariant()
            : Path.GetExtension(file.Path).TrimStart('.').ToUpperInvariant();
        var size = file.FileSize is > 0 and var bytes ? MediaInfoFormatter.FormatFileSize(bytes) : null;
        return string.Join(Separator, new[] { format, size }.Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private static BitmapImage? CreateArtworkThumbnail(string path, int decodeWidth)
    {
        try
        {
            var uri = Uri.TryCreate(path, UriKind.Absolute, out var absolute) &&
                      absolute.Scheme is "http" or "https" or "ms-appx" or "ms-appdata"
                ? absolute
                : new Uri(Path.GetFullPath(path));
            return new BitmapImage { DecodePixelWidth = decodeWidth, UriSource = uri };
        }
        catch
        {
            return null;
        }
    }

    private string ArtworkKindName(MediaArtworkKind kind, MediaLibraryItemKind family) => kind switch
    {
        MediaArtworkKind.Poster when family == MediaLibraryItemKind.Audio => Text("Management_Cover", "Cover"),
        MediaArtworkKind.Poster => Text("MediaDetail_Poster", "Poster"),
        MediaArtworkKind.Backdrop => Text("MediaDetail_Backdrop", "Backdrop"),
        MediaArtworkKind.Logo => Text("MediaDetail_Logo", "Logo"),
        MediaArtworkKind.Banner => Text("MediaDetail_Banner", "Banner"),
        MediaArtworkKind.Thumbnail => Text("MediaDetail_Thumbnail", "Thumbnail"),
        _ => kind.ToString()
    };

    private string RoleName(MediaFileRole role) => role switch
    {
        MediaFileRole.Subtitle => Text("Management_FileRoleSubtitle", "Subtitle"),
        MediaFileRole.Lyrics => Text("Management_FileRoleLyrics", "Lyrics"),
        MediaFileRole.Metadata => Text("Management_FileRoleMetadata", "Metadata file"),
        MediaFileRole.Artwork => Text("Management_FileRoleArtwork", "Image file"),
        _ => Text("Management_FileRoleOther", "Other file")
    };

    private static string RoleGlyph(MediaFileRole role) => role switch
    {
        MediaFileRole.Subtitle => "",
        MediaFileRole.Lyrics => "",
        MediaFileRole.Metadata => "",
        _ => ""
    };

    private string AvailabilityName(MediaAvailability availability) => availability switch
    {
        MediaAvailability.Available => Text("UnassignedFiles_Available", "Available"),
        MediaAvailability.Missing => Text("Management_FileMissing", "File missing"),
        MediaAvailability.Excluded => Text("UnassignedFiles_Excluded", "Excluded"),
        MediaAvailability.Unmanaged => Text("UnassignedFiles_Unmanaged", "Not managed"),
        _ => string.Empty
    };
}

public sealed class ManagementImageSlotViewModel(
    MediaArtworkKind kind, string kindText, string? path, double artWidth, BitmapImage? image,
    string notSetText, string emptyText, string actionsFormat) : INotifyPropertyChanged
{
    private string _sizeText = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public MediaArtworkKind Kind { get; } = kind;
    public string KindText { get; } = kindText;
    public string? Path { get; } = path;
    public double ArtWidth { get; } = artWidth;
    public BitmapImage? Image { get; } = image;
    public bool IsEmpty => Path is null;
    public string Meta => IsEmpty ? notSetText : System.IO.Path.GetFileName(Path) ?? string.Empty;
    public string EmptyText { get; } = emptyText;
    public Visibility ImageVisibility => IsEmpty ? Visibility.Collapsed : Visibility.Visible;
    public Visibility EmptyVisibility => IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    public string AutomationName => IsEmpty ? EmptyText : string.Format(CultureInfo.CurrentCulture, actionsFormat,
        KindText, string.Join(", ", new[] { Meta, SizeText }.Where(value => !string.IsNullOrEmpty(value))));

    public string SizeText
    {
        get => _sizeText;
        set
        {
            if (_sizeText == value) return;
            _sizeText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AutomationName)));
        }
    }
}

public sealed class ManagementFileRowViewModel(
    MediaFileSummary file, string glyph, string title, string detail, string? status, bool attention, string? moreName)
{
    public MediaFileSummary File { get; } = file;
    public string Glyph { get; } = glyph;
    public string Title { get; } = title;
    public string Detail { get; } = detail;
    public string Path => File.Path;
    public string Status { get; } = status ?? string.Empty;
    public string StatusGlyph => "";
    public Visibility NormalStatusVisibility => string.IsNullOrEmpty(Status) || attention ? Visibility.Collapsed : Visibility.Visible;
    public Visibility AttentionStatusVisibility => !string.IsNullOrEmpty(Status) && attention ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>Versions are changed with the card's own commands; attachments each have a menu.</summary>
    public Visibility ActionsVisibility => moreName is null ? Visibility.Collapsed : Visibility.Visible;
    public string MoreAutomationName { get; } = moreName ?? string.Empty;
    public string AutomationName => string.Join(", ", new[] { Title, Detail, Status }.Where(value => !string.IsNullOrWhiteSpace(value)));

    public override string ToString() => AutomationName;
}

public sealed class ManagementExternalIdViewModel(string provider, string value, string removeName)
{
    public string Provider { get; } = provider;
    public string Value { get; } = value;
    public string RemoveAutomationName { get; } = removeName;

    public override string ToString() => $"{Provider} {Value}";
}
