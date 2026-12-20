using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.UI.Services;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI.Pages;

public sealed partial class AudioPlayerPage
{
    internal Task VerifyCueLyricsAsync(string first, int count) =>
        UntilAsync(() => !_model.IsLoading && _lines.Count == count &&
            _lines[0].Text == first && _lines[0].Timestamp == TimeSpan.Zero &&
            (count < 2 || _lines[1].Timestamp == TimeSpan.FromSeconds(5)),
            $"CUE lyrics on track clock: {first}");

    internal async Task VerifyCuePreviewAsync(MainWindow host)
    {
        var editing = EditEncodingAsync(_model.SidecarPath!);
        await UntilAsync(() => _encodingDialog is { ActualWidth: > 0, IsPrimaryButtonEnabled: true }, "album preview ready");
        var dialog = _encodingDialog!;
        var panel = (StackPanel)((ScrollViewer)dialog.Content).Content;
        var sample = panel.Children.OfType<TextBlock>().Last().Text;
        Check(sample.StartsWith("Finale", StringComparison.Ordinal) && !sample.Contains("Prelude"),
            "album encoding preview displays the current cue track");
        await Task.Delay(270);
        await host.CaptureShellAsync("music-cue-preview", dialog);
        dialog.Hide();
        await editing;
    }

    internal async Task VerifyLyricToolsAsync(MainWindow host)
    {
        await _queue.SetPausedAsync(true);
        await _queue.SeekAbsoluteAsync(9);
        await UntilAsync(() => _session.State.Status == AudioPlaybackStatus.Paused &&
            Math.Abs(_session.Position - 9) < .01 && CanTimeLyrics, "paused at second lyric");
        var session = _session.State.SessionId;
        async Task InvokeLineAsync(int index, string key)
        {
            var menu = CreateLineMenu(index);
            var item = menu.Items.OfType<MenuFlyoutItem>().Single(i => i.Text == T(key));
            menu.ShowAt(LyricsList);
            await UntilAsync(() => menu.IsOpen && item.ActualWidth > 0, $"line menu {key}");
            ((IInvokeProvider)new MenuFlyoutItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => !menu.IsOpen && !_model.IsSaving, $"line command {key}");
        }
        await InvokeLineAsync(2, "AlignSelected");
        Check(Math.Abs(_model.Preferences.OffsetMilliseconds + 7000) <= 10 &&
            Math.Abs(_session.Position - 9) < .01, "align a non-current line without seeking");
        AdjustLyrics(ShortcutAction.LyricsReset);
        await UntilAsync(() => !_model.IsSaving && _activeLine == 1, "reset single line correction");
        await InvokeLineAsync(1, "CalibrationStart");
        Check(_firstPoint is { } anchor && Math.Abs(anchor.Position - 9) < .01 &&
            LyricsSourceText.Text == string.Format(T("CalibrationStarted"), FormatTime(anchor.Position)),
            $"first timing point shown ({LyricsSourceText.Text})");
        await _queue.SeekAbsoluteAsync(17.5);
        await UntilAsync(() => Math.Abs(_session.Position - 17.5) < .01, "second playback position");
        await InvokeLineAsync(2, "CalibrationEnd");
        Check(!_firstPoint.HasValue && Math.Abs(_model.Preferences.Rate - 1.0625) < .003 &&
            Math.Abs(_model.Preferences.OffsetMilliseconds - 500) < 30 && _session.State.SessionId == session,
            "two point sync changes lyric clock only");
        await host.CaptureShellAsync("music-calibrated");
        AdjustLyrics(ShortcutAction.LyricsReset);
        await UntilAsync(() => !_model.IsSaving && _model.Preferences.Rate == 1 &&
            _model.Preferences.OffsetMilliseconds == 0, "reset both timing parameters");

        var file = _model.SidecarPath!;
        await host.SetTestSizeAsync(480, 520);
        var editing = EditEncodingAsync(file);
        await UntilAsync(() => _encodingDialog is { ActualWidth: > 0, IsPrimaryButtonEnabled: true }, "encoding preview ready");
        var dialog = _encodingDialog!;
        var panel = (StackPanel)((ScrollViewer)dialog.Content).Content;
        var selector = panel.Children.OfType<ComboBox>().Single();
        selector.SelectedIndex = (int)AudioLyricsEncoding.Utf8;
        await UntilAsync(() => dialog.IsPrimaryButtonEnabled &&
            panel.Children.OfType<TextBlock>().Last().Text.Contains("第二行"), "UTF-8 preview contains the original lyrics");
        await Task.Delay(270);
        await host.CaptureShellAsync("music-encoding", dialog);
        dialog.Hide();
        await editing;
        Check(await _preferences.GetEncodingAsync(file) == AudioLyricsEncoding.Auto &&
            _session.State.SessionId == session && _session.State.Status == AudioPlaybackStatus.Paused,
            "cancelling preview preserves encoding and paused playback");
        await host.SetTestSizeAsync(1280, 800);
        await VerifyReadingAsync(host);
        await _queue.SeekAbsoluteAsync(9);
        await _queue.SetPausedAsync(false);
    }

