using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Workspaces;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;

namespace Koukei.UI;

/// <summary>The queue editor's 图片 and 文件 tabs.</summary>
public sealed partial class MediaImportWindow
{
    /// <summary>信息 · 分类与归组 · 图片 · 文件 · 高级: imported items open on 高级.</summary>
    private const int AdvancedEditorSection = 4;
    private const string Separator = " · ";
    private static readonly string[] ImportImageExtensions = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif"];
    private readonly Dictionary<Guid, IReadOnlyDictionary<MediaArtworkKind, string>> _folderImages = [];
    private CancellationTokenSource? _folderImagesCts;

    /* ---- 图片 ---- */

    private void RefreshImportImages(MediaImportGroupViewModel group)
    {
        if (_folderImages.TryGetValue(group.Id, out var found))
        {
            PopulateImportImages(group, found);
            return;
        }
        PopulateImportImages(group, new Dictionary<MediaArtworkKind, string>());
        if (group.Files.Count == 0) return;
        _folderImagesCts?.Cancel();
        var cts = _folderImagesCts = new CancellationTokenSource();
        _ = DiscoverFolderImagesAsync(group, cts.Token);
    }

    private async Task DiscoverFolderImagesAsync(MediaImportGroupViewModel group, CancellationToken cancellationToken)
    {
        try
        {
            var found = await MediaImportImages.DiscoverAsync(Path.GetFullPath(group.Files[0].Path), cancellationToken);
            _folderImages[group.Id] = found;
            if (!_isClosed && ReferenceEquals(_session.SelectedGroup, group)) PopulateImportImages(group, found);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            Debug.WriteLine($"Could not look for images beside '{group.Files[0].Path}': {exception.Message}");
        }
    }

    private void PopulateImportImages(MediaImportGroupViewModel group, IReadOnlyDictionary<MediaArtworkKind, string> found)
    {
        ImportImageGallery.Children.Clear();
        var applies = MediaImportImages.AppliesTo(group.Intent);
        ImportImagesCaption.Text = applies
            ? GetString("MediaImport_ImagesCaption", "Images such as poster or fanart next to the media file are used automatically. Select an image to replace or remove it.")
            : GetString("MediaImport_ImagesExisting", "These files join existing media, which keeps its own images.");
        var template = (DataTemplate)WindowRoot.Resources["ImportImageSlotTemplate"];
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var scale = WindowRoot.XamlRoot?.RasterizationScale ?? 1;
        var count = 0;
        foreach (var kind in MediaImportImages.KindsFor(group.DetectedKind))
        {
            string? chosen = group.Images.TryGetValue(kind, out var value) ? value : null;
            var folder = found.GetValueOrDefault(kind);
            var path = applies ? chosen ?? folder : null;
            if (string.IsNullOrEmpty(path)) path = null;
            var name = ImageKindName(kind, group.DetectedKind);
            var meta = path is not null
                ? string.Format(CultureInfo.CurrentCulture, chosen is null
                    ? GetString("MediaImport_ImageFromFolderFormat", "From the folder · {0}")
                    : GetString("MediaImport_ImageChosenFormat", "Chosen · {0}"), Path.GetFileName(path))
                : chosen is not null && applies ? GetString("MediaImport_ImageNotUsed", "Not used")
                : kind == MediaArtworkKind.Thumbnail && applies ? GetString("MediaImport_ImageAutoThumbnail", "Captured from the video")
                : GetString("Management_ImageNotSet", "Not set");
            var width = (double)resources[kind == MediaArtworkKind.Poster ? "KoukeiManagementImagePosterWidth" : "KoukeiManagementImageWideWidth"];
            var slot = new ImportImageSlot(name, meta, width,
                string.Format(CultureInfo.CurrentCulture, GetString("Management_AddImageFormat", "Add {0}"), name),
                path is null ? null : CreateImageThumbnail(path, (int)Math.Ceiling(width * scale)));
            if (path is not null) count++;

            var button = new Button
            {
                Style = (Style)resources["KoukeiListItemContentButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Left,
                IsEnabled = applies,
                Content = new ContentControl { Content = slot, ContentTemplate = template, IsTabStop = false }
            };
            AutomationProperties.SetName(button, path is null ? slot.EmptyText
                : string.Format(CultureInfo.CurrentCulture, GetString("Management_ImageActionsFormat", "{0}, {1}, open image actions"), name, meta));
            if (path is not null) ToolTipService.SetToolTip(button, path);
            button.Click += (_, _) => ShowImageSlotMenu(button, group, kind, chosen, folder, path);
            ImportImageGallery.Children.Add(button);
        }
        ImportImageCountText.Text = string.Format(CultureInfo.CurrentCulture, GetString("Management_ImageCountFormat", "{0} images"), count);
    }

    private void ShowImageSlotMenu(Button anchor, MediaImportGroupViewModel group, MediaArtworkKind kind, string? chosen, string? folder, string? current)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        AddImageMenuItem(menu, current is null ? GetString("Management_ChooseLocalImage", "Choose a local image…")
            : GetString("Management_ReplaceLocalImage", "Replace with a local image…"), "", async () => await ChooseImportImageAsync(group, kind));
        if (chosen is not null && !string.IsNullOrEmpty(folder))
            AddImageMenuItem(menu, GetString("MediaImport_UseFolderImage", "Use the image from the folder"), "", () => SetImportImage(group, kind, null));
        if (current is not null)
        {
            AddImageMenuItem(menu, GetString("Management_RevealInExplorer", "Show in File Explorer"), "", () => RevealImportPath(current));
            menu.Items.Add(new MenuFlyoutSeparator());
            AddImageMenuItem(menu, GetString("Management_RemoveImage", "Remove"), "", () => SetImportImage(group, kind, string.Empty));
        }
        menu.ShowAt(anchor);
    }

