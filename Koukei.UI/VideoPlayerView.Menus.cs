using Koukei.Video;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private static readonly double[] PlaybackSpeedSteps = [0.5, 0.75, 1, 1.25, 1.5, 2];
    private static readonly string[] ExternalAudioTrackExtensions =
        [".mp3", ".flac", ".aac", ".ogg", ".wav", ".m4a", ".opus", ".wma", ".mka", ".ac3"];
    private static IReadOnlyList<string> ExternalSubtitleTrackExtensions =>
        VideoSubtitleSidecar.SupportedExtensions;

    private readonly HashSet<FlyoutBase> _openPlayerFlyouts = new();
    private Button? _videoQueueAnchor;

    private void MuteButton_Click(object sender, RoutedEventArgs args)
    {
        ShowVolumeFlyout();
    }

    private void ShowVolumeFlyout()
    {
        NotifyPlayerInteraction();
        if (!VolumeFlyout.IsOpen)
        {
            VolumeFlyout.ShowAt(
                MuteButton,
                new FlyoutShowOptions
                {
                    Placement = FlyoutPlacementMode.Top,
                    ShowMode = FlyoutShowMode.Transient
                });
        }
    }

    private void ShowVolumeFlyoutFromWheelInput()
    {
        if (_isClosed || _isClosing)
        {
            return;
        }

        if (DispatcherQueue.HasThreadAccess)
        {
            ShowVolumeFlyout();
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed && !_isClosing)
            {
                ShowVolumeFlyout();
            }
        });
    }

    private void PlayerFlyout_Opened(object? sender, object args)
    {
        if (sender is FlyoutBase flyout)
        {
            _openPlayerFlyouts.Add(flyout);
            if (ReferenceEquals(flyout, PlayerMoreFlyout)) PrepareVideoTools();
            if (ReferenceEquals(flyout, VideoPlaylistFlyout))
            {
                ScrollVideoQueueToCurrentItem(MotionIntent.InitialPosition);
            }
            else if (ReferenceEquals(flyout, VideoOptionsFlyout))
            {
                VideoOptionsScroll.ChangeView(null, 0, null, disableAnimation: true);
            }
        }

        _playerChromeAutoHideCancellation?.Cancel();
        SetPlayerChromeVisible(true);
    }

    private void PlayerFlyout_Closed(object? sender, object args)
    {
        if (sender is FlyoutBase flyout)
        {
            _openPlayerFlyouts.Remove(flyout);
            if (ReferenceEquals(flyout, VideoPlaylistFlyout) && _videoQueueAnchor is { } anchor)
            {
                _videoQueueAnchor = null;
                DispatcherQueue.TryEnqueue(() => RestoreVideoQueueFocus(anchor));
            }
            else if (ReferenceEquals(flyout, VideoOptionsFlyout))
            {
                // The title bar is a placement target, not the invoking control. Finish native
                // flyout dismissal before putting focus back on the visible More button.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, RestoreVideoOptionsFocus);
            }
        }

        if (!HasOpenPlayerFlyout)
        {
            NotifyPlayerInteraction();
        }
    }

    private void RestoreVideoOptionsFocus()
    {
        if (_isClosed || _isClosing || _isMiniMode || HasOpenPlayerFlyout || XamlRoot is null) return;
        SetPlayerChromeVisible(true);
        PlayerMoreButton.Focus(FocusState.Keyboard);
    }

    private void RestoreVideoQueueFocus(Button anchor)
    {
        if (_isClosed || _isClosing || _isMiniMode || HasOpenPlayerFlyout || XamlRoot is not { } root) return;
        if (FocusManager.GetFocusedElement(root) is DependencyObject focused &&
            !ReferenceEquals(focused, RootPanel) && !IsWithin(focused, PlaylistFlyoutContent)) return;
        var target = anchor.Visibility == Visibility.Visible ? anchor : PlayerMoreButton;
        target.Focus(FocusState.Programmatic);
    }

    private MenuFlyout CreatePlayerMenuFlyout()
    {
        var flyout = new MenuFlyout
        {
            MenuFlyoutPresenterStyle = (Style)RootPanel.Resources["PlayerMenuStyle"]
        };
        flyout.Opened += PlayerFlyout_Opened;
        flyout.Closed += PlayerFlyout_Closed;
        return flyout;
    }

    private bool HasOpenPlayerFlyout => _openPlayerFlyouts.Count > 0;

    private void SpeedButton_Click(object sender, RoutedEventArgs args)
    {
        ShowSpeedMenu(SpeedButton);
    }

    private void MoreSpeedItem_Click(object sender, RoutedEventArgs args)
    {
        _ = DispatcherQueue.TryEnqueue(() => ShowSpeedMenu(PlayerMoreButton));
    }

    private static string FormatPlaybackSpeed(double speed) => $"{speed:0.##}×";

    private void ShowSpeedMenu(FrameworkElement anchor)
    {
        NotifyPlayerInteraction();

        var flyout = CreatePlayerMenuFlyout();
        foreach (var speed in PlaybackSpeedSteps)
        {
            var selectedSpeed = speed;
            var item = new ToggleMenuFlyoutItem
            {
                Text = FormatPlaybackSpeed(selectedSpeed),
                IsChecked = Math.Abs(_playbackState.Speed - selectedSpeed) < 0.01
            };
            item.Click += async (_, _) =>
                await ExecutePlaybackCommandAsync(() => _player.SetSpeedAsync(selectedSpeed));
            flyout.Items.Add(item);
        }

        flyout.ShowAt(anchor);
    }

    private async void AudioTrackButton_Click(object sender, RoutedEventArgs args)
    {
        await ShowTrackSelectionMenuAsync(AudioTrackButton, VideoTrackType.Audio);
    }

    private async void MoreAudioTrackItem_Click(object sender, RoutedEventArgs args)
    {
        await Task.Yield();
        await ShowTrackSelectionMenuAsync(PlayerMoreButton, VideoTrackType.Audio);
    }

    private async void SubtitleTrackButton_Click(object sender, RoutedEventArgs args)
    {
        await ShowTrackSelectionMenuAsync(SubtitleTrackButton, VideoTrackType.Subtitle);
    }

    private async void MoreSubtitleTrackItem_Click(object sender, RoutedEventArgs args)
    {
        await Task.Yield();
        await ShowTrackSelectionMenuAsync(PlayerMoreButton, VideoTrackType.Subtitle);
    }

    private async Task ShowTrackSelectionMenuAsync(Button anchor, VideoTrackType trackType)
    {
        NotifyPlayerInteraction();
        anchor.IsEnabled = false;

        var session = _player.SessionId;
        IReadOnlyList<VideoTrackInfo> allTracks;
        try
        {
            allTracks = await _player.GetTracksAsync();
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            ShowCommandFailure(ex.Message);
            return;
        }
        finally
        {
            if (!_isClosed && !_isClosing)
            {
                anchor.IsEnabled = true;
            }
        }

        if (_isClosed || _isClosing)
        {
            return;
        }

        var tracks = allTracks.Where(track => track.Type == trackType).ToList();
        var selectedTrack = tracks.FirstOrDefault(track => track.IsSelected);
        var selectedName = selectedTrack is null
            ? GetTrackMenuText(
                trackType == VideoTrackType.Audio ? "PlayerTrack_NotSelected" : "PlayerTrack_SubtitlesOff",
                trackType == VideoTrackType.Audio ? "Not selected" : "Subtitles off")
            : FormatTrackName(selectedTrack, tracks.IndexOf(selectedTrack) + 1);

        var flyout = CreatePlayerMenuFlyout();
        flyout.Items.Add(new MenuFlyoutItem
        {
            Text = string.Format(
                GetTrackMenuText(
                    trackType == VideoTrackType.Audio
                        ? "PlayerTrack_CurrentAudioFormat"
                        : "PlayerTrack_CurrentSubtitleFormat",
                    trackType == VideoTrackType.Audio ? "Current audio track: {0}" : "Current subtitles: {0}"),
                selectedName),
            IsEnabled = false
        });
        flyout.Items.Add(new MenuFlyoutSeparator());

        if (trackType == VideoTrackType.Subtitle)
        {
            var disableSubtitlesItem = new ToggleMenuFlyoutItem
            {
                Text = GetTrackMenuText("PlayerTrack_DisableSubtitles", "Disable subtitles"),
                IsChecked = selectedTrack is null
            };
            disableSubtitlesItem.Click += async (_, _) =>
                await ExecutePlaybackCommandAsync(() => _playbackCoordinator.ChooseTrackAsync(session, trackType, null, null));
            flyout.Items.Add(disableSubtitlesItem);
        }

        if (tracks.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem
            {
                Text = GetTrackMenuText(
                    trackType == VideoTrackType.Audio ? "PlayerTrack_NoAudioTracks" : "PlayerTrack_NoSubtitleTracks",
                    trackType == VideoTrackType.Audio ? "No audio tracks available" : "No subtitles available"),
                IsEnabled = false
            });
        }
        else
        {
            for (var index = 0; index < tracks.Count; index++)
            {
                var track = tracks[index];
                var item = new ToggleMenuFlyoutItem
                {
                    Text = FormatTrackName(track, index + 1),
                    IsChecked = track.IsSelected
                };

                item.Click += async (_, _) =>
                    await ExecutePlaybackCommandAsync(() => _playbackCoordinator.ChooseTrackAsync(session, trackType, track, null));

                flyout.Items.Add(item);
            }
        }

        flyout.Items.Add(new MenuFlyoutSeparator());
        var addTrackItem = new MenuFlyoutItem
        {
            Text = GetTrackMenuText(
                trackType == VideoTrackType.Audio
                    ? "PlayerTrack_AddAudioTrack"
                    : "PlayerTrack_AddSubtitleTrack",
                trackType == VideoTrackType.Audio ? "Add audio track..." : "Add subtitles...")
        };
        addTrackItem.Click += async (_, _) => await PickAndAddExternalTrackAsync(trackType, session);
        flyout.Items.Add(addTrackItem);

        flyout.ShowAt(anchor);
    }

    private async Task PickAndAddExternalTrackAsync(VideoTrackType trackType, Guid session)
    {
        NotifyPlayerInteraction();

        try
        {
            var picker = new FileOpenPicker
            {
                ViewMode = PickerViewMode.List,
                SuggestedStartLocation = trackType == VideoTrackType.Audio
                    ? PickerLocationId.MusicLibrary
                    : PickerLocationId.DocumentsLibrary
            };
            var extensions = trackType == VideoTrackType.Audio
                ? ExternalAudioTrackExtensions
                : ExternalSubtitleTrackExtensions;
            foreach (var extension in extensions)
            {
                picker.FileTypeFilter.Add(extension);
            }
            picker.FileTypeFilter.Add("*");

            InitializeWithWindow.Initialize(picker, _hwnd);
            var file = await picker.PickSingleFileAsync();
            if (file is null || _isClosed || _isClosing)
            {
                return;
            }

            await ExecutePlaybackCommandAsync(() => _playbackCoordinator.ChooseTrackAsync(session, trackType, null, file.Path));
        }
        catch (Exception ex) { ShowCommandFailure(ex.Message); }
        finally
        {
            if (!_isClosed && !_isClosing)
            {
                FocusPlayerSurface();
            }
        }
    }

    private string FormatTrackName(VideoTrackInfo track, int ordinal)
    {
        var fallbackFormat = track.Type == VideoTrackType.Audio
            ? GetTrackMenuText("PlayerTrack_AudioFallbackFormat", "Audio track {0}")
            : GetTrackMenuText("PlayerTrack_SubtitleFallbackFormat", "Subtitle {0}");
        var title = string.IsNullOrWhiteSpace(track.Title)
            ? string.Format(fallbackFormat, ordinal)
            : track.Title.Trim();
        var details = new[] { track.Language, track.Codec }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var detailText = string.Join(" · ", details);

        return string.IsNullOrEmpty(detailText) ? title : $"{title}  ({detailText})";
    }

    private string GetTrackMenuText(string key, string fallback)
    {
        var value = _resourceLoader.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private async void ScreenshotButton_Click(object sender, RoutedEventArgs args)
    {
        ScreenshotButton.IsEnabled = false;
        MoreScreenshotItem.IsEnabled = false;
        try
        {
            await ExecutePlaybackCommandAsync(async () =>
            {
                var session = _player.SessionId;
                var path = await _player.ScreenshotAsync();
                if (session == _player.SessionId) ShowScreenshotSaved(path);
            });
        }
        finally
        {
            if (!_isClosed && !_isClosing)
            {
                ScreenshotButton.IsEnabled = true;
                MoreScreenshotItem.IsEnabled = true;
            }
        }
    }

    private void ShowScreenshotSaved(string path)
    {
        if (_isClosed || _isClosing || _isMiniMode) return;
        InfoBarFeedback.Resolve(PlaybackErrorBar, nameof(ShowCommandFailure));
        OpenScreenshotButton.Tag = path;
        ToolTipService.SetToolTip(OpenScreenshotButton, path);
        using var notice = InfoBarFeedback.Begin(ScreenshotFeedbackBar);
        InfoBarFeedback.Show(ScreenshotFeedbackBar, _resourceLoader.GetString("PlayerWindow_ScreenshotSaved"),
            null, InfoBarSeverity.Success);
    }

    private async void OpenScreenshot_Click(object sender, RoutedEventArgs args)
    {
        var path = (string)OpenScreenshotButton.Tag;
        ScreenshotFeedbackBar.IsOpen = false;
        await ExecutePlaybackCommandAsync(() =>
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            return Task.CompletedTask;
        });
    }

    private void ShowCommandFailure(string message)
    {
        if (_isClosed || _isClosing) return;
        ScreenshotFeedbackBar.IsOpen = false;
        PlaybackErrorBar.ActionButton = null;
        using var notice = InfoBarFeedback.Begin(PlaybackErrorBar);
        InfoBarFeedback.Show(PlaybackErrorBar, null, message, InfoBarSeverity.Error);
    }

    private void ShowPlaybackFailure(string message)
    {
        if (_isClosed || _isClosing) return;
        ScreenshotFeedbackBar.IsOpen = false;
        PlaybackErrorBar.ActionButton = RetryPlaybackButton;
        using var notice = InfoBarFeedback.Begin(PlaybackErrorBar);
        InfoBarFeedback.Show(PlaybackErrorBar, _resourceLoader.GetString("PlayerWindow_PlaybackError/Title"),
            message, InfoBarSeverity.Error);
    }

    private async void MediaInfoButton_Click(object sender, RoutedEventArgs args)
    {
        NotifyPlayerInteraction();
        await ExecutePlaybackCommandAsync(() => _player.ToggleStatisticsAsync());
    }

    private void VideoOptions_Click(object sender, RoutedEventArgs args)
    {
        DispatcherQueue.TryEnqueue(ShowVideoOptions);
    }

    private void ShowVideoOptions()
    {
        if (_isClosed || _isClosing || _isMiniMode) return;
        NotifyPlayerInteraction();
        VideoOptionsFlyout.ShowAt(TitleBarRoot);
    }

    private void VideoOptionsCloseButton_Click(object sender, RoutedEventArgs args) => VideoOptionsFlyout.Hide();

    private void CloseMenuItem_Click(object sender, RoutedEventArgs args)
    {
        _ = CloseWithAnimationAsync();
    }
}