    private async Task VerifyReadingAsync(MainWindow host)
    {
        var file = Path.Combine(Path.GetDirectoryName(_model.Path!)!, "Enhanced.lrc");
        File.WriteAllText(file, "[00:05.00]<00:05.00>朝<00:05.50>の<00:06.00>光<00:06.50>\n[00:10.00]夜の光\n[00:22.50]Final line");
        File.WriteAllText(Path.ChangeExtension(file, ".zh.lrc"), "[00:05.05]清晨的光\n[00:10.00]夜晚的光");
        File.WriteAllText(Path.ChangeExtension(file, ".romaji.lrc"), "[00:05.00]asa no hikari\n[00:10.00]yoru no hikari");
        await _model.ChangeSourceAsync(new(file), _model.Generation);
        await UntilAsync(() => _lines.Count == 3 && _lines[0].Romanization == "asa no hikari" &&
            _lines[0].Translation == "清晨的光", "pair translation and romanization with enhanced LRC");
        FollowCurrentLyrics();
        await _queue.SeekAbsoluteAsync(1.2);
        await UntilAsync(() => _countdown == 4, "intro countdown");
        await _queue.SeekAbsoluteAsync(5.75);
        await UntilAsync(() => _activeLine == 0 && _countdown == 0 && LyricsList.ContainerFromIndex(0) != null, "first word line");
        var text = FindChild<TextBlock>(LyricsList.ContainerFromIndex(0), "LyricText")!;
        await UntilAsync(() => _accessibility.HighContrast ? text.TextHighlighters.Count == 0 :
            _lines[0].Progress.End == 2 &&
            (text.Foreground is Microsoft.UI.Xaml.Media.LinearGradientBrush ||
             text.TextHighlighters.SingleOrDefault()?.Ranges.Single().Length == 2), "word progress in real text");
        await UntilAsync(() => text.ActualWidth > 0 && MusicBounds(text).Top >= MusicBounds(LyricsList).Top - 1,
            "visible enhanced lyrics after reloading");
        await Task.Delay(300);
        await host.CaptureShellAsync("music-words");
        if (!_accessibility.HighContrast && Helpers.MotionHelper.AnimationsEnabled)
        {
            var sweep = text.Foreground as Microsoft.UI.Xaml.Media.LinearGradientBrush;
            var midpoint = sweep == null ? -1 : (sweep.StartPoint.X + sweep.EndPoint.X) * text.RenderSize.Width / 2;
            Check(Math.Abs(midpoint - 1.5 * text.FontSize * _uiSettings.TextScaleFactor) < 3,
                $"sweep reaches middle of second CJK glyph at {midpoint}, em={text.FontSize}");
            var image = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await image.RenderAsync(text);
            var buffer = await image.GetPixelsAsync();
            var pixels = new byte[buffer.Length];
            using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
            var last = -1;
            for (int i = 0; i < pixels.Length; i += 4)
                if (pixels[i + 3] > 180 && pixels[i + 2] - pixels[i + 1] > 60)
                    last = Math.Max(last, i / 4 % image.PixelWidth);
            var lit = last / text.XamlRoot.RasterizationScale;
            Check(Math.Abs(lit - midpoint) <= 5, $"rendered sweep reaches {lit:F1} DIP, caret {midpoint:F1}, actual {text.ActualWidth:F1}, rendered {text.RenderSize.Width:F1}, px {image.PixelWidth}");
        }
        var actions = CreateLineMenu(0).Items.OfType<MenuFlyoutItem>().Select(item => item.Text).ToArray();
        Check(new[] { "CopyOriginal", "CopyTranslation", "CopyTranslated", "LoopLine" }.All(key => actions.Contains(T(key))),
            "timed multilingual line exposes copy and practice commands");
        var options = _options.Current;
        await _options.UpdateAsync(value => value with
        {
            ShowTranslation = false, ShowRomanization = false, HighlightLyricWords = false, SmoothLyricScrolling = false
        });
        await UntilAsync(() => _lines[0].TranslationVisibility == Microsoft.UI.Xaml.Visibility.Collapsed &&
            _lines[0].RomanizationVisibility == Microsoft.UI.Xaml.Visibility.Collapsed && _lines[0].Progress.End == 0,
            "word and language controls take effect while paused");
        await _queue.SeekAbsoluteAsync(7.1);
        await UntilAsync(() => _countdown == 3, "interlude after known word end");
        OpenLyricSearch();
        LyricSearchBox.Text = "清晨";
        await UntilAsync(() => _match == 0 && _matches.SequenceEqual([0]) &&
            _lines[0].TranslationVisibility == Microsoft.UI.Xaml.Visibility.Visible, "find hidden translation");
        LyricSearchBox.Text = "HIKARI";
        await UntilAsync(() => _matches.SequenceEqual([0, 1]), "find romanization ignoring case");
        ShowSearchMatch(-1);
        Check(_match == 1 && !_following && _lines[1].MatchVisibility == Microsoft.UI.Xaml.Visibility.Visible,
            "wrap to last match without seeking");
        await host.SetTestSizeAsync(480, 520);
        await UntilAsync(() => LyricsList.ContainerFromIndex(1) is ListViewItem row &&
            MusicBounds(row).Top >= MusicBounds(LyricsList).Top - 1 &&
            MusicBounds(row).Bottom <= MusicBounds(LyricsList).Bottom + 1, "whole search result visible after resizing");
        await host.CaptureShellAsync("music-search");
        await JumpToMatchAsync();
        await UntilAsync(() => !_searching && _activeLine == 1 && Math.Abs(_session.State.Position - 10) < .1 &&
            _session.State.Status == AudioPlaybackStatus.Paused && _lines[1].RomanizationVisibility == Microsoft.UI.Xaml.Visibility.Collapsed,
            "search jump preserves pause and restores language visibility");
        await _options.UpdateAsync(_ => options);
        await host.SetTestSizeAsync(1280, 800);
        await VerifyLyricLoopAsync(0, 5, 6.5);
        await _queue.SetPausedAsync(false);
        await UntilAsync(() => _session.State.Position > 6.75, "play past the cancelled line ending");
        await _queue.SetPausedAsync(true);
        await VerifyLyricLoopAsync(2, 22.5, 24);
        await VerifyPlainSearchAsync(Path.ChangeExtension(file, ".txt"));
        await VerifyLyricFollowAsync(host, Path.Combine(Path.GetDirectoryName(file)!, "Flow.lrc"));
        await _model.ChangeSourceAsync(new(), _model.Generation);
        await UntilAsync(() => _lines.Count == 4 && !_session.HasLyricLoop, "restore auto lyrics");
    }

