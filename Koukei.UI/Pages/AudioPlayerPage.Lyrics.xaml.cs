using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI.Pages;

public sealed partial class AudioPlayerPage
{
    private (TimeSpan Line, double Position)? _firstPoint;
    private MenuFlyout? _lineMenu;
    private ContentDialog? _encodingDialog;

    private void ClearLyricCalibration()
    {
        _firstPoint = null;
        _lineMenu?.Hide();
        _lineMenu = null;
    }

    private void CloseLyricTools()
    {
        LeaveLyricPanel();
        _lyricMessage = null;
        ++_messageVersion;
        ClearLyricCalibration();
        if (LyricsMenu.IsOpen) LyricsMenu.Hide();
        _encodingDialog?.Hide();
    }

    private void UpdateLyricsStatus()
    {
        var source = _model.SidecarPath is { } file ? Path.GetFileName(file)
            : T(_model.Lyrics.Source == AudioLyricsSource.Embedded ? "Embedded" : "AutomaticSource");
        var settings = _model.Preferences;
        var status = source;
        if (_firstPoint is { } point)
            status = string.Format(T("CalibrationStarted"), FormatTime(point.Position));
        else if (_model.Lyrics.IsSynchronized)
        {
            var timing = string.Format(CultureInfo.CurrentCulture, T("OffsetValue"), settings.OffsetMilliseconds / 1000d);
            if (settings.Rate != 1) timing += " · " + string.Format(T("LyricRate"), settings.Rate);
            status = timing + " · " + source;
        }
        if (_loopIndex >= 0) status = T("LineLoopActive") + " · " + status;
        if (_searching)
            status = string.IsNullOrWhiteSpace(LyricSearchBox.Text) ? T("SearchHint") : _match < 0 ? T("NoMatches") :
                string.Format(T(_model.Lyrics.IsSynchronized ? "SearchCount" : "PlainSearchCount"), _match + 1, _matches.Length);
        if (_lyricMessage != null) status = _lyricMessage;
        LyricsSourceText.Text = status;
        ToolTipService.SetToolTip(LyricsSourceText, _model.SidecarPath is { } path ? status + Environment.NewLine + path : status);
        AutomationProperties.SetHelpText(LyricsTab, status);
        ShortcutKeyboard.SetHint(LyricsTab, status, _keys[ShortcutAction.ShowLyrics], _resources);
    }

