using System;
using System.Threading.Tasks;
using Koukei.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private int _streamRead;
    private long? _previewStreamId;

    private async Task PreparePictureStreamsAsync(Guid session)
    {
        var version = ++_streamRead;
        PictureStreamsMenu.Visibility = Visibility.Collapsed;
        PictureStreamsMenu.Items.Clear();
        if (_player is not MpvVideoPlaybackService native || _isMiniMode || session == Guid.Empty) return;
        try
        {
            var streams = await native.PictureStreamsAsync(session);
            if (_isClosed || _isClosing || _player.SessionId != session || version != _streamRead || streams.Length < 2) return;
            foreach (var stream in streams)
            {
                var row = new ToggleMenuFlyoutItem { Text = stream.Description, IsChecked = stream.Selected };
                row.Click += async (_, _) =>
                {
                    if (stream.Selected || session != _player.SessionId) return;
                    await ExecutePlaybackCommandAsync(async () =>
                    {
                        await native.SelectPictureStreamAsync(session, stream.Id);
                        if (session != _player.SessionId) return;
                        _previewStreamId = stream.Id;
                        ResetSeekPreviewSession();
                    });
                };
                PictureStreamsMenu.Items.Add(row);
            }
            PictureStreamsMenu.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            if (session == _player.SessionId && !_isClosing && !_isClosed)
                App.WriteStartupDiagnostic("Unable to enumerate picture streams.", ex);
        }
    }

    private void ResetFileTracks_Click(object sender, RoutedEventArgs args)
    {
        var id = _player.SessionId;
        if (_playbackCoordinator.LocalVideo(id) is not { } media) return;
        RunVideoDialog(id, async () =>
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, RequestedTheme = ElementTheme.Dark,
                Title = ResetFileTracksItem.Text, Content = VideoText("ResetFileDetails"),
                PrimaryButtonText = VideoText("Forget"), CloseButtonText = _resourceLoader.GetString("PlayerSettings_Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || id != _player.SessionId) return;
            var previous = VideoFiles.Read(media.FilePath);
            VideoFiles.Save(media.FilePath, new VideoPreferences { Bookmarks = previous.Bookmarks, Skip = previous.Skip });
        });
    }
}