    // A paused time-pos can round to the adjacent PCM sample in the silent WAV.
    private static bool AtPausedSample(AudioPlaybackState? state, Guid session, double seconds) =>
        state is { Status: AudioPlaybackStatus.Paused } && state.SessionId == session &&
        Math.Abs(Math.Round(state.Position * SilentFileSampleRate) - Math.Round(seconds * SilentFileSampleRate)) <= 1;

    private async Task VerifyPlainSearchAsync(string plain)
    {
        var session = _session.State.SessionId;
        File.WriteAllLines(plain, new[] { "First verse", "Second verse" }.Concat(
            Enumerable.Range(2, 62).Select(i => $"Line {i}")));
        await _model.ChangeSourceAsync(new(plain), _model.Generation);
        await UntilAsync(() => _lines.Count == 64 && !_model.Lyrics.IsSynchronized, "plain lyrics fixture");

        // The final loop can still publish a corrected time-pos after pause.
        // Give search its own non-zero reference, away from both loop boundaries.
        const double target = 7.25;
        bool AtTarget(AudioPlaybackState? state) => AtPausedSample(state, session, target);

        var seek = _queue.SeekAbsoluteAsync(target, session);
        OpenLyricSearch();
        await seek;
        await UntilAsync(() => AtTarget(_session.State) && AtTarget(_queue.Snapshot.Audio),
            "plain search received the paused seek on both clocks");

        await VerifyMatchAsync("Line 60", 60);
        await VerifyMatchAsync("second", 1);
        CloseSearch(true);

        async Task VerifyMatchAsync(string query, int index)
        {
            LyricSearchBox.Text = query;
            await UntilAsync(() => _match == 0 && _matches.SequenceEqual([index]) &&
                LyricSearchBox.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused, $"plain text match for {query}");
            var before = _session.State;
            Check(AtTarget(before), $"plain search typing preserves pause at {before.Position:R}");
            await JumpToMatchAsync();
            await Task.Yield();
            await UntilAsync(() => LyricsList.ContainerFromIndex(index) is ListViewItem row &&
                MusicBounds(row).Top >= MusicBounds(LyricsList).Top - 1 && MusicBounds(row).Bottom <= MusicBounds(LyricsList).Bottom + 1,
                $"plain text match visible for {query}");
            Check(_searching && LyricSearchBox.Text == query && LyricSearchBox.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused,
                $"plain text search retains input for {query}");
            var after = _session.State;
            var audio = _queue.Snapshot.Audio;
            Check(AtTarget(after) && AtTarget(audio) && !_session.HasLyricLoop,
                $"plain text selection for {query} preserves session {session} at {target:R}, before={before.Position:R}, " +
                $"page={after.SessionId}/{after.Status}/{after.Position:R}, audio={audio?.SessionId}/{audio?.Status}/{audio?.Position:R}");
            var menu = CreateLineMenu(index);
            Check(menu.Items.Count == 1 && menu.Items[0] is MenuFlyoutItem copy && copy.Text == T("CopyOriginal"),
                $"plain text only offers copy for {query}");
        }
    }

