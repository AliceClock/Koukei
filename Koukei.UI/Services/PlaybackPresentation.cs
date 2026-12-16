using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.Application.Playback;

namespace Koukei.UI.Services;

internal sealed class PlaybackPresentation(Func<VideoPlayerView> createVideoView) : IPlaybackPresentation
{
    public void ShowAudio() => App.MainWindow?.ShowAudio();
    public Task ClearQueueAsync() => VideoPlayerView.CloseCurrentAsync();
    public Task CloseCurrentAsync() => VideoPlayerView.CloseCurrentAsync();
    public Task RequestCurrentForegroundActivationAsync() => VideoPlayerView.RequestCurrentForegroundActivationAsync();
    public Task ShowPlaylistAsync(IReadOnlyList<(string Title, string FilePath)> items, int startIndex,
        PlayerActivationIntent activationIntent, bool deferForegroundActivation, CancellationToken cancellationToken) =>
        VideoPlayerView.ShowPlaylistAsync(items, startIndex, activationIntent, deferForegroundActivation, cancellationToken, createVideoView);
}

internal sealed class PlaybackPreferences : IPlaybackPreferences
{
    private sealed record Stored(bool Shuffle, AudioRepeatMode Repeat);
    private string PathName => System.IO.Path.Combine(DataLocationHelper.UserDataLocation, "playback-options.json");
    public (bool IsShuffleEnabled, AudioRepeatMode RepeatMode) Load()
    {
        if (DataLocationHelper.PackageSettings is { } settings) try {
            var values = settings.Values;
            var shuffle = values.TryGetValue("AudioPlayback_IsShuffleEnabled", out var stored) && bool.TryParse(stored?.ToString(), out var enabled) && enabled;
            var repeat = values.TryGetValue("AudioPlayback_RepeatMode", out var value) && Enum.TryParse<AudioRepeatMode>(value?.ToString(), out var mode) && Enum.IsDefined(mode) ? mode : AudioRepeatMode.Off;
            return (shuffle, repeat);
        } catch (InvalidOperationException) { }
        try {
            var value = System.IO.File.Exists(PathName) ? System.Text.Json.JsonSerializer.Deserialize<Stored>(System.IO.File.ReadAllText(PathName)) : null;
            return value is not null && Enum.IsDefined(value.Repeat) ? (value.Shuffle, value.Repeat) : (false, AudioRepeatMode.Off);
        } catch (Exception ex) when (ex is System.IO.IOException or System.Text.Json.JsonException) { return (false, AudioRepeatMode.Off); }
    }
    public void Save(bool shuffle, AudioRepeatMode repeatMode)
    {
        if (DataLocationHelper.PackageSettings is { } settings) try {
            var values = settings.Values;
            values["AudioPlayback_IsShuffleEnabled"] = shuffle;
            values["AudioPlayback_RepeatMode"] = repeatMode.ToString(); return;
        } catch (InvalidOperationException) { }
        var path = PathName; System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path + ".tmp", System.Text.Json.JsonSerializer.Serialize(new Stored(shuffle, repeatMode)));
        System.IO.File.Move(path + ".tmp", path, overwrite: true);
    }
}
