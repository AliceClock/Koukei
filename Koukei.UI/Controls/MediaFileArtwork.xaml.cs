using System.Linq;
﻿using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Audio;
using Microsoft.Extensions.DependencyInjection;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;

namespace Koukei.UI.Controls;

/// <summary>Loads a local media preview only while its virtualized view is realized.</summary>
public sealed partial class MediaFileArtwork : UserControl
{
    // Recheck the disk cache inside the gate so list/editor requests for one file
    // share the generated frame, while keeping preview work bounded.
    private static readonly SemaphoreSlim PreviewGate = new(1, 1);
    private CancellationTokenSource? _loadCancellation;

    public static readonly DependencyProperty SourcePathProperty = DependencyProperty.Register(
        nameof(SourcePath), typeof(string), typeof(MediaFileArtwork), new PropertyMetadata(null, SourceChanged));
    public static readonly DependencyProperty MediaKindProperty = DependencyProperty.Register(
        nameof(MediaKind), typeof(MediaLibraryItemKind), typeof(MediaFileArtwork),
        new PropertyMetadata(MediaLibraryItemKind.Unknown, SourceChanged));
    public static readonly DependencyProperty AccessibleNameProperty = DependencyProperty.Register(
        nameof(AccessibleName), typeof(string), typeof(MediaFileArtwork), new PropertyMetadata(string.Empty));

    public string? SourcePath { get => (string?)GetValue(SourcePathProperty); set => SetValue(SourcePathProperty, value); }
    public MediaLibraryItemKind MediaKind { get => (MediaLibraryItemKind)GetValue(MediaKindProperty); set => SetValue(MediaKindProperty, value); }
    public string AccessibleName { get => (string)GetValue(AccessibleNameProperty); set => SetValue(AccessibleNameProperty, value); }

    public MediaFileArtwork() => InitializeComponent();

    private static void SourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((MediaFileArtwork)sender).RefreshPreview();

    private void Artwork_Loaded(object sender, RoutedEventArgs args) => RefreshPreview();
    private void Artwork_Unloaded(object sender, RoutedEventArgs args) => CancelPendingLoad();

    public void CancelPendingLoad()
    {
        var previous = _loadCancellation;
        _loadCancellation = null;
        previous?.Cancel();
        // The task owns disposal, including any cancellation registrations in FFmpeg.
        if (PreviewImage is not null)
        {
            PreviewImage.Source = null;
            PreviewImage.Visibility = Visibility.Collapsed;
            PlaceholderIcon.Visibility = Visibility.Visible;
        }
    }

    private void RefreshPreview()
    {
        CancelPendingLoad();
        if (PlaceholderIcon is null) return;
        if (!IsLoaded || string.IsNullOrWhiteSpace(SourcePath) ||
            MediaKind is not (MediaLibraryItemKind.Video or MediaLibraryItemKind.Audio)) return;

        var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        _ = LoadPreviewAsync(SourcePath, MediaKind, cancellation);
    }

    private async Task LoadPreviewAsync(string sourcePath, MediaLibraryItemKind kind, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            // Avoid starting native work for rows that are only passing through the viewport.
            await Task.Delay(120, token);
            string? thumbnailPath;
            await PreviewGate.WaitAsync(token);
            try
            {
                if (!File.Exists(sourcePath)) return;
                if (kind == MediaLibraryItemKind.Video)
                {
                    thumbnailPath = await LibraryServices.Get(this).GetRequiredService<IApplicationText>().CreateVideoThumbnailAsync(sourcePath, token);
                }
                else
                {
                    var services = LibraryServices.Get(this);
                    using var scope = services.CreateScope();
                    var stem = await scope.ServiceProvider.GetRequiredService<IDerivedCacheKeyBus>().GetFileStemAsync(sourcePath, new("ffmpeg-embedded-art", 1, "embedded-audio", 0, 0), token);
                    thumbnailPath = new[] { ".jpg", ".png" }.Select(extension => stem + extension).FirstOrDefault(File.Exists);
                    if (thumbnailPath is null) {
                    var metadata = await services.GetRequiredService<IAudioMetadataService>().GetMetadataAsync(sourcePath, token);
                    if (metadata.AlbumArt is { Length: > 0 } bytes) {
                        var extension = bytes.Length >= 3 && bytes[0] == 0xff && bytes[1] == 0xd8 ? ".jpg" : ".png";
                        thumbnailPath = stem + extension;
                        await services.GetRequiredService<IDerivedCacheMaintenanceBus>().PublishAsync(thumbnailPath, bytes, token);
                    }
                    }
                }
            }
            finally
            {
                PreviewGate.Release();
            }

            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(thumbnailPath)) return;
            var file = await StorageFile.GetFileFromPathAsync(thumbnailPath).AsTask(token);
            using var stream = await file.OpenReadAsync().AsTask(token);
            var image = new BitmapImage
            {
                DecodePixelWidth = (int)Math.Clamp(Math.Ceiling(Math.Max(ActualWidth, 1) *
                    (XamlRoot?.RasterizationScale ?? 1)), 1, 512)
            };
            await image.SetSourceAsync(stream).AsTask(token);
            token.ThrowIfCancellationRequested();
            if (!IsLoaded || !ReferenceEquals(_loadCancellation, cancellation)) return;
            PreviewImage.Source = image;
            PreviewImage.Visibility = Visibility.Visible;
            PlaceholderIcon.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            Debug.WriteLine($"Import artwork could not be loaded: {exception.Message}");
        }
        finally
        {
            if (ReferenceEquals(_loadCancellation, cancellation)) _loadCancellation = null;
            cancellation.Dispose();
        }
    }
}
