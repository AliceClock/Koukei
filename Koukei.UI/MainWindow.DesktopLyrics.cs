using System;
using Koukei.Audio;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    private DesktopLyricWindow? _desktopLyrics;
    private DesktopLyricPlacement? _lyricPlacement;
    private AudioPlayerPageModel? _desktopDocument;
    private DesktopLyricFrame? _desktopFrame;

    private void ApplyDesktopLyrics()
    {
        var style = _options.Current.DesktopLyrics;
        if (!style.Enabled)
        {
            if (_desktopDocument != null) StopDesktopLyrics();
            return;
        }
        if (_desktopDocument == null)
        {
            _desktopDocument = _audio.GetLyrics(App.Services.GetRequiredService<AudioLyricsPreferenceStore>());
            _desktopFrame = new();
            _desktopDocument.Changed += RefreshDesktopLyrics;
            _audio.PositionChanged += RefreshDesktopLyrics;
        }
        RefreshDesktopLyrics();
    }

    private void StopDesktopLyrics()
    {
        _audio.PositionChanged -= RefreshDesktopLyrics;
        if (_desktopDocument != null) _desktopDocument.Changed -= RefreshDesktopLyrics;
        _desktopDocument = null;
        _desktopFrame = null;
        _desktopLyrics?.Dispose();
        _desktopLyrics = null;
    }

    private void RefreshDesktopLyrics(object? sender = null, EventArgs? args = null)
    {
        if (_desktopDocument is not { } model || _closing) return;
        if (_view == ShellView.Video || _videoMini || !_audio.HasCurrentLyrics ||
            _audio.State.Status is not (AudioPlaybackStatus.Playing or AudioPlaybackStatus.Paused) ||
            !_desktopFrame!.Update(model.Lyrics, _audio.Position, model.Preferences.OffsetMilliseconds,
                model.Preferences.Rate, _options.Current))
        {
            _desktopLyrics?.Hide();
            return;
        }

        try
        {
            _lyricPlacement ??= new(DataLocationHelper.UserDataLocation);
            _desktopLyrics ??= new DesktopLyricWindow(WindowNative.GetWindowHandle(this), DispatcherQueue,
                _lyricPlacement, DesktopLyricsFailed, DesktopCommand);
            _desktopLyrics.Show(_options.Current.DesktopLyrics, _desktopFrame);
        }
        catch (Exception ex) { DesktopLyricsFailed(ex); }
    }

    internal void ResetDesktopLyricsPosition()
    {
        try
        {
            _lyricPlacement ??= new(DataLocationHelper.UserDataLocation);
            _lyricPlacement.Reset();
            _desktopLyrics?.Reposition();
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private async void DesktopCommand(DesktopLyricCommand command)
    {
        if (_closing) return;
        try
        {
            if (command == DesktopLyricCommand.Reset) ResetDesktopLyricsPosition();
            else await _options.UpdateAsync(o => o with
            {
                DesktopLyrics = command switch
                {
                    DesktopLyricCommand.Lock => o.DesktopLyrics with { Locked = true },
                    DesktopLyricCommand.Topmost => o.DesktopLyrics with { Topmost = !o.DesktopLyrics.Topmost },
                    _ => o.DesktopLyrics with { Enabled = false }
                }
            });
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private void DesktopLyricsFailed(Exception error)
    {
        App.WriteStartupDiagnostic("Desktop lyrics unavailable.", error);
        StopDesktopLyrics();
        if (!_closing) ShowNotice(_resources.GetString("AudioPage_DesktopLyricsFailed"), InfoBarSeverity.Error, false);
    }
}