    private static void AddImageMenuItem(MenuFlyout menu, string text, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private async Task ChooseImportImageAsync(MediaImportGroupViewModel group, MediaArtworkKind kind)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        foreach (var extension in ImportImageExtensions) picker.FileTypeFilter.Add(extension);
        InitializePicker(picker);
        if (await picker.PickSingleFileAsync() is { } file) SetImportImage(group, kind, file.Path);
    }

    /// <summary>Records the choice on the queued item: a path, empty to use no image, or null to follow the folder again.</summary>
    private void SetImportImage(MediaImportGroupViewModel group, MediaArtworkKind kind, string? path)
    {
        if (path is null) group.Images.Remove(kind);
        else group.Images[kind] = path;
        ScheduleDraftSave();
        if (ReferenceEquals(_session.SelectedGroup, group))
            PopulateImportImages(group, _folderImages.GetValueOrDefault(group.Id) ?? new Dictionary<MediaArtworkKind, string>());
    }

    private string ImageKindName(MediaArtworkKind kind, MediaLibraryItemKind family) => kind switch
    {
        MediaArtworkKind.Poster when family == MediaLibraryItemKind.Audio => GetString("Management_Cover", "Cover"),
        MediaArtworkKind.Poster => GetString("MediaDetail_Poster", "Poster"),
        MediaArtworkKind.Backdrop => GetString("MediaDetail_Backdrop", "Backdrop"),
        MediaArtworkKind.Thumbnail => GetString("MediaDetail_Thumbnail", "Thumbnail"),
        MediaArtworkKind.Logo => GetString("MediaDetail_Logo", "Logo"),
        _ => GetString("MediaDetail_Banner", "Banner")
    };

    private static BitmapImage? CreateImageThumbnail(string path, int decodeWidth)
    {
        try { return new BitmapImage { DecodePixelWidth = decodeWidth, UriSource = new Uri(Path.GetFullPath(path)) }; }
        catch { return null; }
    }

    /* ---- 文件 ---- */

