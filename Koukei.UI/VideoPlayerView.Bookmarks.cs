using System;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Video;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private IVideoPreferences VideoFiles => App.Services.GetRequiredService<IVideoPreferences>();
    private string VideoText(string name) => _resourceLoader.GetString("Video" + name);

    private void PrepareBookmarks(Guid session)
    {
        BookmarkMenu.Items.Clear();
        var media = _playbackCoordinator.LocalVideo(session);
        SkipPartsItem.IsEnabled = BookmarkMenu.IsEnabled = CanSeekCurrentMedia() && media != null && !_isMiniMode;
        if (!BookmarkMenu.IsEnabled || media == null) return;
        MenuFlyoutItem Command(string label, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = VideoText(label) };
            item.Click += (_, _) => RunVideoDialog(session, action);
            return item;
        }
        var file = media.FilePath;
        BookmarkMenu.Items.Add(Command("SavePoint", () =>
            EditBookmarkAsync(session, file, new("", _playbackState.Position, null))));
        var loop = Command("SaveRange", () => _loopA is { } a && _loopB is { } b
            ? EditBookmarkAsync(session, file, new("", a, b)) : Task.CompletedTask);
        loop.IsEnabled = _loopB.HasValue;
        BookmarkMenu.Items.Add(loop);
        var markers = VideoFiles.Read(file).Bookmarks ?? [];
        if (markers.Length > 0) BookmarkMenu.Items.Add(new MenuFlyoutSeparator());
        foreach (var marker in markers.OrderBy(m => m.Start))
        {
            var row = new MenuFlyoutSubItem { Text = $"{BookmarkTime(marker)}  {marker.Name}" };
            var play = Command(marker.End == null ? "VisitPoint" : "PlayRange", () =>
                marker.End == null ? JumpAsync(marker.Start, expected: session) : SetLoopAsync(marker.Start, marker.End));
            play.IsEnabled = marker.InRange(_playbackState.Duration);
            row.Items.Add(play);
            row.Items.Add(Command("RenamePoint", () => EditBookmarkAsync(session, file, marker, existing: true)));
            row.Items.Add(Command("RemovePoint", () => EditBookmarkAsync(session, file, marker, existing: true, remove: true)));
            BookmarkMenu.Items.Add(row);
        }
    }

    private static string BookmarkTime(VideoBookmark marker) => marker.End is { } end
        ? $"{PreciseTime(marker.Start)} – {PreciseTime(end)}" : PreciseTime(marker.Start);

    private void RunVideoDialog(Guid session, Func<Task> action) => DispatcherQueue.TryEnqueue(async () =>
    {
        if (_isClosed || _isClosing || session != _player.SessionId || _shortcutDialogOpen) return;
        _shortcutDialogOpen = true;
        try { await ExecutePlaybackCommandAsync(action); }
        finally
        {
            _shortcutDialogOpen = false;
            if (_isWindowActive && session == _player.SessionId && !_isMiniMode && !_isClosed && !_isClosing)
                PlayerMoreButton.Focus(FocusState.Programmatic);
        }
    });

    private ContentDialog VideoDialog(string title, object body) => new()
    {
        XamlRoot = XamlRoot, RequestedTheme = ElementTheme.Dark,
        Title = VideoText(title), Content = body, PrimaryButtonText = VideoText("SaveChange"),
        CloseButtonText = _resourceLoader.GetString("PlayerSettings_Cancel"),
        DefaultButton = ContentDialogButton.Primary
    };

    private async Task EditBookmarkAsync(Guid session, string file, VideoBookmark point, bool existing = false, bool remove = false)
    {
        var name = new TextBox { Header = BookmarkTime(point), Text = point.Name, MaxLength = 100,
            PlaceholderText = VideoText("PointName") };
        var dialog = VideoDialog(existing ? "RenamePoint" : point.End == null ? "SavePoint" : "SaveRange", name);
        if (remove)
        {
            dialog.Title = dialog.PrimaryButtonText = VideoText("RemovePoint");
            dialog.Content = $"{BookmarkTime(point)}  {point.Name}";
            dialog.DefaultButton = ContentDialogButton.Close;
        }
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || session != _player.SessionId) return;
        var prefs = VideoFiles.Read(file);
        var points = (prefs.Bookmarks ?? []).ToList();
        if (existing && !points.Remove(point)) return;
        if (!remove)
        {
            var label = name.Text.Trim();
            var updated = point with { Name = label.Length == 0 ? VideoText(point.End == null ? "Point" : "Range") : label };
            if (!points.Contains(updated)) points.Add(updated);
        }
        VideoFiles.Save(file, prefs with { Bookmarks = points.Count > 0 ? points.ToArray() : null });
    }

    private void SkipParts_Click(object sender, RoutedEventArgs args)
    {
        var session = _player.SessionId;
        RunVideoDialog(session, () => EditSkipAsync(session));
    }

    private async Task EditSkipAsync(Guid session)
    {
        var media = _playbackCoordinator.LocalVideo(session);
        if (media == null) return;
        var rule = _playbackCoordinator.SkipFor(session) ?? new VideoSkip(0, 0);
        var key = LocalMediaFiles.SeriesKey(media.FilePath);
        var intro = new TextBox { Header = VideoText("Opening"), Text = PreciseTime(rule.Intro) };
        var outro = new TextBox { Header = VideoText("Ending"), Text = PreciseTime(rule.Outro) };
        var series = new CheckBox { Content = VideoText("SameSeason"), Visibility = key == null ? Visibility.Collapsed : Visibility.Visible,
            IsChecked = key != null && VideoFiles.Read(media.FilePath).Skip == null };
        var content = new StackPanel { Spacing = 8, Children =
        {
            new TextBlock { Text = VideoText("SkipHelp"), TextWrapping = TextWrapping.Wrap }, intro, outro, series
        } };
        var dialog = VideoDialog("SkipParts/Text", new ScrollViewer { Content = content, MaxHeight = 340 });
        dialog.SecondaryButtonText = VideoText("DisableSkip");
        var duration = _playbackState.Duration;
        VideoSkip? Read() => PlaybackTime.TryParse(intro.Text, duration, out var a) &&
            PlaybackTime.TryParse(outro.Text, duration, out var b) && a + b < duration ? new(a, b) : null;
        intro.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = Read() != null;
        outro.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = Read() != null;
        dialog.IsPrimaryButtonEnabled = Read() != null;
        var result = await dialog.ShowAsync();
        if (session != _player.SessionId || result == ContentDialogResult.None) return;
        var chosen = result == ContentDialogResult.Secondary ? new VideoSkip(0, 0) : Read();
        if (chosen != null) _playbackCoordinator.SetSkip(session, chosen, series.IsChecked == true);
    }

    private void CheckEnding(VideoPlaybackState previous, VideoPlaybackState state)
    {
        if (state.SessionId != previous.SessionId || state.IsPaused || previous.IsPaused ||
            state.Status != VideoPlaybackStatus.Playing || !state.IsSeekable || _isSeeking || _miniSeeking ||
            _loopA != null || _playbackCoordinator.SkipFor(state.SessionId) is not { } rule ||
            !rule.Crossed(previous.Position, state.Position, state.Duration, state.Speed)) return;
        _ = ExecutePlaybackCommandAsync(() => _playbackCoordinator.SeekAbsoluteAsync(state.Duration, state.SessionId));
    }
}
