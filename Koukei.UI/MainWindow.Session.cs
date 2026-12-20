using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Koukei.UI.Helpers;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    private bool _activated;
    private bool _restoringQueue;
    private string[]? _savedFiles;
    private LocalQueueContext? _savedContext;
    private sealed record SavedWindowBounds(int X, int Y, int Width, int Height);
    private static string StatePath(string name) => Path.Combine(DataLocationHelper.UserDataLocation, name + ".json");

    private static T? ReadState<T>(string name)
    {
        try
        {
            var path = StatePath(name);
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) : default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            App.WriteStartupDiagnostic("Could not restore " + name, ex);
            return default;
        }
    }

    private bool WriteState(string name, object? value)
    {
        try
        {
            var path = StatePath(name);
            if (value is null)
            {
                if (File.Exists(path)) File.Delete(path);
            }
            else
            {
                Directory.CreateDirectory(DataLocationHelper.UserDataLocation);
                File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(value));
                File.Move(path + ".tmp", path, true);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.WriteStartupDiagnostic("Could not save " + name, ex);
            if (!_closing) ReportError(ex);
            return false;
        }
    }

    private void RestoreWindowBounds()
    {
        if (!_options.Current.RememberWindow || ReadState<SavedWindowBounds>("window") is not { Width: > 0, Height: > 0 } b) return;
        var rect = new RectInt32(b.X, b.Y, b.Width, b.Height);
        var area = DisplayArea.GetFromRect(rect, DisplayAreaFallback.Nearest).WorkArea;
        rect.Width = Math.Min(area.Width, Math.Max(480, rect.Width));
        rect.Height = Math.Min(area.Height, Math.Max(520, rect.Height));
        rect.X = Math.Clamp(rect.X, area.X, area.X + area.Width - rect.Width);
        rect.Y = Math.Clamp(rect.Y, area.Y, area.Y + area.Height - rect.Height);
        AppWindow.MoveAndResize(rect);
    }

    private void SaveWindowBounds()
    {
        if (!_options.Current.RememberWindow ||
            AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored }) return;
        var size = AppWindow.Size;
        var position = AppWindow.Position;
        WriteState("window", new SavedWindowBounds(position.X, position.Y, size.Width, size.Height));
    }

    private void PreferencesChanged(object? sender, EventArgs args)
    {
        RefreshPosterMapping();
        _desktopShell.MinimizeToTray = _options.Current.MinimizeToTray;
        if (!_desktopShell.MinimizeToTray && _desktopShell.Hidden) DispatchShell(1);
        if (!_options.Current.RememberMiniPin && ReadState<bool>("mini-pin")) WriteState("mini-pin", null);
        _systemMedia.SetPrivacy(_options.Current.HideSystemMediaDetails);
        ApplyDesktopLyrics();
        _player.RefreshPreparedAudio();
        if (!_options.Current.RememberWindow)
        {
            WriteState("window", null);
            WriteState("mini-position", null);
        }
        if (!_options.Current.RestoreQueue)
        {
            _savedFiles = null;
            _savedContext = null;
            WriteState("queue", null);
            WriteState("queue-context", null);
        }
        else SaveLocalQueue();
    }

    private void SaveLocalQueue()
    {
        if (!_options.Current.RestoreQueue || _restoringQueue) return;
        var (files, context) = _player.CaptureLocalQueue();
        if (_savedFiles is null || !files.SequenceEqual(_savedFiles))
        {
            if (!WriteState("queue", files)) return;
            _savedFiles = files;
        }
        if (_savedContext is { } previous && previous.Fingerprint == context.Fingerprint &&
            (previous.Cues == null && context.Cues == null || previous.Cues != null && context.Cues != null && previous.Cues.SequenceEqual(context.Cues)) &&
            previous.Index == context.Index && previous.Played.SequenceEqual(context.Played) &&
            previous.Visited.SequenceEqual(context.Visited) && previous.Previous.SequenceEqual(context.Previous) &&
            previous.Forward.SequenceEqual(context.Forward)) return;
        if (WriteState("queue-context", context)) _savedContext = context;
    }
}
