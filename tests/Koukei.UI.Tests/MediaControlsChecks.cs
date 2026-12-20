using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml.Media;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.UI.Helpers;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media;
using Windows.Media.Control;
using static Koukei.UI.WinUIRegression;
using ButtonId = Windows.Media.SystemMediaTransportControlsButton;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostShellMessage(nint window, uint msg, nuint wp, nint lp);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetMenuStringW(nint menu, uint id, StringBuilder buffer, int size, uint flags);
    [DllImport("user32.dll")]
    private static extern uint GetMenuState(nint menu, uint id, uint flags);

    // Only ShellMessages exercises the callback path programmatically. Attended
    // runs require a real Windows media event or an operator action at every step.
    internal async Task VerifyMediaControlsAsync(string[] files, string part)
    {
        await SetTestSizeAsync(960, 640);
        bool automated = part == "ShellMessages";
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        string MakeTrack(int index)
        {
            var path = Path.Combine(Path.GetDirectoryName(files[0])!, $"Koukei · {index} · {suffix}.wav");
            // Long silent tracks. Avoid automatic transitions even while waiting for input.
            using var writer = new BinaryWriter(File.Create(path));
            const int bytes = 8000 * 2 * 720;
            writer.Write("RIFF"u8); writer.Write(bytes + 36); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)1);
            writer.Write(8000); writer.Write(16000); writer.Write((short)2); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(bytes); writer.BaseStream.SetLength(44 + bytes);
            return path;
        }
        string[] tracks = [MakeTrack(1), MakeTrack(2)];
        await PlayLocalAsync(tracks);
        await UntilAsync(() => _audio.CanSeek && _audio.CanNext && _desktopShell.ButtonsRegistered, "shell ready", 12000);
        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        var first = Path.GetFileNameWithoutExtension(tracks[0]);
        var session = await FindTestSessionAsync(manager, first);
        if (part is "MediaControls" or "MediaKeys")
            await UntilAsync(() => manager.GetCurrentSession()?.SourceAppUserModelId == session.SourceAppUserModelId,
            "test session is the active Windows media target", 15000);

        var main = (OverlappedPresenter)AppWindow.Presenter;
        var buttons = new ConcurrentQueue<ButtonId>();
        var controls = SystemMediaTransportControlsInterop.GetForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        void Observe(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
        {
            buttons.Enqueue(args.Button);
            App.WriteStartupDiagnostic($"SMTC received {args.Button}");
        }

        var prompt = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, FontSize = 19, Foreground = (Brush)ThemeHelper.Palette(ElementTheme.Dark)["KoukeiTextPrimaryBrush"], Margin = new Thickness(12) };
        var hint = new Window { Title = "Koukei · 实体操作验证", Content = new Border { Background = (Brush)ThemeHelper.Palette(ElementTheme.Dark)["KoukeiSurfaceBrush"], Child = prompt } };
        hint.AppWindow.IsShownInSwitchers = false;
        var presenter = (OverlappedPresenter)hint.AppWindow.Presenter;
        presenter.IsAlwaysOnTop = true;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        WindowOwnership.MoveAndResizeOnMainWindowDisplay(hint, new(580, 172));
        if (!automated) hint.Activate();
        controls.ButtonPressed += Observe;
        try
        {
            async Task Step(string surface, string action, ButtonId command, int index, bool paused)
            {
                var physical = surface == "实体媒体键";
                var tray = surface == "右键托盘里的 Koukei";
                var previous = _audio.State.SessionId;
                var changed = command is ButtonId.Previous or ButtonId.Next;
                var message = $"{surface}　{action}";
                prompt.Text = message + "\n每次只操作一次，等提示更新";
                App.WriteStartupDiagnostic($"CONTROL READY {message}");
                if (automated)
                {
                    uint id = command switch { ButtonId.Next => 4, ButtonId.Previous => 2, _ => 3 };
                    if (tray)
                    {
                        _desktopShell.ShowMenu(menu =>
                        {
                            var text = new StringBuilder(100);
                            GetMenuStringW(menu, id, text, text.Capacity, 0);
                            var expected = command switch { ButtonId.Next => "NextItem", ButtonId.Previous => "PrevItem",
                                ButtonId.Pause => "ShellPause", _ => "ShellPlay" };
                            Check(text.ToString() == T(expected) && (GetMenuState(menu, id, 0) & 3) == 0, "enabled menu item " + text);
                            Check((GetMenuState(menu, 2, 0) & 3) != 0 == (_player.Snapshot.CurrentIndex == 0) &&
                                  (GetMenuState(menu, 4, 0) & 3) != 0 == (_player.Snapshot.CurrentIndex == 1), "menu boundaries");
                            return (int)id;
                        });
                    }
                    else Check(PostShellMessage(hwnd, 0x111, 0x18000000u | id, 0), $"test HWND THBN_CLICKED {id}");
                }
                await UntilAsync(() => _player.Snapshot.CurrentIndex == index && _audio.CanSeek &&
                    (_audio.State.SessionId != previous) == changed &&
                    _audio.State.Status == (paused ? AudioPlaybackStatus.Paused : AudioPlaybackStatus.Playing) &&
                    (!physical || !buttons.IsEmpty), message, automated ? 6500 : 540000);
                if (physical) Check(buttons.TryDequeue(out var button) && button == command, $"physical {command}");
                session = await FindTestSessionAsync(manager, Path.GetFileNameWithoutExtension(tracks[index]));
                await UntilAsync(() => session.GetPlaybackInfo().PlaybackStatus == (paused ? Status.Paused : Status.Playing)
                    && session.GetPlaybackInfo().Controls.IsPreviousEnabled == (index > 0)
                    && session.GetPlaybackInfo().Controls.IsNextEnabled == (index == 0), "Windows status and boundaries");
                Check(_desktopShell.Hidden == tray && AppWindow.IsVisible != tray && _view == ShellView.Audio &&
                    (tray || _desktopShell.ButtonsRegistered) && buttons.IsEmpty, $"CONTROL PASS {message} track={index + 1} paused={paused} tray={tray}");
            }

            foreach (var source in new[] { "实体媒体键", "悬停任务栏 Koukei，点缩略图下的按钮", "右键托盘里的 Koukei" })
            {
                if (source == "实体媒体键" && part is "ShellControls" or "ShellMessages") continue;
                if (source == "右键托盘里的 Koukei")
                {
                    await _options.UpdateAsync(o => o with { MinimizeToTray = true });
                    main.Minimize();
                    await UntilAsync(() => _desktopShell.Hidden && !AppWindow.IsVisible, "hidden to tray");
                }
                await Step(source, "暂停", ButtonId.Pause, 0, true);
                await Step(source, "播放", ButtonId.Play, 0, false);
                await Step(source, "下一项", ButtonId.Next, 1, false);
                await Step(source, "上一项", ButtonId.Previous, 0, false);
                if (part == "MediaKeys")
                {
                    prompt.Text = "实体媒体键验证通过";
                    await Task.Delay(1400);
                    return;
                }
            }
            prompt.Text = "单击托盘里的 Koukei 图标，恢复主窗口";
            App.WriteStartupDiagnostic("CONTROL READY restore");
            if (automated) Check(PostShellMessage(hwnd, 0x8000 + 493, 1, 0x202), "test notification callback");
            await UntilAsync(() => !_desktopShell.Hidden && AppWindow.IsVisible &&
                main.State != OverlappedPresenterState.Minimized, "left click restore", automated ? 6500 : 120000);
            await UntilAsync(() => _desktopShell.ButtonsRegistered, "taskbar controls after restore");
            await Step("悬停任务栏 Koukei，点缩略图下的按钮", "暂停", ButtonId.Pause, 0, true);
            prompt.Text = automated ? "消息验证通过" : "实体操作验证通过";
            await Task.Delay(1600);
        }
        finally
        {
            controls.ButtonPressed -= Observe;
            hint.Close();
        }
    }
}
