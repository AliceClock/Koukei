using Koukei.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private void AddSubtitleCommands(MenuFlyout menu, IReadOnlyList<VideoTrackInfo> tracks, VideoTrackInfo? primary, Guid session)
    {
        var secondary = tracks.FirstOrDefault(t => t.IsSecondary);
        var pair = new SubtitlePair(primary?.Id, secondary?.Id, primary?.SubtitleDelay ?? 0,
            secondary?.SubtitleDelay ?? 0, secondary?.SubtitlePosition ?? _playbackCoordinator.SubtitlePositions(session).SecondaryPosition);
        var subMenu = new MenuFlyoutSubItem { Text = _resourceLoader.GetString("VideoSecondaryTrack"), IsEnabled = primary != null };
        void AddChoice(string name, long? id)
        {
            var choice = new ToggleMenuFlyoutItem { Text = name, IsChecked = id == pair.Secondary };
            choice.Click += async (_, _) =>
            {
                if (pair.Secondary != id)
                    await ExecutePlaybackCommandAsync(() => _playbackCoordinator.ConfigureSubtitlesAsync(
                        session, pair with { Secondary = id }));
            };
            subMenu.Items.Add(choice);
        }
        AddChoice(_resourceLoader.GetString("VideoSecondaryOff"), null);
        for (var i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            if (track.Id != pair.Primary) AddChoice(FormatTrackName(track, i + 1), track.Id);
        }
        var add = new MenuFlyoutItem { Text = _resourceLoader.GetString("VideoAddSecondary") };
        add.Click += async (_, _) => await PickAndAddExternalTrackAsync(VideoTrackType.Subtitle, session, pair);
        subMenu.Items.Add(new MenuFlyoutSeparator());
        subMenu.Items.Add(add);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(subMenu);
        AddPlacementCommands(menu, primary, secondary, session);
        if (secondary != null && primary != null)
        {
            var swap = new MenuFlyoutItem { Text = _resourceLoader.GetString("VideoSwapSubtitles") };
            swap.Click += async (_, _) => await ExecutePlaybackCommandAsync(() =>
                _playbackCoordinator.ConfigureSubtitlesAsync(session,
                    new(secondary.Id, primary.Id, pair.SecondaryDelay, pair.PrimaryDelay, pair.SecondaryPosition)));
            var sync = new MenuFlyoutItem { Text = _resourceLoader.GetString("VideoDualSync") };
            sync.Click += (_, _) => DispatcherQueue.TryEnqueue(() =>
                _ = ExecutePlaybackCommandAsync(() => EditSubtitlePairAsync(session, pair)));
            menu.Items.Add(swap);
            menu.Items.Add(sync);
        }
        if (_isMiniMode) return;
        if (_player is ISubtitlePresentation presentation)
        {
            var style = new MenuFlyoutItem { Text = _resourceLoader.GetString("SubSessionStyle"),
                IsEnabled = primary is null || tracks.Any(t => t.IsSelected && t.Codec?.ToLowerInvariant() is not
                    ("hdmv_pgs_subtitle" or "dvd_subtitle" or "dvb_subtitle" or "pgs" or "vobsub")) };
            style.Click += (_, _) => DispatcherQueue.TryEnqueue(() => OpenSubtitleStyle(session, presentation));
            menu.Items.Add(style);
            foreach (var track in tracks.Where(t => t.IsSelected && SubtitleEncodingPreview.Supports(t.ExternalPath)))
            {
                var label = secondary == null ? "SubCodeMenu" : track.IsSecondary ? "SubCodeSecondary" : "SubCodePrimary";
                var encoding = new MenuFlyoutItem { Text = _resourceLoader.GetString(label) };
                encoding.Click += (_, _) => DispatcherQueue.TryEnqueue(() =>
                    OpenSubtitleEncoding(session, presentation, track.ExternalPath!, label));
                menu.Items.Add(encoding);
                if (_player is MpvVideoPlaybackService native)
                {
                    var title = secondary == null ? "Timing" : track.IsSecondary ? "TimingSecondary" : "TimingPrimary";
                    var timing = new MenuFlyoutItem { Text = VideoText(title) };
                    timing.Click += (_, _) => RunVideoDialog(session, () =>
                        EditTimingAsync(session, native, track.ExternalPath!, title));
                    menu.Items.Add(timing);
                }
            }
        }
        var transcript = new MenuFlyoutItem { Text = MoreTranscriptItem.Text,
            KeyboardAcceleratorTextOverride = MoreTranscriptItem.KeyboardAcceleratorTextOverride };
        transcript.Click += Transcript_Click;
        menu.Items.Add(transcript);
    }

    private async Task EditTimingAsync(Guid session, MpvVideoPlaybackService native, string path, string title)
    {
        var saved = await native.ReadTimingAsync(session, path);
        if (session != _player.SessionId || _isClosing || _isClosed) return;
        TextBox Field(string key, double? value) => new()
        {
            Header = VideoText(key), Text = value.HasValue ? PreciseTime(value.Value) : "",
            PlaceholderText = "00:00:00.000"
        };
        var first = Field("FirstCue", saved?.FirstCue);
        var firstVideo = Field("FirstVideo", saved?.FirstVideo);
        var last = Field("LastCue", saved?.LastCue);
        var lastVideo = Field("LastVideo", saved?.LastVideo);
        Grid Pair(TextBox cue, TextBox video)
        {
            Grid.SetColumn(video, 1);
            return new Grid
            {
                ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() },
                Children = { cue, video }
            };
        }
        var content = new StackPanel { Spacing = 12, Children =
        {
            new TextBlock { Text = System.IO.Path.GetFileName(path), TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = VideoText("TimingHelp"), TextWrapping = TextWrapping.Wrap },
            Pair(first, firstVideo), Pair(last, lastVideo)
        } };
        var dialog = VideoDialog(title, new ScrollViewer { MaxHeight = 340, Content = content });
        if (saved != null) dialog.SecondaryButtonText = VideoText("TimingReset");
        var duration = _playbackState.Duration;
        SubtitleTiming? Read()
        {
            if (!PlaybackTime.TryParseRange(first.Text, last.Text, 360000, out var a, out var b) ||
                !PlaybackTime.TryParseRange(firstVideo.Text, lastVideo.Text, duration, out var c, out var d)) return null;
            var timing = new SubtitleTiming(a, c, b, d);
            return timing.Valid ? timing : null;
        }
        foreach (var field in new[] { first, firstVideo, last, lastVideo })
            field.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = Read() != null;
        dialog.IsPrimaryButtonEnabled = Read() != null;
        var result = await dialog.ShowAsync();
        if (session != _player.SessionId || result == ContentDialogResult.None) return;
        var adjustment = result == ContentDialogResult.Secondary ? SubtitleTiming.Identity : Read();
        if (adjustment != null) await native.SetTimingAsync(session, path, adjustment);
    }

    private async Task EditSubtitlePairAsync(Guid session, SubtitlePair pair)
    {
        if (_isClosing || _isClosed || session != _player.SessionId) return;
        NumberBox Input(string label, double value, double min, double max, double step) => new()
        {
            Header = _resourceLoader.GetString(label), Minimum = min, Maximum = max,
            SmallChange = step, Value = value, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline
        };
        var main = Input("VideoPrimaryOffset", pair.PrimaryDelay, -3600, 3600, .1);
        var second = Input("VideoSecondaryOffset", pair.SecondaryDelay, -3600, 3600, .1);
        var position = Input("VideoSecondaryPosition", pair.SecondaryPosition, 0, 100, 1);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ElementTheme.Dark,
            Title = _resourceLoader.GetString("VideoDualSync"),
            Content = new StackPanel { Spacing = 12, Children = { main, second, position,
                new TextBlock { TextWrapping = TextWrapping.Wrap, Text = _resourceLoader.GetString("VideoDualHint") } } },
            PrimaryButtonText = _resourceLoader.GetString("VideoApplyPair"),
            CloseButtonText = _resourceLoader.GetString("PlayerSettings_Cancel")
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || session != _player.SessionId) return;
        await _playbackCoordinator.ConfigureSubtitlesAsync(session, pair with
        {
            PrimaryDelay = double.IsFinite(main.Value) ? main.Value : pair.PrimaryDelay,
            SecondaryDelay = double.IsFinite(second.Value) ? second.Value : pair.SecondaryDelay,
            SecondaryPosition = double.IsFinite(position.Value) ? (int)Math.Round(position.Value) : pair.SecondaryPosition
        });
    }
}
