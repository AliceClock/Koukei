using System;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.System;

namespace Koukei.UI.Pages;

public sealed partial class AudioPlayerPage
{
    private bool _searching, _followBeforeSearch, _searchFromMenu;
    private int[] _matches = [];
    private int _match = -1;
    private int _countdown;
    private string? _lyricMessage;
    private int _messageVersion;
    private int _loopIndex = -1;
    private Guid _loopSession;
    private bool _changingLoop;
    private Storyboard? _lyricMotion;

    private void StopLyricMotion()
    {
        _lyricMotion?.Stop();
        _lyricMotion = null;
    }

    // The ListView owns the entire scroll. A small temporary offset lets the
    // upcoming lines follow in sequence without changing layout or hit targets.
    private void AnimateLyricFollow(double distance)
    {
        if (distance < 2 || distance > LyricsList.ActualHeight / 2 ||
            LyricsList.ItemsPanelRoot is not ItemsStackPanel panel) return;
        var story = new Storyboard { FillBehavior = FillBehavior.Stop };
        var duration = MotionHelper.GetDuration(MotionPreset.Page).TotalMilliseconds;
        var max = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiMotionDistancePlayer"];
        var travel = Math.Min(distance * .2, max);
        var last = Math.Min(panel.LastVisibleIndex + 1, _lines.Count - 1);
        for (var i = _activeLine + 1; i <= last; i++)
        {
            if (LyricsList.ContainerFromIndex(i) is not ListViewItem
                { ContentTemplateRoot: FrameworkElement { RenderTransform: TranslateTransform shift } }) continue;
            var depth = Math.Min(i - _activeLine, 4);
            var animation = new DoubleAnimationUsingKeyFrames();
            animation.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = TimeSpan.FromMilliseconds(duration * .48),
                Value = travel * depth / 4,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });
            animation.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = TimeSpan.FromMilliseconds(duration * (1 + .12 * depth)),
                Value = 0,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            Storyboard.SetTarget(animation, shift);
            Storyboard.SetTargetProperty(animation, nameof(TranslateTransform.Y));
            story.Children.Add(animation);
        }
        if (story.Children.Count == 0) return;
        _lyricMotion = story;
        story.Begin();
    }

    private void RefreshLyricClock()
    {
        if (_loopIndex >= 0 && !_changingLoop && !_session.HasLyricLoop) ClearLoopStatus();
        if (_activeLine >= 0 && _activeLine < _lines.Count)
        {
            var row = _lines[_activeLine];
            var progress = _options.Current.HighlightLyricWords && !_highContrast
                ? LyricReading.Progress(row.Line, _session.Position, _reading.Offset, _reading.Rate) : default;
            row.Progress = progress.End > 0 && (!row.AllowMotion || !MotionHelper.AnimationsEnabled)
                ? progress with { Fraction = 1 } : progress;
        }
        SetCountdown(_options.Current.LyricCountdown && _following && !_searching
            ? LyricReading.Countdown(_model.Lyrics.Lines, _activeLine, _session.Position, _reading.Offset, _reading.Rate) : 0);
    }

    private void SetCountdown(int seconds)
    {
        if (_countdown == seconds) return;
        _countdown = seconds;
        LyricCountdown.Visibility = Visible(seconds > 0);
        if (seconds > 0) LyricCountdown.Text = string.Format(T("Countdown"), seconds);
    }

    private async void LyricFeedback(string key, bool failed = false)
    {
        if (failed)
        {
            ShowActionError(new InvalidOperationException(T(key)));
            return;
        }
        var version = ++_messageVersion;
        _lyricMessage = T(key);
        UpdateLyricsStatus();
        UpdatePanelDetails();
        await Task.Delay(2600);
        if (!_loaded || version != _messageVersion) return;
        _lyricMessage = null;
        UpdateLyricsStatus();
        UpdatePanelDetails();
    }

    internal void LeaveLyricPanel()
    {
        CloseSearch(false);
        _ = StopLyricLoopAsync();
    }

    internal void OpenLyricSearch(bool fromMenu = false)
    {
        if (!_loaded || _lines.Count == 0) return;
        SideTabs.SelectedItem = LyricsTab;
        if (!_searching)
        {
            _searching = true;
            _searchFromMenu = fromMenu;
            _followBeforeSearch = _following;
            _following = false;
            LyricsTools.Visibility = Visibility.Collapsed;
            LyricSearchBar.Visibility = Visibility.Visible;
            SetCountdown(0);
            UpdateFollowButton();
            UpdatePanelDetails();
            SearchLines();
        }
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_searching) return;
            LyricSearchBox.Focus(FocusState.Keyboard);
            LyricSearchBox.SelectAll();
        });
    }

    private void CloseSearch(bool focus)
    {
        if (!_searching) return;
        _searching = false;
        _following = _followBeforeSearch;
        ClearMatch();
        _matches = [];
        LyricSearchBox.Text = string.Empty;
        LyricSearchBar.Visibility = Visibility.Collapsed;
        LyricsTools.Visibility = Visibility.Visible;
        UpdateLyricsStatus();
        UpdatePanelDetails();
        UpdateFollowButton();
        if (focus)
        {
            if (_searchFromMenu) LyricsMenuButton.Focus(FocusState.Keyboard);
            else MainWindow.FocusPlaybackSurface(this);
            if (_following) ScrollToCurrent();
        }
    }

    private void LyricSearch_Changed(object sender, TextChangedEventArgs args)
    {
        if (_searching) SearchLines();
    }

    private void SearchLines()
    {
        ClearMatch();
        _matches = LyricReading.Find(_model.Lyrics.Lines, LyricSearchBox.Text);
        PreviousLyricMatch.IsEnabled = NextLyricMatch.IsEnabled = _matches.Length > 1;
        ShowSearchMatch(0);
    }

    private void ClearMatch()
    {
        if (_match >= 0 && _match < _matches.Length && _matches[_match] < _lines.Count)
            _lines[_matches[_match]].Matched = false;
        _match = -1;
    }

    private void ShowSearchMatch(int match)
    {
        ClearMatch();
        if (_matches.Length != 0)
        {
            _match = (match + _matches.Length) % _matches.Length;
            var row = _lines[_matches[_match]];
            row.Matched = true;
            ScrollToMatch(MotionIntent.Interactive);
        }
        UpdateLyricsStatus();
    }

    private void ScrollToMatch(MotionIntent intent) =>
        MotionHelper.BringIntoView(LyricsList, _lines[_matches[_match]],
            _options.Current.SmoothLyricScrolling ? intent : MotionIntent.InitialPosition, ScrollIntoViewAlignment.Default, .4);

    private void PreviousLyricMatch_Click(object sender, RoutedEventArgs args) => ShowSearchMatch(_match - 1);
    private void NextLyricMatch_Click(object sender, RoutedEventArgs args) => ShowSearchMatch(_match + 1);
    private void CloseLyricSearch_Click(object sender, RoutedEventArgs args) => CloseSearch(true);

    private async void LyricSearch_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            CloseSearch(true);
            return;
        }
        if (LyricSearchBox.FocusState == FocusState.Unfocused || _match < 0) return;
        if (args.Key is VirtualKey.Up or VirtualKey.Down)
        {
            args.Handled = true;
            ShowSearchMatch(_match + (args.Key == VirtualKey.Up ? -1 : 1));
        }
        else if (args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            await JumpToMatchAsync();
        }
    }

    private async Task JumpToMatchAsync()
    {
        if (_match < 0) return;
        var index = _matches[_match];
        if (_lines[index].Timestamp is not { } timestamp)
        {
            LyricsList.ScrollIntoView(_lines[index]);
            return;
        }
        if (!CanTimeLyrics) return;
        CloseSearch(false);
        _following = true;
        UpdateFollowButton();
        MainWindow.FocusPlaybackSurface(this);
        await _session.SeekAsync(AudioLyricsTimeline.SeekPosition(timestamp, _reading.Offset, _reading.Rate));
    }

    private (double Start, double End)? LoopRange(int index) =>
        LyricReading.Range(_model.Lyrics.Lines, index, _session.State.Duration, _reading.Offset, _reading.Rate);

    private async Task LoopLineAsync(int index)
    {
        if (!CanTimeLyrics || !_session.CanSeek || _changingLoop || LoopRange(index) is not { } range) return;
        var session = _session.State.SessionId;
        _changingLoop = true;
        _loopIndex = index;
        _loopSession = session;
        try
        {
            await _session.SetLyricLoopAsync(session, range);
            if (_loopSession != session || !_session.HasLyricLoop) return;
            FollowCurrentLyrics();
            UpdateLyricsStatus();
            RefreshSidePanel();
        }
        catch (Exception)
        {
            if (_loopSession == session)
            {
                ClearLoopStatus();
                LyricFeedback("LoopFailed", true);
            }
        }
        finally { _changingLoop = false; }
    }

    private async void StopLineLoop_Click(object sender, RoutedEventArgs args) => await StopLyricLoopAsync();

    private async Task StopLyricLoopAsync()
    {
        if (_loopIndex < 0) return;
        var session = _loopSession;
        try
        {
            await _session.SetLyricLoopAsync(session, null);
            if (_loopSession == session) ClearLoopStatus();
        }
        catch (Exception)
        {
            if (_loaded && session == _session.State.SessionId) LyricFeedback("LoopFailed", true);
        }
    }

    private void ClearLoopStatus()
    {
        _loopIndex = -1;
        _loopSession = Guid.Empty;
        if (!_loaded) return;
        StopLineLoop.Visibility = Visibility.Collapsed;
        UpdateLyricsStatus();
    }
}