    private async Task VerifyLyricFollowAsync(MainWindow host, string file)
    {
        File.WriteAllText(file, string.Join("\n", Enumerable.Range(0, 24).Select(i => $"[00:{i:00}]" + (i switch
        {
            6 => "街灯随着车窗远去",
            7 => "把黄昏折进信封",
            8 => "窗外的河流向南",
            9 => "汽笛在远处回响",
            10 => "<00:10.00>晚风<00:10.35>轻轻<00:10.80>吹过<00:11.00>",
            11 => "城市的灯火慢慢亮起",
            12 => "沿着那条熟悉的小路",
            13 => "脚步与星光交错",
            14 => "我们在桥上停留",
            18 => "<00:18.00>长街的灯<00:18.50>一盏一盏亮起来，照见河边的树影和远处慢慢驶过的末班车，照见街角小店的门牌和屋檐下躲雨的人<00:19.00>",
            _ => $"Verse {i + 1}"
        }))));
        var session = _session.State.SessionId;
        await _queue.SeekAbsoluteAsync(9.65, session);
        await UntilAsync(() => AtPausedSample(_session.State, session, 9.65) && AtPausedSample(_queue.Snapshot.Audio, session, 9.65),
            "paused before loading the follow fixture");
        await _model.ChangeSourceAsync(new(file), _model.Generation);
        await UntilAsync(() => _lines.Count == 24 && _activeLine == 9, "follow a long lyric");
        FollowCurrentLyrics();
        await UntilAsync(() => AtFollowPosition(9) && LyricsList.ContainerFromIndex(10) is ListViewItem,
            "current and next lines ready before following playback");
        await _queue.SetPausedAsync(false);
        await UntilAsync(() => _activeLine == 10, "play forward to next lyric");
        if (!_highContrast && Helpers.MotionHelper.AnimationsEnabled)
            Check(_lyricMotion?.Children.Count > 0,
                $"following rows ease into the viewport (following={_following}, smooth={_reading.Smooth}, status={_session.State.Status})");
        await UntilAsync(() => _session.Position >= 10.5, "advance inside second word");
        await _queue.SetPausedAsync(true);
        await host.CaptureShellAsync("music-follow");
        Check(AtFollowPosition(10), "active line settles at the selected follow position");
        _following = false;
        UpdateFollowButton();
        var neighbor = FindChild<StackPanel>(LyricsList.ContainerFromIndex(11), "LyricContent")!;
        Check(_lyricMotion == null && _reading.Browsing && neighbor.Opacity == 1 && neighbor.Scale.X == 1,
            "manual browsing stops lyric motion and restores full contrast and size");
        FollowCurrentLyrics();
        await host.SetTestSizeAsync(760, 620);
        await _queue.SeekAbsoluteAsync(18.2);
        await UntilAsync(() => _activeLine == 18 && LyricsList.ContainerFromIndex(18) is ListViewItem, "wrapped lyric available");
        var wrapped = FindChild<TextBlock>(LyricsList.ContainerFromIndex(18), "LyricText")!;
        await UntilAsync(() => wrapped.ActualHeight > 1.9 * wrapped.FontSize &&
            (_highContrast || wrapped.TextHighlighters.SingleOrDefault()?.Ranges.Single().Length == 4), "wrapped lyric highlights only the timed prefix");
        await Task.Delay(420);
        await host.CaptureShellAsync("music-wrapped");
        await host.SetTestSizeAsync(1280, 800);

        bool AtFollowPosition(int index)
        {
            if (_activeLine != index || LyricsList.ContainerFromIndex(index) is not ListViewItem item) return false;
            var row = MusicBounds(item);
            var view = MusicBounds(LyricsList);
            return row.Height > 0 && Math.Abs(row.Top - view.Top - (view.Height - row.Height) * .4) < 4;
        }
    }

    internal async Task VerifyLyricLoopAsync(int index, double start, double end)
    {
        var session = _session.State.SessionId;
        await LoopLineAsync(index);
        await UntilAsync(() => _session.HasLyricLoop && _session.State.Status == AudioPlaybackStatus.Paused &&
            Math.Abs(_session.State.Position - start) < .15, $"enable line loop while paused at {start}");
        await _queue.SetPausedAsync(false);
        await UntilAsync(() => _session.State.Position > start + (end - start) * .65, $"progress towards {end}");
        await UntilAsync(() => _session.State.SessionId == session && _session.State.Position < start + (end - start) * .4 &&
            _session.State.Position >= start - .15, $"real mpv loop back from {end} to {start}");
        await _queue.SetPausedAsync(true);
        await StopLyricLoopAsync();
        await UntilAsync(() => _session.State.Status == AudioPlaybackStatus.Paused &&
            _queue.Snapshot.Audio is { Status: AudioPlaybackStatus.Paused } audio && audio.SessionId == session,
            "loop cancellation published pause to the coordinator and page");
        Check(!_session.HasLyricLoop && _loopIndex < 0 && _session.State.SessionId == session,
            $"mpv looped {start}–{end} on one session, cancelled while paused");
    }
}
