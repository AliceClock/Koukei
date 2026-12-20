using Koukei.Application.Models;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.ComponentModel;
using System.IO;

namespace Koukei.UI;

public sealed class PlayerQueueItem : INotifyPropertyChanged
{
    private string? _thumbnailPath;
    private ImageSource? _thumbnailSource;
    private bool _isCurrent;

    // Newly projected rows defer disk access and bitmap creation until realization.
    internal PlayerQueueItem(PlaybackQueueItem item)
        : this(item.MediaId, QueueRowActions.DisplayTitle(item), item.FilePath, item.Kind,
            stableKey: item.QueueEntryId.ToString("N"), isCurrent: item.IsCurrent)
    {
        _thumbnailPath = item.ThumbnailPath;
        Metadata = QueueRowMetadata.From(item);
    }

    internal QueueRowMetadata Metadata { get; private set; }

    internal bool TryUpdate(PlaybackQueueItem item)
    {
        var metadata = QueueRowMetadata.From(item);
        if (Metadata != metadata || MediaId != item.MediaId)
        {
            // A different source needs a new container binding and must not receive
            // the result of an older thumbnail request.
            if (MediaId != item.MediaId || Kind != item.Kind || FilePath != item.FilePath ||
                Metadata.ThumbnailPath != item.ThumbnailPath)
                return false;

            Metadata = metadata;
            UpdateTitle(QueueRowActions.DisplayTitle(item));
        }

        SetIsCurrent(item.IsCurrent);
        return true;
    }

    public PlayerQueueItem(
        Guid? mediaId,
        string title,
        string filePath,
        MediaLibraryItemKind kind = MediaLibraryItemKind.Video,
        string? thumbnailPath = null,
        string? stableKey = null,
        bool isCurrent = false)
    {
        MediaId = mediaId;
        FilePath = filePath;
        Title = string.IsNullOrWhiteSpace(title)
            ? Path.GetFileNameWithoutExtension(filePath)
            : title.Trim();
        Kind = kind;
        StableKey = stableKey ??
            $"{mediaId?.ToString("N") ?? string.Empty}:{(int)kind}:{filePath}";
        _thumbnailPath = thumbnailPath;
        _thumbnailSource = CreateThumbnailSource(thumbnailPath);
        _isCurrent = isCurrent;
    }

    public Guid? MediaId { get; }
    public string Title { get; private set; }
    public string FilePath { get; set; }
    public MediaLibraryItemKind Kind { get; }
    public bool IsVideo => Kind == MediaLibraryItemKind.Video;
    public string StableKey { get; }
    public bool IsCurrent => _isCurrent;
    public Visibility CurrentIndicatorVisibility =>
        _isCurrent ? Visibility.Visible : Visibility.Collapsed;
    public string TitleToolTipText => LongTextToolTip.CreateMediaText(Title, FilePath);

    public ImageSource? ThumbnailSource => _thumbnailSource;

    public string? ThumbnailPath => _thumbnailPath;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void UpdateTitle(string title)
    {
        var normalizedTitle = string.IsNullOrWhiteSpace(title)
            ? Path.GetFileNameWithoutExtension(FilePath)
            : title.Trim();
        if (string.Equals(Title, normalizedTitle, StringComparison.Ordinal))
        {
            return;
        }

        Title = normalizedTitle;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TitleToolTipText)));
    }

    private void SetIsCurrent(bool isCurrent)
    {
        if (_isCurrent == isCurrent)
        {
            return;
        }

        _isCurrent = isCurrent;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCurrent)));
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(nameof(CurrentIndicatorVisibility)));
    }

    internal void SetThumbnailPath(string? thumbnailPath)
    {
        if (string.Equals(_thumbnailPath, thumbnailPath, StringComparison.OrdinalIgnoreCase) &&
            _thumbnailSource is not null)
        {
            return;
        }

        _thumbnailPath = thumbnailPath;
        _thumbnailSource = CreateThumbnailSource(thumbnailPath);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThumbnailSource)));
    }

    internal void ReleaseThumbnailSource()
    {
        if (_thumbnailSource is null)
        {
            return;
        }

        _thumbnailSource = null;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThumbnailSource)));
    }

    private static ImageSource? CreateThumbnailSource(string? thumbnailPath)
    {
        if (string.IsNullOrWhiteSpace(thumbnailPath) || !File.Exists(thumbnailPath))
        {
            return null;
        }

        try
        {
            var bitmap = new BitmapImage
            {
                DecodePixelWidth = 192,
                UriSource = new Uri(Path.GetFullPath(thumbnailPath), UriKind.Absolute)
            };
            return bitmap;
        }
        catch (Exception ex) when (ex is ArgumentException or UriFormatException or NotSupportedException)
        {
            return null;
        }
    }
}
