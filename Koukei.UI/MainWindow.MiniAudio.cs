using System;
using Koukei.Application.Models;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using WinRT.Interop;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    private MiniAudioWindow? _miniAudio;

    internal void RestoreMiniPlacement(MiniAudioWindow mini, OverlappedPresenter presenter)
    {
        if (_options.Current.RememberMiniPin) presenter.IsAlwaysOnTop = ReadState<bool>("mini-pin");
        if (!_options.Current.RememberWindow || ReadState<SavedWindowBounds>("mini-position") is not { } saved) return;
        var size = mini.AppWindow.Size;
        var bounds = DisplayArea.GetFromRect(new(saved.X, saved.Y, size.Width, size.Height), DisplayAreaFallback.Nearest).WorkArea;
        mini.AppWindow.Move(new(Math.Clamp(saved.X, bounds.X, bounds.X + Math.Max(0, bounds.Width - size.Width)),
            Math.Clamp(saved.Y, bounds.Y, bounds.Y + Math.Max(0, bounds.Height - size.Height))));
    }

    internal void SaveMiniPlacement(MiniAudioWindow mini, bool pinned)
    {
        if (_options.Current.RememberMiniPin) WriteState("mini-pin", pinned);
        if (!_options.Current.RememberWindow) return;
        var pos = mini.AppWindow.Position;
        var size = mini.AppWindow.Size;
        WriteState("mini-position", new SavedWindowBounds(pos.X, pos.Y, size.Width, size.Height));
    }

    internal void ShowMiniAudio()
    {
        if (_closing || _closed || _player.Snapshot.CurrentItem?.Kind != MediaLibraryItemKind.Audio) return;
        try
        {
            if (_miniAudio is null)
            {
                // Not an owned HWND: minimizing the shell must leave this window visible.
                _miniAudio = new MiniAudioWindow(this, _player, _audio, _options, _musicKeys);
                _miniAudio.Closed += MiniAudioClosed;
            }
            _miniAudio.Activate();
            NativeWindowEffects.BringToFront(WindowNative.GetWindowHandle(_miniAudio));
        }
        catch (Exception error)
        {
            _miniAudio?.Close();
            ReportError(error);
        }
    }

    private void MiniAudioClosed(object sender, WindowEventArgs args)
    {
        ((MiniAudioWindow)sender).Closed -= MiniAudioClosed;
        _miniAudio = null;
    }

    internal void ExpandMiniAudio()
    {
        if (_closing || _closed) return;
        ShowAudio();
        NativeWindowEffects.BringToFront(WindowNative.GetWindowHandle(this));
        _miniAudio?.Close();
    }

    internal void MiniAudioKeyDown(FrameworkElement surface, KeyRoutedEventArgs args)
    {
        if (_closing || args.Handled || args.Key == VirtualKey.Tab || !_audio.CanControl ||
            _player.Snapshot.Audio?.SessionId != _audio.State.SessionId) return;
        var key = ShortcutKeyboard.Read((int)args.Key);
        if (_musicDispatcher.Resolve(key, ShortcutScope.Home, args.KeyStatus.WasKeyDown) is not { } action ||
            !HasMusicShortcutFocus(surface, key, args.OriginalSource as DependencyObject)) return;
        args.Handled = true;
        _ = ExecuteMusicShortcutAsync(action, fromMini: true);
    }
}