    private void LyricsMenu_Opening(object sender, object args)
    {
        LyricsMenu.Items.Clear();
        var settings = _model.Preferences;
        var generation = _model.Generation;
        var desktop = _options.Current.DesktopLyrics;
        var show = new ToggleMenuFlyoutItem { Text = T("DesktopLyrics"), IsChecked = desktop.Enabled };
        show.Click += async (_, _) => await SetDesktopLyricsAsync(show.IsChecked, null);
        LyricsMenu.Items.Add(show);
        if (desktop.Enabled)
        {
            var locked = new ToggleMenuFlyoutItem { Text = T("LockDesktopLyrics"), IsChecked = desktop.Locked };
            locked.Click += async (_, _) => await SetDesktopLyricsAsync(true, locked.IsChecked);
            LyricsMenu.Items.Add(locked);
            LyricsMenu.Items.Add(MenuItem("ResetDesktopLyricsPosition", () => Shell?.ResetDesktopLyricsPosition()));
        }
        LyricsMenu.Items.Add(new MenuFlyoutSeparator());
        if (_lines.Count > 0)
        {
            LyricsMenu.Items.Add(MenuItem("SearchLyrics", () => OpenLyricSearch(fromMenu: true), shortcut: ShortcutAction.SearchLyrics));
            if (_loopIndex >= 0)
                LyricsMenu.Items.Add(MenuItem("StopLineLoop", () => _ = StopLyricLoopAsync()));
            var export = new MenuFlyoutSubItem { Text = T("ExportLyrics") };
            export.Items.Add(MenuItem("LyricFileLrc", () => _ = ExportLyricsAsync(LyricExportFormat.Original), _model.Lyrics.IsSynchronized));
            export.Items.Add(MenuItem("LyricFileCalibrated", () => _ = ExportLyricsAsync(LyricExportFormat.Calibrated), _model.Lyrics.IsSynchronized));
            export.Items.Add(MenuItem("LyricFileText", () => _ = ExportLyricsAsync(LyricExportFormat.Text)));
            LyricsMenu.Items.Add(export);
        }
        var sources = new MenuFlyoutSubItem { Text = T("LyricSource") };
        void AddSource(string key, AudioLyricsSource source, bool available)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = T(key), IsEnabled = available,
                IsChecked = settings.PreferredLyricsPath is null && settings.Source == source
            };
            item.Click += async (_, _) =>
            {
                if (settings.PreferredLyricsPath is not null || settings.Source != source)
                    await _model.ChangeSourceAsync(new() { Source = source }, generation);
            };
            sources.Items.Add(item);
        }
        var sameName = Path.ChangeExtension(_model.Path, ".lrc");
        AddSource("AutomaticSource", AudioLyricsSource.None, true);
        AddSource("Embedded", AudioLyricsSource.Embedded, _model.HasEmbedded);
        AddSource("SameNameLyrics", AudioLyricsSource.Sidecar, File.Exists(sameName));
        sources.Items.Add(MenuItem("ChooseLyrics", () => ChooseLyrics_Click(this, new RoutedEventArgs())));
        LyricsMenu.Items.Add(sources);
        var file = _model.SidecarPath ?? settings.PreferredLyricsPath ?? (settings.Source != AudioLyricsSource.Embedded ? sameName : null);
        if (file is not null && File.Exists(file))
            LyricsMenu.Items.Add(MenuItem("LyricEncoding", () => _ = EditEncodingAsync(file)));
        if (_model.Lyrics.IsSynchronized && Path.ChangeExtension(file ?? _model.Path, ".zh.lrc") is { } translation && File.Exists(translation))
            LyricsMenu.Items.Add(MenuItem("TranslationEncoding", () => _ = EditEncodingAsync(translation, "TranslationEncoding")));
        if (_model.Lyrics.IsSynchronized)
        {
            var romanization = new[] { ".romaji.lrc", ".roma.lrc" }.Select(ext => Path.ChangeExtension(file ?? _model.Path, ext)).FirstOrDefault(File.Exists);
            if (romanization != null) LyricsMenu.Items.Add(MenuItem("RomanizationEncoding", () => _ = EditEncodingAsync(romanization, "RomanizationEncoding")));
        }
        LyricsMenu.Items.Add(MenuItem("ReloadLyrics", () => ReloadLyrics_Click(this, new RoutedEventArgs())));
        if (!_model.Lyrics.IsSynchronized) return;
        LyricsMenu.Items.Add(new MenuFlyoutSeparator());
        LyricsMenu.Items.Add(OffsetItem("FineEarlier", ShortcutAction.LyricsEarlier));
        LyricsMenu.Items.Add(OffsetItem("FineLater", ShortcutAction.LyricsLater));
        LyricsMenu.Items.Add(MenuItem("AlignNow", () =>
        {
            if (_activeLine >= 0 && _activeLine < _lines.Count && _lines[_activeLine].Timestamp is { } start)
                AlignLine(start);
        }, _activeLine >= 0));
        LyricsMenu.Items.Add(MenuItem("Earlier", () => AdjustOffset(-500), settings.OffsetMilliseconds > -30000));
        LyricsMenu.Items.Add(MenuItem("Later", () => AdjustOffset(500), settings.OffsetMilliseconds < 30000));
        LyricsMenu.Items.Add(OffsetItem("ResetOffset", ShortcutAction.LyricsReset));
        if (_firstPoint is not null) LyricsMenu.Items.Add(MenuItem("CancelCalibration", CancelCalibration));
    }

    private async Task SetDesktopLyricsAsync(bool enabled, bool? locked)
    {
        try
        {
            await _options.UpdateAsync(o => o with
            {
                DesktopLyrics = o.DesktopLyrics with { Enabled = enabled, Locked = locked ?? o.DesktopLyrics.Locked }
            });
            if (_loaded && enabled && !_model.Lyrics.IsSynchronized) LyricFeedback("DesktopLyricsWaiting");
        }
        catch (Exception ex) { if (_loaded) ShowActionError(ex); }
    }

    private MenuFlyoutItem OffsetItem(string label, ShortcutAction action) =>
        MenuItem(label, () => AdjustLyrics(action), shortcut: action);

    private bool CanTimeLyrics => _loaded && !_seeking && !_model.IsLoading && _model.Lyrics.IsSynchronized &&
        _identity.Id is not null && _identity.Id == _queue.Snapshot.QueueEntryId && _session.State.SessionId == _queue.Snapshot.SessionId;

    internal void AdjustLyrics(ShortcutAction action)
    {
        if (!CanTimeLyrics) return;
        if (action == ShortcutAction.LyricsReset)
        {
            _firstPoint = null;
            _ = _model.SetTimingAsync(0, 1);
            return;
        }
        AdjustOffset(action switch
        {
            ShortcutAction.LyricsEarlier => -100,
            ShortcutAction.LyricsLater => 100,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        });
    }

    private void AdjustOffset(int delta)
    {
        if (!CanTimeLyrics) return;
        var settings = _model.Preferences;
        _ = _model.SetTimingAsync(Math.Clamp(settings.OffsetMilliseconds + delta, -30000, 30000), settings.Rate);
    }

    private void Lyrics_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (_model.IsLoading || _lines.Count == 0) return;
        var pointer = args.TryGetPosition(LyricsList, out var position);
        var target = (pointer ? args.OriginalSource : FocusManager.GetFocusedElement(XamlRoot)) as DependencyObject;
        while (target is not null and not ListViewItem && target != LyricsList)
            target = VisualTreeHelper.GetParent(target);
        if (target is not ListViewItem { Content: AudioLyricLineViewModel } row ||
            LyricsList.IndexFromContainer(row) < 0) return;

        args.Handled = true;
        _following = false;
        UpdateFollowButton();
        _lineMenu = CreateLineMenu(LyricsList.IndexFromContainer(row));
        if (pointer) _lineMenu.ShowAt(LyricsList, position);
        else _lineMenu.ShowAt(row);
    }

    private MenuFlyout CreateLineMenu(int index)
    {
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = LyricsMenu.MenuFlyoutPresenterStyle };
        var generation = _model.Generation;
        var selected = _lines[index].Line;
        menu.Items.Add(MenuItem("CopyOriginal", () => CopyLyricLine(LyricExport.CopyText(selected, false))));
        if (selected.Translation.Length > 0)
        {
            menu.Items.Add(MenuItem("CopyTranslation", () => CopyLyricLine(selected.Translation)));
            menu.Items.Add(MenuItem("CopyTranslated", () => CopyLyricLine(LyricExport.CopyText(selected, true))));
        }
        if (selected.Timestamp is not { } line || !CanTimeLyrics) return menu;
        menu.Items.Add(new MenuFlyoutSeparator());
        void Add(string key, Action action)
        {
            menu.Items.Add(MenuItem(key, () =>
            {
                if (_model.Generation == generation && CanTimeLyrics) action();
            }));
        }
        if (_loopIndex == index) Add("StopLineLoop", () => _ = StopLyricLoopAsync());
        else if (_session.CanSeek && LoopRange(index) != null) Add("LoopLine", () => _ = LoopLineAsync(index));
        Add("AlignSelected", () => AlignLine(line));
        Add("CalibrationStart", () =>
        {
            _firstPoint = (line, _session.Position);
            UpdateLyricsStatus();
        });
        if (_firstPoint is { } start)
        {
            Add("CalibrationEnd", () =>
            {
                if (!AudioLyricsTimeline.TryCalibrate(start.Line, start.Position, line, _session.Position, out var offset, out var rate))
                {
                    ShowActionError(new InvalidOperationException(string.Format(T("InvalidCalibration"), AudioLyricsTimeline.MinimumCalibrationSeconds)));
                    return;
                }
                CommitCalibration(offset, rate);
            });
            Add("CancelCalibration", CancelCalibration);
        }
        return menu;
    }

    private void CancelCalibration()
    {
        _firstPoint = null;
        UpdateLyricsStatus();
    }

    private void AlignLine(TimeSpan line)
    {
        if (!CanTimeLyrics) return;
        var rate = _model.Preferences.Rate;
        var offset = Math.Round((_session.Position - line.TotalSeconds * rate) * 1000);
        if (offset is < -30000 or > 30000)
        {
            ShowActionError(new InvalidOperationException(T("OffsetTooLarge")));
            return;
        }
        CommitCalibration((int)offset, rate);
    }

    private void CommitCalibration(int offset, double rate)
    {
        _firstPoint = null;
        _actionError = null;
        _ = _model.SetTimingAsync(offset, rate);
        FollowCurrentLyrics();
    }

    private async Task EditEncodingAsync(string file, string titleKey = "LyricEncoding")
    {
        var generation = _model.Generation;
        if (_model.Path is not { } audioPath) return;
        var cue = _model.Cue;
        try
        {
            AudioLyricsEncoding saved;
            try { saved = await _preferences.GetEncodingAsync(file); }
            catch (InvalidDataException) { saved = AudioLyricsEncoding.Auto; }
            if (!_loaded || generation != _model.Generation) return;

            var choices = Enum.GetValues<AudioLyricsEncoding>();
            var selector = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = choices.Select(value => T("Encoding" + value)).ToArray(),
                SelectedIndex = Array.IndexOf(choices, saved)
            };
            AutomationProperties.SetName(selector, T(titleKey));
            AutomationProperties.SetAutomationId(selector, "LyricEncodingSelector");
            var preview = new TextBlock
            {
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiBodyTextStyle"],
                TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetLiveSetting(preview, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock { Text = Path.GetFileName(file), TextTrimming = TextTrimming.CharacterEllipsis,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiReadingTextStyle"] });
            panel.Children.Add(selector);
            panel.Children.Add(preview);
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = T(titleKey),
                PrimaryButtonText = T("ApplyEncoding"), CloseButtonText = T("CancelEncoding"),
                Content = new ScrollViewer { Content = panel, MaxHeight = 300 }
            };
            _encodingDialog = dialog;
            CancellationTokenSource? pending = null;
            async Task PreviewAsync()
            {
                pending?.Cancel();
                using var request = new CancellationTokenSource();
                pending = request;
                dialog.IsPrimaryButtonEnabled = false;
                preview.Text = T("LoadingLyrics");
                try
                {
                    var choice = choices[selector.SelectedIndex];
                    var lyrics = await AudioLyricsLoader.LoadSelectedAsync(file, choice, request.Token);
                    if (request.IsCancellationRequested) return;
                    var track = TrackLyrics.ForTrack(lyrics, audioPath, file, cue);
                    var sample = string.Join(Environment.NewLine, track.Lines.Take(6).Select(l => l.Text));
                    var valid = sample.Length > 0 && !sample.Contains('\0') && (titleKey == "LyricEncoding" || track.IsSynchronized);
                    preview.Text = valid ? sample[..Math.Min(sample.Length, 480)] : T("EncodingUnavailable");
                    dialog.IsPrimaryButtonEnabled = valid;
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                catch (Exception) { if (!request.IsCancellationRequested) preview.Text = T("EncodingUnavailable"); }
                finally { if (pending == request) pending = null; }
            }
            selector.SelectionChanged += (_, _) => { if (selector.SelectedIndex >= 0) _ = PreviewAsync(); };
            _ = PreviewAsync();
            ContentDialogResult result;
            try { result = await dialog.ShowAsync(); }
            finally { pending?.Cancel(); _encodingDialog = null; }
            if (result == ContentDialogResult.Primary && _loaded && generation == _model.Generation)
                await _model.ChangeSourceAsync(_model.Preferences, generation, file, choices[selector.SelectedIndex]);
        }
        catch (Exception ex) { if (_loaded && generation == _model.Generation) ShowActionError(ex); }
    }
}
