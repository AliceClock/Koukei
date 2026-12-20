using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Koukei.UI;

public sealed record TranscriptLine(string Text, string Time, double Start, double End);

public sealed partial class VideoPlayerView
{
    private Guid _transcriptSession;
    private CancellationTokenSource? _transcriptRead;
    private TranscriptLine[] _lines = [];
    private TranscriptLine[] _filteredLines = [];
    private int _activeLine = -1;
    private bool _embeddedTranscript;

    private void Transcript_Click(object sender, RoutedEventArgs args) => OpenTranscript();

    private void OpenTranscript()
    {
        var session = _player.SessionId;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || _isClosing || _isMiniMode || session != _player.SessionId) return;
            ResizeTranscript();
            TranscriptFlyout.ShowAt(PlayerMoreButton);
        });
    }

    private void ResizeTranscript()
    {
        TranscriptPanel.Width = Math.Clamp(RootPanel.ActualWidth - 64, 224, 380);
        TranscriptPanel.Height = Math.Clamp(RootPanel.ActualHeight - ControlBar.ActualHeight - 64, 200, 520);
    }

    private void Transcript_Opened(object? sender, object args)
    {
        PlayerFlyout_Opened(sender, args);
        TranscriptSearch.Text = "";
        TranscriptTrack.SelectedIndex = 0;
        _transcriptSession = _player.SessionId;
        RefreshTranscript();
    }

    private void Transcript_Closed(object? sender, object args)
    {
        _transcriptSession = Guid.Empty;
        _transcriptRead?.Cancel();
        _lines = _filteredLines = [];
        _activeLine = -1;
        TranscriptList.ItemsSource = null;
        PlayerFlyout_Closed(sender, args);
    }

    private void TranscriptTrack_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_transcriptSession != Guid.Empty) RefreshTranscript();
    }

    private void RefreshTranscript()
    {
        _transcriptRead?.Cancel();
        _ = ExecutePlaybackCommandAsync(ReadTranscriptAsync);
    }

    private async Task ReadTranscriptAsync()
    {
        if (_player is not IVideoTools tools) return;
        var session = _transcriptSession;
        var secondary = TranscriptTrack.SelectedIndex == 1;
        using var pending = new CancellationTokenSource();
        _transcriptRead = pending;
        try
        {
            _lines = [];
            FilterTranscript();
            TranscriptStatus.Text = _resourceLoader.GetString("TranscriptLoading");
            var tracks = await _player.GetTracksAsync(pending.Token);
            if (pending.IsCancellationRequested || session != _player.SessionId) return;
            var hasSecondary = tracks.Any(t => t.IsSecondary);
            SecondaryLineTrack.IsEnabled = hasSecondary;
            if (secondary && !hasSecondary) { TranscriptTrack.SelectedIndex = 0; return; }
            var selected = tracks.FirstOrDefault(t => t.Type == VideoTrackType.Subtitle &&
                t.IsSelected && t.IsSecondary == secondary);
            if (selected == null) { FilterTranscript(); return; }
            var media = _playbackCoordinator.Snapshot.CurrentItem;
            var indexed = media == null || !string.IsNullOrEmpty(selected.ExternalPath) ? null :
                await EmbeddedSubtitleIndex.ReadAsync(media.FilePath, selected, pending.Token);
            pending.Token.ThrowIfCancellationRequested();
            var cues = indexed ?? await tools.GetSubtitleLinesAsync(session, secondary, pending.Token);
            if (pending.IsCancellationRequested || session != _player.SessionId) return;
            _embeddedTranscript = string.IsNullOrEmpty(selected.ExternalPath) && indexed == null;
            var delay = selected.SubtitleDelay;
            _lines = cues.Where(c => c.End + delay > 0 && c.Start + delay < _playbackState.Duration)
                .Select(c =>
                {
                    var start = Math.Max(0, c.Start + delay);
                    return new TranscriptLine(c.Text, FormatTime(start), start, Math.Min(_playbackState.Duration, c.End + delay));
                }).ToArray();
            FilterTranscript();
        }
        finally
        {
            if (_transcriptRead == pending) _transcriptRead = null;
        }
    }

    private void TranscriptSearch_TextChanged(object sender, TextChangedEventArgs args)
    {
        if (_transcriptSession != Guid.Empty) FilterTranscript();
    }

    private void FilterTranscript()
    {
        var query = TranscriptSearch.Text.Trim();
        _filteredLines = query.Length == 0 ? _lines :
            _lines.Where(l => l.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        TranscriptList.ItemsSource = _filteredLines;
        _activeLine = -1;
        TranscriptStatus.Text = _lines.Length == 0 ? _resourceLoader.GetString("TranscriptUnavailable") :
            _filteredLines.Length == 0 ? _resourceLoader.GetString("TranscriptEmpty") :
            query.Length > 0 ? string.Format(_resourceLoader.GetString("TranscriptMatches"), _filteredLines.Length, _lines.Length) :
            string.Format(_resourceLoader.GetString(_embeddedTranscript ? "TranscriptEmbedded" : "TranscriptLoaded"), _lines.Length);
        TranscriptExport.IsEnabled = _lines.Length != 0;
        UpdateCurrentLine(_playbackState.Position, force: true);
    }

    private void UpdateCurrentLine(double position, bool force = false)
    {
        if (_transcriptSession == Guid.Empty) return;
        int low = 0, high = _filteredLines.Length;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (_filteredLines[mid].Start <= position + .001) low = mid + 1;
            else high = mid;
        }
        var index = low - 1;
        var active = index >= 0 && position < _filteredLines[index].End ? index : -1;
        TranscriptPrevious.IsEnabled = (active >= 0 ? active : low) > 0;
        TranscriptNext.IsEnabled = low < _filteredLines.Length;
        if (!force && _activeLine == active) return;
        _activeLine = TranscriptList.SelectedIndex = active;
        TranscriptCopy.IsEnabled = TranscriptRepeat.IsEnabled = active >= 0;
        if (active >= 0 && TranscriptSearch.Text.Length == 0)
            TranscriptList.ScrollIntoView(_filteredLines[active]);
        UpdateLineLoopButton();
    }

    private bool RepeatingLine => _activeLine >= 0 && _loopA == _filteredLines[_activeLine].Start &&
        _loopB == _filteredLines[_activeLine].End;

    private void UpdateLineLoopButton()
    {
        var label = _resourceLoader.GetString(RepeatingLine ? "TranscriptCancelLoop" : "TranscriptRepeat/ToolTipService/ToolTip");
        AutomationProperties.SetName(TranscriptRepeat, label);
        ToolTipService.SetToolTip(TranscriptRepeat, label);
        ((FontIcon)TranscriptRepeat.Content).Glyph = RepeatingLine ? "\uE71A" : "\uE8ED";
    }

    private async void Transcript_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is TranscriptLine line)
            await ExecutePlaybackCommandAsync(() => JumpAsync(line.Start, expected: _transcriptSession));
    }

    private async void TranscriptAction_Click(object sender, RoutedEventArgs args)
    {
        var session = _transcriptSession;
        if (session == Guid.Empty || session != _player.SessionId) return;
        if (ReferenceEquals(sender, TranscriptRefresh)) { RefreshTranscript(); return; }
        if (ReferenceEquals(sender, TranscriptExport)) { await ExecutePlaybackCommandAsync(ExportTranscriptAsync); return; }
        if (ReferenceEquals(sender, TranscriptPrevious) || ReferenceEquals(sender, TranscriptNext))
        {
            var now = _playbackState.Position;
            var target = ReferenceEquals(sender, TranscriptPrevious)
                ? _filteredLines.LastOrDefault(l => l.Start < (_activeLine >= 0 ? _filteredLines[_activeLine].Start : now))
                : _filteredLines.FirstOrDefault(l => l.Start > now + .001);
            if (target != null) await ExecutePlaybackCommandAsync(() => JumpAsync(target.Start, expected: session));
            return;
        }
        if (_activeLine < 0) return;
        var line = _filteredLines[_activeLine];
        if (ReferenceEquals(sender, TranscriptCopy))
        {
            await ExecutePlaybackCommandAsync(() =>
            {
                var data = new DataPackage();
                data.SetText(line.Text);
                CopyToClipboard(data);
                return Task.CompletedTask;
            });
        }
        else if (ReferenceEquals(sender, TranscriptRepeat))
        {
            if (RepeatingLine) await SetLoopAsync(null, null);
            else await SetLoopAsync(line.Start, line.End);
        }
    }

    private async Task ExportTranscriptAsync()
    {
        var lines = _lines;
        var picker = new FileSavePicker
        {
            SuggestedFileName = Path.GetFileNameWithoutExtension(_currentMediaPath) + ".subtitles",
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary
        };
        picker.FileTypeChoices.Add(_resourceLoader.GetString("TranscriptSrt"), new[] { ".srt" });
        InitializeWithWindow.Initialize(picker, _hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file != null) await FileIO.WriteTextAsync(file, FormatSrt(lines));
    }

    internal static string FormatSrt(IReadOnlyList<TranscriptLine> lines)
    {
        static string Stamp(double seconds)
        {
            var t = TimeSpan.FromMilliseconds(Math.Round(seconds * 1000));
            return string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}");
        }

        var text = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            text.AppendLine((i + 1).ToString(CultureInfo.InvariantCulture))
                .Append(Stamp(line.Start)).Append(" --> ").AppendLine(Stamp(line.End))
                .AppendLine(line.Text.ReplaceLineEndings()).AppendLine();
        }
        return text.ToString();
    }
}
