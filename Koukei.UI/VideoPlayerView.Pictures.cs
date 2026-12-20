using Koukei.UI.Controls;
using Koukei.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private bool _capturingPicture;

    private async void ScreenshotButton_Click(object sender, RoutedEventArgs args) =>
        await CaptureFrameAsync((sender as FrameworkElement)?.Tag as string ?? "");

    private async Task CaptureFrameAsync(string action)
    {
        if (_capturingPicture) return;
        var session = _player.SessionId;
        _capturingPicture = true;
        try
        {
            await ExecutePlaybackCommandAsync(async () =>
            {
                if (_player is not IVideoTools tools) return;
                var subtitles = action.EndsWith("Subtitles", StringComparison.Ordinal);
                string? path;
                if (action.StartsWith("Copy", StringComparison.Ordinal))
                {
                    var picture = await tools.CapturePictureAsync(session, subtitles);
                    using var stream = new InMemoryRandomAccessStream();
                    await EncodePictureAsync(picture, BitmapEncoder.PngEncoderId, stream);
                    if (_isClosed || session != _player.SessionId) return;
                    var data = new DataPackage();
                    data.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
                    CopyToClipboard(data);
                    return;
                }
                if (action == "Hdr" && _player is MpvVideoPlaybackService video)
                    path = await video.SaveHdrPictureAsync(session);
                else if (action.StartsWith("SaveAs", StringComparison.Ordinal))
                {
                    // Capture first so time spent in the picker cannot change the frame.
                    var picture = await tools.CapturePictureAsync(session, subtitles);
                    if (_isClosed || session != _player.SessionId) return;
                    path = await SavePictureAsAsync(picture);
                }
                else path = await tools.SavePictureAsync(session, subtitles);
                if (path != null && session == _player.SessionId) ShowScreenshotSaved(path);
            });
        }
        finally { _capturingPicture = false; }
    }

    private static Dictionary<string, Guid> PictureEncoders()
    {
        var codecs = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase)
        {
            [".png"] = BitmapEncoder.PngEncoderId,
            [".jpg"] = BitmapEncoder.JpegEncoderId
        };
        // Windows can supply an optional WebP encoder independently of mpv.
        var webp = BitmapEncoder.GetEncoderInformationEnumerator()
            .FirstOrDefault(c => c.FileExtensions.Contains(".webp", StringComparer.OrdinalIgnoreCase));
        if (webp != null) codecs[".webp"] = webp.CodecId;
        return codecs;
    }

    private async Task<string?> SavePictureAsAsync(CapturedPicture picture)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            SuggestedFileName = $"{Path.GetFileNameWithoutExtension(_currentMediaPath)}-{DateTime.Now:yyyyMMdd-HHmmss-fff}"
        };
        var codecs = PictureEncoders();
        foreach (var ext in codecs.Keys) picker.FileTypeChoices.Add(ext[1..].ToUpperInvariant(), new[] { ext });
        InitializeWithWindow.Initialize(picker, _hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file == null) return null;
        var encoder = codecs[file.FileType];
        using var stream = await file.OpenTransactedWriteAsync();
        stream.Stream.Size = 0;
        await EncodePictureAsync(picture, encoder, stream.Stream);
        await stream.CommitAsync();
        return file.Path;
    }

    private static async Task EncodePictureAsync(CapturedPicture picture, Guid codec, IRandomAccessStream stream)
    {
        var encoder = await BitmapEncoder.CreateAsync(codec, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)picture.Width,
            (uint)picture.Height, 96, 96, picture.Pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
    }

    private void CopyToClipboard(DataPackage data)
    {
        Clipboard.SetContent(data);
        Clipboard.Flush();
        ScreenshotFeedbackBar.ActionButton = null;
        using var notice = InfoBarFeedback.Begin(ScreenshotFeedbackBar);
        InfoBarFeedback.Show(ScreenshotFeedbackBar, _resourceLoader.GetString("VideoClipCopied"), null, InfoBarSeverity.Success);
    }
}
