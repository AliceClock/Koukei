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
    private string[]? _savedFiles;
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
        _player.RefreshPreparedAudio();
        if (!_options.Current.RememberWindow) WriteState("window", null);
        if (!_options.Current.RestoreQueue)
        {
            _savedFiles = null;
            WriteState("queue", null);
        }
        else SaveLocalQueue();
    }

    private void SaveLocalQueue()
    {
        if (!_options.Current.RestoreQueue) return;
        var files = _player.LocalQueueFiles();
        if (_savedFiles is not null && files.SequenceEqual(_savedFiles)) return;
        if (WriteState("queue", files)) _savedFiles = files;
    }
}
