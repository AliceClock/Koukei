using System;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Koukei.UI.Pages;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Command = Koukei.UI.Services.ShortcutAction;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    internal static readonly ShortcutGesture MusicBackKey = new((int)VirtualKey.Left, ShortcutModifiers.Alt);
    private readonly ShortcutStore _musicKeys = App.Services.GetRequiredService<ShortcutProfiles>().Music;
    private readonly ShortcutDispatcher _musicDispatcher;

    private void MusicKeysChanged(object? sender, EventArgs args) => UpdateHeroTransport();

    // Land on a neutral surface after explicit navigation. Space should not trigger Back.
    // Once the user moves to a control, keep the existing Tab order.
    internal static void FocusPlaybackSurface(UIElement surface)
    {
        if (surface.FocusState != FocusState.Unfocused) return;
        surface.IsTabStop = true;
        if (!surface.Focus(FocusState.Programmatic)) surface.IsTabStop = false;
        else surface.LostFocus += LeaveSurface;

        static void LeaveSurface(object sender, RoutedEventArgs args)
        {
            var target = (UIElement)sender;
            target.LostFocus -= LeaveSurface;
            target.IsTabStop = false;
        }
    }

    private void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Handled || args.Key == VirtualKey.Tab || _view is ShellView.Settings or ShellView.Video || _videoMini) return;
        args.Handled = DispatchMusicShortcut(ShortcutKeyboard.Read((int)args.Key), args.KeyStatus.WasKeyDown,
            args.OriginalSource as DependencyObject);
    }

    private bool DispatchMusicShortcut(ShortcutGesture key, bool repeat = false, DependencyObject? source = null)
    {
        if (_closing || _closed || _videoMini || _view is not (ShellView.Home or ShellView.Audio)) return false;
        if (_view == ShellView.Audio && AudioFrame.Content is AudioPlayerPage { IsSeeking: true }) return false;
        // Navigation remains available even when the current song is loading or has failed.
        if (key == MusicBackKey)
        {
            if (_view != ShellView.Audio || !HasMusicShortcutFocus(key, source)) return false;
            if (!repeat) ReturnFromAudioPlayer();
            return true;
        }
        if (!_audio.CanControl || _player.Snapshot is not { CurrentItem.Kind: MediaLibraryItemKind.Audio, Audio: { } audio } ||
            audio.SessionId != _audio.State.SessionId) return false;
        var scope = _view == ShellView.Home ? ShortcutScope.Home : ShortcutScope.Music;
        if (_musicDispatcher.Resolve(key, scope, repeat) is not { } action || !HasMusicShortcutFocus(key, source)) return false;
        _ = ExecuteMusicShortcutAsync(action);
        return true;
    }

    private bool HasMusicShortcutFocus(ShortcutGesture key, DependencyObject? source = null)
        => HasMusicShortcutFocus(Root, key, source);

    private bool HasMusicShortcutFocus(FrameworkElement surface, ShortcutGesture key, DependencyObject? source)
    {
        if (surface.XamlRoot is not { } root || VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
            .Any(p => p.Child is MenuFlyoutPresenter or FlyoutPresenter or ContentDialog)) return false;

        var focused = FocusManager.GetFocusedElement(root) as DependencyObject;
        return CanRouteMusicKey(key, focused, source, surface);
    }

    private bool CanRouteMusicKey(ShortcutGesture key, DependencyObject? focused, DependencyObject? source, FrameworkElement? surface = null)
    {
        surface ??= Root;
        // After activation WinUI may report the window's outer ScrollViewer as focused
        // while routing PreviewKeyDown to Root. Only fall back to a real in-tree source.
        var target = focused is null || (focused is ScrollViewer && !IsWithin(focused, surface)) ? source : focused;
        var vk = (VirtualKey)key.Key;
        for (var element = target; element != null; element = VisualTreeHelper.GetParent(element))
        {
            if (element == surface) return true;
            if (element is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or ContentDialog or
                MenuFlyoutPresenter or FlyoutPresenter or ComboBox or RangeBase) return false;
            if (element is ButtonBase && vk is VirtualKey.Space or VirtualKey.Enter) return false;
            if (element is PlayerSeekBar && key.Modifiers == ShortcutModifiers.None &&
                vk is VirtualKey.Left or VirtualKey.Right or VirtualKey.End or VirtualKey.Home) return false;
            // Keep native selection, type-ahead and navigation, even for Ctrl+arrows.
            // Modified letters and the fixed Back gesture can leave the focused queue.
            if (element is ListViewBase or SelectorBar && key != MusicBackKey &&
                ((key.Modifiers & (ShortcutModifiers.Ctrl | ShortcutModifiers.Alt)) == 0 ||
                 vk is VirtualKey.Enter or >= VirtualKey.Space and <= VirtualKey.Down)) return false;
        }
        return false;
    }

    private async Task ExecuteMusicShortcutAsync(Command action, bool fromMini = false)
    {
        try
        {
            var intent = fromMini || _view == ShellView.Home ? PlayerActivationIntent.BackgroundContinuation : PlayerActivationIntent.UserInitiated;
            switch (action)
            {
                case Command.PlayPause: await _audio.TogglePlaybackAsync(); break;
                case Command.Mute: await _audio.ToggleMuteAsync(); break;
                case Command.SpeedUp:
                case Command.SpeedDown:
                case Command.SpeedReset:
                    await _audio.SetSpeedAsync(PlaybackSpeed.Adjust(_audio.State.Speed, action));
                    break;
                case Command.VolumeDown:
                case Command.VolumeUp:
                    await _audio.SetVolumeAsync(_audio.Volume + (action == Command.VolumeUp ? 5 : -5), immediately: true);
                    break;
                case Command.Rewind:
                case Command.Forward:
                    await _audio.SeekByAsync((action == Command.Forward ? 1 : -1) * _options.MusicSeekSeconds);
                    break;
                case Command.PreviousTrack when _audio.CanPrevious:
                    await _audio.PreviousAsync(intent);
                    break;
                case Command.NextTrack when _audio.CanNext:
                    await _audio.NextAsync(intent);
                    break;
                case Command.Shuffle: _audio.ToggleShuffle(); break;
                case Command.RepeatMode: _audio.CycleRepeat(); break;
                case Command.ShowQueue:
                case Command.ShowLyrics:
                    if (fromMini) ExpandMiniAudio();
                    ShowAudio();
                    if (AudioFrame.Content is AudioPlayerPage page) page.ShowMusicPanel(action);
                    break;
                case Command.LyricsEarlier:
                case Command.LyricsLater:
                case Command.LyricsReset:
                    if (AudioFrame.Content is AudioPlayerPage music) music.AdjustLyrics(action);
                    break;
                case Command.JumpToTime:
                case Command.EditMusicLoop:
                case Command.LoopCancel:
                case Command.SaveMusicPoint:
                    if (AudioFrame.Content is AudioPlayerPage tools) await tools.RunMusicToolAsync(action);
                    break;
                case Command.SearchLyrics:
                    if (AudioFrame.Content is AudioPlayerPage lyrics) lyrics.OpenLyricSearch();
                    break;
            }
        }
        catch (Exception ex) { ReportError(ex); }
    }
}