    private void RefreshImportFiles(MediaImportGroupViewModel group)
    {
        var files = group.Files;
        var mediaGlyph = group.DetectedKind == MediaLibraryItemKind.Audio ? "" : "";
        ImportFileList.ItemsSource = files.Select(file => new ImportFileRow(mediaGlyph, file.FileName,
            file.Probe is null ? file.StatusText : ProbeDetail(file.Probe), file.Path)).ToArray();
        ImportFileCountText.Text = string.Format(CultureInfo.CurrentCulture, GetString("MediaImport_FileCountFormat", "{0} files"), files.Count);
        ImportRevealFileButton.IsEnabled = files.Count > 0;

        var attachments = files.SelectMany(file => file.Probe?.Attachments ?? []).ToArray();
        ImportAttachmentList.ItemsSource = attachments.Select(attachment => new ImportFileRow(
            attachment.Role == MediaFileRole.Lyrics ? "" : "",
            Path.GetFileName(attachment.Path),
            string.Join(Separator, new[]
            {
                attachment.Role switch
                {
                    MediaFileRole.Subtitle => GetString("Management_FileRoleSubtitle", "Subtitle"),
                    MediaFileRole.Lyrics => GetString("Management_FileRoleLyrics", "Lyrics"),
                    MediaFileRole.Metadata => GetString("Management_FileRoleMetadata", "Metadata file"),
                    _ => GetString("Management_FileRoleOther", "Other file")
                },
                attachment.FileSize is > 0 and var bytes ? MediaInfoFormatter.FormatFileSize(bytes) : null
            }.Where(value => !string.IsNullOrWhiteSpace(value))),
            attachment.Path)).ToArray();
        ImportAttachmentCountText.Text = attachments.Length == 0 ? string.Empty
            : string.Format(CultureInfo.CurrentCulture, GetString("MediaImport_FileCountFormat", "{0} files"), attachments.Length);
        ImportAttachmentList.Visibility = attachments.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ImportAttachmentsEmpty.Visibility = attachments.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string ProbeDetail(MediaFileProbeResult probe) => string.Join(Separator, new[]
    {
        !string.IsNullOrWhiteSpace(probe.ContainerFormat) ? probe.ContainerFormat!.ToUpperInvariant() : probe.Extension.TrimStart('.').ToUpperInvariant(),
        probe.FileSize is > 0 and var bytes ? MediaInfoFormatter.FormatFileSize(bytes) : null,
        probe.Duration is null ? null : FormatDuration(probe.Duration),
        probe.Width is { } width && probe.Height is { } height ? $"{width} × {height}" : null
    }.Where(value => !string.IsNullOrWhiteSpace(value)));

    private void ImportRevealFile_Click(object sender, RoutedEventArgs e)
    {
        if (_session.SelectedGroup?.Files.FirstOrDefault()?.Path is { } path) RevealImportPath(path);
    }

    private void RevealImportPath(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Path.GetDirectoryName(path) is { } folder && Directory.Exists(folder)) Process.Start("explorer.exe", $"\"{folder}\"");
            else ShowMessage(GetString("Management_RevealFileMissing", "The file or its folder could not be found."), InfoBarSeverity.Warning);
        }
        catch (Exception error)
        {
            ShowMessage(GetString("Management_RevealFileMissing", "The file or its folder could not be found.") + " " + error.Message, InfoBarSeverity.Warning);
        }
    }
}

/// <summary>What one image slot shows; the slot button around it carries the actions.</summary>
internal sealed class ImportImageSlot(string kindText, string meta, double artWidth, string emptyText, BitmapImage? image)
{
    public string KindText { get; } = kindText;
    public string Meta { get; } = meta;
    public double ArtWidth { get; } = artWidth;
    public string EmptyText { get; } = emptyText;
    public BitmapImage? Image { get; } = image;
    public Visibility ImageVisibility => Image is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility EmptyVisibility => Image is null ? Visibility.Visible : Visibility.Collapsed;
}

internal sealed record ImportFileRow(string Glyph, string Title, string Detail, string Path)
{
    public override string ToString() => string.Join(", ", new[] { Title, Detail }.Where(value => !string.IsNullOrWhiteSpace(value)));
}
