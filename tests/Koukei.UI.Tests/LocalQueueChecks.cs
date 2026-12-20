using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Audio;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Koukei.Video;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    internal async Task VerifyLocalQueueAsync(string[] audio)
    {
        await UntilAsync(() => Root.ActualWidth > 0, "shell ready");
        await SetTestSizeAsync(1280, 800);
        var folder = Path.GetDirectoryName(audio[0])!;
        var offline = Path.Combine(folder, "Offline.wav");
        var playlist = Path.Combine(folder, "queue.m3u8");
        LocalPlaylist.Write(playlist, new[] { audio[1], offline, audio[1] });
        await _options.UpdateAsync(o => o with { RestoreQueue = true });
        await PlayLocalAsync(new[] { playlist }, append: true);
        await UntilAsync(() => _player.PlaybackQueue.Count == 3 && _queueRows.Length == 3, "imported rows");
        var first = _player.PlaybackQueue.First();
        var last = _player.PlaybackQueue.Last();
        Check(first.QueueEntryId != last.QueueEntryId && first.FilePath == last.FilePath &&
            _player.PlaybackQueue[1].IsOffline, "playlist keeps offline files and duplicate occurrences");
        await PlayQueueEntryAsync(last.QueueEntryId);
        await UntilAsync(() => _audio.State.Status == AudioPlaybackStatus.Playing, "duplicate playing");
        await _player.SetPausedAsync(true);
        SaveLocalQueue();
        var paths = ReadState<string[]>("queue")!;
        var context = ReadState<LocalQueueContext>("queue-context")!;
        Check(context.Index == 2 && paths.Length == 3, "current occurrence saved");
        ReturnFromAudioPlayer();
        await _player.ClearQueueAsync();
        await UntilAsync(() => Queue.Items.Count == 0, "previous queue removed");
        WriteState("queue", paths);
        WriteState("queue-context", context);
        await PlayLocalAsync(paths, append: true, restore: true);
        await UntilAsync(() => _resumeEntryId != null && Queue.Items.Count == 3, "restore without activation");
        var target = _player.PlaybackQueue.Last().QueueEntryId;
        Check(_resumeEntryId == target && _player.Snapshot.CurrentItem == null &&
            ReadState<string[]>("queue")!.SequenceEqual(paths), "restored third item silently and preserved offline paths");
        await Task.Delay(300);
        await CaptureShellAsync("queue-restored");
        File.Copy(audio[2], offline);
        await ReconnectAsync();
        Check(!_player.PlaybackQueue[1].IsOffline, "reconnect resolves missing file");
        Continue_Click(ContinueButton, null!);
        await UntilAsync(() => _player.Snapshot.QueueEntryId == target && _audio.State.Status == AudioPlaybackStatus.Playing,
            "hero continues correct occurrence");
        await _player.SetPausedAsync(true);
        var snapshot = _player.Snapshot;
        var lyrics = Path.ChangeExtension(audio[0], ".lrc");
        await OpenDroppedFilesAsync(new[] { lyrics }, snapshot);
        var store = App.Services.GetRequiredService<AudioLyricsPreferenceStore>();
        Check((await store.GetAsync(audio[1])).PreferredLyricsPath == lyrics, "dropped lyrics preference round trip");
        Check(_player.Snapshot.SessionId == snapshot.SessionId, "dropping lyrics preserves session");
        Check(DispatchMusicShortcut(new(0xBB, ShortcutModifiers.Ctrl), source: Root), "music faster command");
        await UntilAsync(() => Math.Abs(_audio.State.Speed - 1.05) < .001, "music fine speed applied");
        Check(DispatchMusicShortcut(new('0', ShortcutModifiers.Ctrl), source: Root), "music speed reset");
        await UntilAsync(() => Math.Abs(_audio.State.Speed - 1) < .001, "music reset applied");
        await PlayLocalAsync(new[] { playlist }, append: true);
        Check(_player.PlaybackQueue.Count == 6 && _player.Snapshot.SessionId == snapshot.SessionId, "playlist appended in place");
        await SetTestSizeAsync(480, 520);
        ContentDialog? Dialog() => VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)
            .Select(p => p.Child as ContentDialog ?? FindChild<ContentDialog>(p.Child)).FirstOrDefault(d => d != null);
        SearchQueue();
        await UntilAsync(() => Dialog()?.Content is StackPanel, "search dialog opened");
        var search = Dialog()!;
        Check(search.ActualTheme == Root.ActualTheme, "search follows application theme");
        var panel = (StackPanel)search.Content;
        var input = panel.Children.OfType<TextBox>().Single();
        var list = panel.Children.OfType<ListView>().Single();
        input.Text = "offline";
        await UntilAsync(() => list.Items.Count == 2 && list.ActualWidth > 0, "search finds both occurrences");
        Check(((QueueSearchRow)list.Items[1]).Id == _player.PlaybackQueue[4].QueueEntryId, "search preserves queue identity");
        await Task.Delay(280);
        await CaptureShellAsync("queue-search", search);
        search.Hide();
        await UntilAsync(() => Dialog() == null, "search dismissed");
        var launch = LocalLaunch.Parse($"\"{Environment.ProcessPath}\" --enqueue \"C:\\My Music\\a.flac\" \"D:\\歌\\b.mp3\"");
        Check(launch.Append && launch.Paths.SequenceEqual(new[] { @"C:\My Music\a.flac", @"D:\歌\b.mp3" }), "quoted launch paths and --enqueue");
        var edit = EditQueueAsync(Root);
        await UntilAsync(() => Dialog()?.Content is StackPanel, "batch editor");
        var editing = Dialog()!;
        Check(editing.ActualTheme == Root.ActualTheme, "queue editor follows application theme");
        var rows = ((StackPanel)editing.Content).Children.OfType<ListView>().Single();
        await UntilAsync(() => rows.ActualWidth > 0 && rows.Items.Count == 6, "virtualized editor rows");
        rows.SelectedItems.Add(rows.Items[0]);
        rows.SelectedItems.Add(rows.Items[2]);
        Check(rows.SelectedItems.Count == 2 && rows.CanReorderItems, "multi-selection and drag enabled");
        await Task.Delay(250);
        await CaptureShellAsync("queue-edit", editing);
        editing.Hide();
        await edit;
        Check(_player.PlaybackQueue.Count == 6 && _player.Snapshot.SessionId == snapshot.SessionId, "cancel queue edit preserves playback");
        var speedTask = PlaybackSpeedMenu.EditAsync(Root, 1.15);
        await UntilAsync(() => Dialog()?.Content is NumberBox, "custom speed dialog");
        var speed = Dialog()!;
        var editor = (NumberBox)speed.Content;
        Check(editor.SmallChange == .05 && editor.Minimum == .25 && editor.Maximum == 4, "fine speed range");
        await Task.Delay(280);
        await CaptureShellAsync("queue-speed", speed);
        speed.Hide();
        Check(await speedTask == null, "dismiss keeps prior speed");
        await _options.UpdateAsync(o => o with { RestoreQueue = false });
        Check(!File.Exists(StatePath("queue")) && !File.Exists(StatePath("queue-context")), "queue opt-out clears both files");
        await SetTestSizeAsync(1280, 800);
        await VerifyCueTracksAsync(audio[2]);
        if (Environment.GetEnvironmentVariable("KOUKEI_EXCLUSIVE_SPLICE") == "1" &&
            Environment.GetEnvironmentVariable("KOUKEI_HIRES_FIXTURES") is { Length: > 0 } fixtures &&
            Environment.GetEnvironmentVariable("KOUKEI_HIRES_DEVICE") is { Length: > 0 } device)
            await VerifyDsdOutputAsync(fixtures, device);
        var source = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!, "seek-resume.mkv");
        var video = Path.Combine(folder, "Show.S01E01.First.mkv");
        var sequel = Path.Combine(folder, "Show.S01E02.Next.mkv");
        File.Copy(source, video);
        var preferences = App.Services.GetRequiredService<IVideoPreferences>();
        var bookmark = new VideoBookmark("Test", 3.25, 4.5);
        preferences.Save(video, new() { Skip = new(2.25, 0), Bookmarks = [bookmark] });
        await PlayLocalAsync(new[] { video });
        await UntilAsync(() => _player.Snapshot.Video is { Status: VideoPlaybackStatus.Playing }, "video playing");
        await UntilAsync(() => _player.Snapshot.Video?.Position is >= 2.2 and < 4, "intro skipped", 1500);
        Check(preferences.Read(video).Bookmarks?.Single() == bookmark, "saved range restored with intro");
        await _player.SetPausedAsync(true);
        var before = _player.Snapshot;
        var subtitle = Path.Combine(folder, "dropped.srt");
        File.WriteAllText(subtitle, "1\n00:00:00,000 --> 00:00:05,000\nKoukei\n");
        await OpenDroppedFilesAsync(new[] { subtitle }, before);
        await _videoView!.CheckDropAsync(subtitle);
        await SetTestSizeAsync(480, 520);
        await _videoView.CheckEditorsAsync(subtitle, CaptureDialogAsync);
        await SetTestSizeAsync(1280, 800);
        Check(_player.Snapshot.SessionId == before.SessionId && _player.Snapshot.Video?.IsPaused == true,
            "subtitle load preserves video session and pause");
        var session = _player.Snapshot.SessionId;
        _player.SetSkip(session, new(3.25, 0), true);
        Check(preferences.Read(video).Skip == null && preferences.Read(LocalMediaFiles.SeriesKey(sequel)!).Skip?.Intro == 3.25,
            "same series uses shared intro independently of track preferences");
        var duration = _player.Snapshot.Video!.Duration;
        _player.SetSkip(session, new(0, 4), false);
        Check(preferences.Read(video).Bookmarks?.Single() == bookmark && preferences.Read(video).Skip?.Outro == 4,
            "editing credits retains saved bookmarks");
        await _player.SeekAbsoluteAsync(duration - 5.5, session);
        await UntilAsync(() => _player.Snapshot.Video?.Position >= duration - 5.6, "near credits");
        await _player.SetPausedAsync(false, session);
        await UntilAsync(() => _player.Snapshot.Video is null or { Status: VideoPlaybackStatus.Stopped } ||
            _player.Snapshot.Video.Position > duration - .25, "end before credits", 3500);
        Check(true, "outro skip reaches end before natural EOF");
        File.Copy(source, sequel);
        await PlayLocalAsync(new[] { sequel });
        await UntilAsync(() => _player.Snapshot.Video?.Position is >= 3.2 and < 5, "series intro applied", 1500);
        Check(_player.SkipFor(_player.Snapshot.SessionId) == new VideoSkip(3.25, 0),
            "episode override did not affect next episode");
        await VideoPlayerView.CloseCurrentAsync();

        async Task CaptureDialogAsync(string name, Task open)
        {
            await UntilAsync(() => Dialog()?.ActualWidth > 0, name);
            var dialog = Dialog()!;
            Check(!string.IsNullOrWhiteSpace(dialog.Title?.ToString()) && dialog.PrimaryButtonText.Length > 0,
                name + " has localized controls");
            await Task.Delay(270);
            await CaptureShellAsync(name, dialog);
            dialog.Hide();
            await open;
            await UntilAsync(() => Dialog() == null, name + " dismissed");
        }
    }

    private async Task VerifyDsdOutputAsync(string folder, string device)
    {
        var audio = App.Services.GetRequiredService<MpvAudioPlaybackService>();
        var original = audio.OutputPreferences;
        var endpoint = (await audio.GetOutputDevicesAsync()).Single(d => d.Name.Contains(device, StringComparison.OrdinalIgnoreCase));
        await _player.StopAllAsync();
        try
        {
            await audio.SetOutputPreferencesAsync(new(endpoint.Id, AudioOutputMode.Exclusive));
            await PlayLocalAsync(new[] { Path.Combine(folder, "dsd256.dsf") });
            await UntilAsync(() => _audio.State.Status == AudioPlaybackStatus.Playing, "DSD256 playing");
            await _player.SetPausedAsync(true);
            await SetTestSizeAsync(480, 520);
            var page = (Pages.AudioPlayerPage)AudioFrame.Content;
            var showing = page.OpenTestAudioInfoAsync();
            ContentDialog? Info() => VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)
                .Select(p => p.Child as ContentDialog ?? FindChild<ContentDialog>(p.Child)).FirstOrDefault(d => d != null);
            await UntilAsync(() => Info()?.ActualWidth > 0, "DSD audio info");
            var dialog = Info()!;
            var conversion = string.Format(_resources.GetString("AudioOutput_DsdToPcm"), "DSD256", 1411200, 352800);
            Check(audio.Output.EffectiveMode == AudioOutputMode.Exclusive &&
                dialog.Content is ScrollViewer { Content: TextBlock text } &&
                text.Text.Contains("11289600 Hz · 1 bit") && text.Text.Contains(conversion),
                "DSD original precision, decoder and exclusive PCM rate");
            await Task.Delay(270);
            await CaptureShellAsync("dsd-output", dialog);
            dialog.Hide();
            await showing;
            await page.VerifyDsdFlyoutAsync(conversion);
            if (Environment.GetEnvironmentVariable("KOUKEI_DOP_CHECK") is { Length: > 0 })
            {
                using var devices = new WindowsAudioOutputDeviceCatalog();
                bool supported = DsdAudio.Routes.Any(r => devices.SupportsCarrier(endpoint.Id, 705600, DsdAudio.ValidBits(r)));
                await page.VerifyDopSelectionAsync(supported);
                Check(audio.Output.IsDoP == supported && audio.Output.DsdFallback != supported &&
                    audio.Output.ApiOutput?.SampleRate == (supported ? 705600 : 352800) &&
                    _audio.State.Status == AudioPlaybackStatus.Paused, "DSD256 remains paused across output change");
                await SetTestSizeAsync(1280, 800);
                await CaptureShellAsync(supported ? "dop-active" : "dop-fallback", page);
            }
        }
        finally
        {
            await _player.StopAllAsync();
            await audio.SetOutputPreferencesAsync(original);
            await SetTestSizeAsync(1280, 800);
        }
    }

    private async Task VerifyCueTracksAsync(string path)
    {
        var sheet = Path.ChangeExtension(path, ".cue");
        File.WriteAllText(sheet, $"""
            PERFORMER "Koukei"
            TITLE "Live"
            FILE "{Path.GetFileName(path)}" WAVE
              TRACK 01 AUDIO
                TITLE "Prelude"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Finale"
                INDEX 01 00:02:00
            """);
        File.WriteAllText(Path.ChangeExtension(path, ".lrc"), "[00:00]Prelude\n[00:02]Finale\n[00:07]Second phrase");
        await _options.UpdateAsync(o => o with { Gapless = true });
        await PlayLocalAsync(new[] { sheet });
        await UntilAsync(() => _audio.State.Status == AudioPlaybackStatus.Playing && _audio.State.Duration == 2, "cue first");
        var second = _player.PlaybackQueue[1];
        Check(_player.PlaybackQueue.Count == 2 && second.Title == "Finale" && second.Artist == "Koukei" &&
            second.Album == "Live", "cue sheet expands named cuts");
        var mpv = App.Services.GetRequiredService<MpvAudioPlaybackService>();
        Check(mpv.Continuity(_audio.State.SessionId) == MpvAudioPlaybackService.ContinuityStatus.Timeline,
            "adjacent cue cuts share decoder timeline");
        await _player.SetPausedAsync(true);
        var page = (Pages.AudioPlayerPage)AudioFrame.Content;
        await UntilAsync(() => page.IsLoaded && page.ActualWidth > 0, "cue page ready");
        await page.VerifyCueLyricsAsync("Prelude", 1);
        await page.VerifyLyricLoopAsync(0, 0, 2);
        var showing = page.OpenTestAudioInfoAsync();
        ContentDialog? Info() => VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)
            .Select(p => p.Child as ContentDialog ?? FindChild<ContentDialog>(p.Child)).FirstOrDefault(d => d != null);
        await UntilAsync(() => Info()?.ActualWidth > 0, "audio info opened");
        var info = Info()!;
        Check(info.Content is ScrollViewer { Content: TextBlock text } &&
            text.Text.Contains(_resources.GetString("AudioPage_GaplessTimeline")), "audio info reports actual preload state");
        await Task.Delay(270);
        await CaptureShellAsync("cue-output", info);
        info.Hide();
        await showing;
        await _player.SetPausedAsync(false);
        await UntilAsync(() => _player.Snapshot.QueueEntryId == second.QueueEntryId && _audio.State.Duration == 22,
            "automatic cue boundary");
        Check(_audio.State.Position < 1, "cue clock starts at zero after continuous transition");
        await _player.SetPausedAsync(true);
        await _player.SeekAbsoluteAsync(5);
        await UntilAsync(() => Math.Abs(_audio.State.Position - 5) < .1, "relative cue seek");
        Check(_audio.State.Status == AudioPlaybackStatus.Paused, "cue seek retains pause");
        await page.VerifyCueLyricsAsync("Finale", 2);
        await page.VerifyCuePreviewAsync(this);
        var editRange = page.RunMusicToolAsync(ShortcutAction.EditMusicLoop);
        await UntilAsync(() => Info()?.Content is StackPanel, "music range editor");
        var dialog = Info()!;
        Check(dialog.ActualTheme == Root.ActualTheme, "music range follows application theme");
        var fields = ((StackPanel)dialog.Content).Children.OfType<TextBox>().ToArray();
        fields[0].Text = "3.5";
        fields[1].Text = "2";
        await UntilAsync(() => !dialog.IsPrimaryButtonEnabled, "music rejects reversed endpoints");
        fields[1].Text = "6.2";
        await UntilAsync(() => dialog.IsPrimaryButtonEnabled, "music accepts fractional endpoints");
        await CaptureShellAsync("music-range", dialog);
        dialog.Hide();
        await editRange;
        var rangeId = _audio.State.SessionId;
        await _audio.SetMusicRangeAsync(rangeId, 3.5, 6.2);
        await UntilAsync(() => _audio.MusicRange == (3.5, 6.2) && Math.Abs(_audio.State.Position - 3.5) < .1, "music A-B seeks within logical cue");
        await page.RunMusicToolAsync(ShortcutAction.LoopCancel);
        Check(!_audio.HasLyricLoop && _audio.State.Status == AudioPlaybackStatus.Paused, "cancel A-B keeps pause");
        await _player.SeekAbsoluteAsync(5);
        await UntilAsync(() => Math.Abs(_audio.State.Position - 5) < .1, "return to CUE position");
        var pointTask = page.RunMusicToolAsync(ShortcutAction.SaveMusicPoint);
        await UntilAsync(() => Info()?.Content is TextBox, "music bookmark editor");
        Info()!.Hide();
        await pointTask;
        var jumpTask = page.RunMusicToolAsync(ShortcutAction.JumpToTime);
        await UntilAsync(() => Info()?.Content is StackPanel, "music seek dialog");
        Check(((StackPanel)Info()!.Content).Children.OfType<TextBox>().Count() == 1, "single seek target");
        Info()!.Hide();
        await jumpTask;
        var plain = Path.Combine(Path.GetDirectoryName(path)!, "plain.txt");
        File.WriteAllText(plain, "Plain lyrics");
        var beforeDrop = _player.Snapshot;
        await OpenDroppedFilesAsync([plain], beforeDrop);
        await UntilAsync(() => _audio.GetLyrics(App.Services.GetRequiredService<AudioLyricsPreferenceStore>()).Lyrics.Lines.FirstOrDefault()?.Text == "Plain lyrics",
            "dropped TXT loads as plain lyrics");
        Check(_player.Snapshot.SessionId == beforeDrop.SessionId && _audio.State.Status == AudioPlaybackStatus.Paused, "TXT preserves the paused session");
        var manual = Path.Combine(Path.GetDirectoryName(path)!, "only-second.lrc");
        File.WriteAllText(manual, "[00:00]Custom cut");
        await OpenDroppedFilesAsync([manual], _player.Snapshot);
        await page.VerifyCueLyricsAsync("Custom cut", 1);
        var store = App.Services.GetRequiredService<AudioLyricsPreferenceStore>();
        Check((await store.GetAsync(path, second.Cue)).PreferredLyricsPath == manual &&
            (await store.GetAsync(path, _player.PlaybackQueue[0].Cue)).PreferredLyricsPath is null,
            "dragged lyrics saved only for second cue track");
        _player.RepeatMode = AudioRepeatMode.One;
        await _player.PlayPlaylistAsync((PlaybackQueueEntry[])[new(null, "Repeat", path, MediaLibraryItemKind.Audio)
            { Cue = CueSheet.Read(sheet)[0].Track }], 0);
        var session = _audio.State.SessionId;
        await UntilAsync(() => _audio.State.SessionId != session && _audio.State.Duration == 2, "repeat cut");
        Check(_audio.State.Position < 1 && _player.Snapshot.CurrentIndex == 0, "repeat restarts at the cue boundary");
        _player.RepeatMode = AudioRepeatMode.Off;
        var ape = Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("KOUKEI_SMOKE_VIDEO"))!,
            "cue-44100.ape");
        var sidecar = Path.Combine(Path.GetDirectoryName(path)!, "album.cue");
        File.WriteAllText(sidecar, $"""
            FILE "{ape}" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Second cut"
                INDEX 01 00:01:13
              TRACK 03 AUDIO
                INDEX 01 00:02:37
            """);
        await _options.UpdateAsync(o => o with { Gapless = false });
        await PlayLocalAsync(new[] { sidecar });
        var cut = _player.PlaybackQueue[1];
        await PlayQueueEntryAsync(cut.QueueEntryId);
        await UntilAsync(() => _audio.State.Status == AudioPlaybackStatus.Playing &&
            _player.Snapshot.QueueEntryId == cut.QueueEntryId, "selected APE cut playing");
        await _player.SetPausedAsync(true);
        Check(cut.Title == "Second cut" && Math.Abs(_audio.State.Duration - 99d / 75) < .00001 &&
            _audio.State.Position < 1, "standalone APE cut uses relative clock without preloading");
        await _player.SeekAbsoluteAsync(.625);
        await Task.Delay(250);
        Check(_audio.State.Status == AudioPlaybackStatus.Paused && Math.Abs(_audio.State.Position - .625) < .02,
            "paused APE cut retains exact relative seek position");
    }
}

