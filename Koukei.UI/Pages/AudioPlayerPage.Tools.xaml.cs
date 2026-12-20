using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using KoukeiSonar.Exchange;
using Microsoft.UI.Xaml.Controls;
using Command = Koukei.UI.Services.ShortcutAction;

namespace Koukei.UI.Pages;

public sealed partial class AudioPlayerPage
{
    private string Label(string key) => _resources.GetString("Video" + key);

    private static string CueTime(double seconds)
    {
        var ms = (long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
        return FormattableString.Invariant($"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00}.{ms % 1000:000}");
    }

    private static string PointPath(PlaybackQueueItem item) => Path.Combine(DataLocationHelper.UserDataLocation,
        "MusicBookmarks", AudioLyricsPreferenceStore.TrackKey(item.FilePath, item.Cue));

    private static VideoBookmark[] Points(string path) => !File.Exists(path) ? [] :
        JsonSerializer.Deserialize<VideoBookmark[]>(File.ReadAllBytes(path), JsonSerializerOptions.Web) ?? [];

    private void AddMusicTools()
    {
        var enabled = _session.CanSeek;
        var id = _session.State.SessionId;
        MenuFlyoutItem Tool(string key, Command action, bool available) =>
            MenuItem(key, () => { if (id == _session.State.SessionId) _ = RunMusicToolAsync(action); }, available, action);
        MoreMenu.Items.Add(Tool("Jump", Command.JumpToTime, enabled));
        var range = Tool("Range", Command.EditMusicLoop, enabled);
        var active = _session.MusicRange;
        if (active is { } span) range.Text += $"  {FormatTime(span.Start)} – {FormatTime(span.End)}";
        MoreMenu.Items.Add(range);
        if (_session.HasLyricLoop) MoreMenu.Items.Add(Tool("CancelRange", Command.LoopCancel, true));
        var menu = new MenuFlyoutSubItem { Text = T("Points"), IsEnabled = enabled };
        MoreMenu.Items.Add(menu);
        if (!enabled || _queue.Snapshot.CurrentItem is not { } media) return;
        menu.Items.Add(Tool("Point", Command.SaveMusicPoint, true));
        if (active is { } loop)
            menu.Items.Add(MenuItem("SaveRange", () => _ = _session.RunAsync(() =>
                EditPointAsync(id, media, new("", loop.Start, loop.End)))));
        try
        {
            foreach (var mark in Points(PointPath(media)))
            {
                if (mark == null || !mark.InRange(_session.State.Duration)) continue;
                string time = FormatTime(mark.Start) + (mark.End is { } b ? " – " + FormatTime(b) : "");
                var row = new MenuFlyoutSubItem { Text = $"{time}   {mark.Name}" };
                void Add(string key, Func<Task> run)
                {
                    var choice = new MenuFlyoutItem { Text = Label(key) };
                    choice.Click += async (_, _) => { if (id == _session.State.SessionId) await _session.RunAsync(run); };
                    row.Items.Add(choice);
                }
                Add("VisitPoint", () => mark.End is { } end ? LoopMusicAsync(id, mark.Start, end) : _session.SeekAsync(mark.Start));
                Add("RenamePoint", () => EditPointAsync(id, media, mark, existing: true));
                Add("RemovePoint", () => EditPointAsync(id, media, mark, existing: true, remove: true));
                menu.Items.Add(row);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            _session.ReportError(error);
        }
    }

    private async Task EditPointAsync(Guid id, PlaybackQueueItem item, VideoBookmark mark, bool existing = false, bool remove = false)
    {
        if (id != _session.State.SessionId || !mark.InRange(_session.State.Duration)) return;
        var name = new TextBox { Header = Label("PointName"), Text = mark.Name, MaxLength = 128 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = remove ? T("BookmarkDelete") : Label(existing ? "RenamePoint" : "SavePoint"),
            PrimaryButtonText = Label(remove ? "RemovePoint" : "SaveChange"),
            CloseButtonText = _resources.GetString("PlayerSettings_Cancel"),
            DefaultButton = remove ? ContentDialogButton.Close : ContentDialogButton.Primary,
            Content = remove ? $"{CueTime(mark.Start)}   {mark.Name}" : name
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || id != _session.State.SessionId) return;
        var path = PointPath(item);
        var points = Points(path).ToList();
        if (existing && !points.Remove(mark)) return;
        if (!remove) points.Add(mark with { Name = name.Text.Trim() });
        await PlaybackExchange.WriteAsync(path, points.Distinct().OrderBy(p => p.Start).ToArray());
    }

    private async Task LoopMusicAsync(Guid session, double start, double end)
    {
        if (session != _session.State.SessionId) return;
        await _session.SetMusicRangeAsync(session, start, end);
        if (_session.State.SessionId == session) ClearLoopStatus();
    }

    internal Task RunMusicToolAsync(Command action) => _session.RunAsync(async () =>
    {
        var state = _session.State;
        var id = state.SessionId;
        if (action == Command.LoopCancel)
        {
            await _session.SetLyricLoopAsync(id, null);
            if (id == _session.State.SessionId) ClearLoopStatus();
            return;
        }
        if (!_session.CanSeek || _queue.Snapshot.CurrentItem is not { } item) return;
        if (action == Command.SaveMusicPoint)
        {
            await EditPointAsync(id, item, new("", _session.Position, null));
            return;
        }
        var range = action == Command.EditMusicLoop;
        var previous = range ? _session.MusicRange : null;
        var start = new TextBox { Text = CueTime(previous?.Start ?? _session.Position), Header = range ? Label("LoopStart") : T("Jump") };
        var end = new TextBox { Text = previous is { } p ? CueTime(p.End) : "", Header = Label("LoopEnd") };
        var fields = new StackPanel { Spacing = 12 };
        fields.Children.Add(new TextBlock { Text = Label("TimeFormat"), TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap });
        fields.Children.Add(start);
        if (range) fields.Children.Add(end);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = T(range ? "Range" : "Jump"), Content = fields,
            PrimaryButtonText = Label(range ? "LoopApply" : "Go"), CloseButtonText = _resources.GetString("PlayerSettings_Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        void Validate() => dialog.IsPrimaryButtonEnabled = range
            ? PlaybackTime.TryParseRange(start.Text, end.Text, state.Duration, out _, out _)
            : PlaybackTime.TryParse(start.Text, state.Duration, out _);
        start.TextChanged += (_, _) => Validate();
        end.TextChanged += (_, _) => Validate();
        Validate();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || id != _session.State.SessionId) return;
        if (range && PlaybackTime.TryParseRange(start.Text, end.Text, state.Duration, out var a, out var b))
            await LoopMusicAsync(id, a, b);
        else if (!range && PlaybackTime.TryParse(start.Text, state.Duration, out var seconds)) await _session.SeekAsync(seconds);
    });
}