public sealed partial class VideoPlayerView
{
    internal async Task CheckEditorsAsync(string path, Func<string, Task, Task> capture)
    {
        var id = _player.SessionId;
        var file = _playbackCoordinator.LocalVideo(id)!.FilePath;
        await capture("video-bookmark", EditBookmarkAsync(id, file, new("", _playbackState.Position, null)));
        await capture("video-skip", EditSkipAsync(id));
        await capture("video-sync", EditTimingAsync(id, (MpvVideoPlaybackService)_player, path, "Timing"));
        Check(VideoFiles.Read(file).Bookmarks?.Length == 1 && VideoFiles.Read(file).Skip?.Intro == 2.25,
            "dismissing video dialogs preserves settings");
    }

    internal async Task CheckDropAsync(string path)
    {
        Check((await _player.GetTracksAsync()).Any(t => t.Type == VideoTrackType.Subtitle &&
            t.IsSelected && t.ExternalPath == path), "dropped subtitle selected");
        await ExecuteShortcutAsync(ShortcutAction.SpeedDown);
        await UntilAsync(() => Math.Abs(_playbackState.Speed - .95) < .001, "video speed step");
        await ExecuteShortcutAsync(ShortcutAction.SpeedReset);
        await UntilAsync(() => Math.Abs(_playbackState.Speed - 1) < .001, "video speed reset");
        var native = (MpvVideoPlaybackService)_player;
        var session = native.SessionId;
        PrepareBookmarks(session);
        Check(BookmarkMenu.IsEnabled && BookmarkMenu.Items.OfType<MenuFlyoutSubItem>().Single().Text.Contains("Test"),
            "saved loop appears in playback menu");
        var original = File.ReadAllText(path);
        var previous = _playbackState.Position;
        var timing = new SubtitleTiming(0, .5, 5, 6);
        await native.SetTimingAsync(session, path, timing);
        Check(await native.ReadTimingAsync(session, path) == timing &&
            (await native.GetTracksAsync()).Any(t => t.IsSelected && t.ExternalPath == path),
            "subtitle sync preserves the original track path");
        var cue = (await native.GetSubtitleLinesAsync(session, false)).Single();
        Check(Math.Abs(cue.Start - .5) < .01 && Math.Abs(cue.End - 6) < .01, "mpv reads calibrated start and end");
        await native.SetTimingAsync(session, path, SubtitleTiming.Identity);
        Check((await native.GetSubtitleLinesAsync(session, false)).Single().Start == 0 &&
            await native.ReadTimingAsync(session, path) == null && File.ReadAllText(path) == original &&
            Math.Abs(_playbackState.Position - previous) < .1, "reset restores timing and preserves file and position");
    }
}
