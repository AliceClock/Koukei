using System;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Video;
using Koukei.Application.Playback;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Controls;

public sealed partial class VideoPlaybackOptionsControl : UserControl
{
    private readonly IVideoPlaybackService _player = App.Services.GetRequiredService<IVideoPlaybackService>();
    private readonly IPlaybackService _playback = App.Services.GetRequiredService<IPlaybackService>();
    private readonly ResourceLoader _text = new();
    private CancellationTokenSource? _lifetime;
    private bool _updating;
    private Guid _sessionId;
    public bool ShowSynchronization { get; set; }
    public VideoPlaybackOptionsControl() => InitializeComponent();
    private async void Control_Loaded(object sender, RoutedEventArgs e)
    {
        _lifetime?.Cancel(); _lifetime?.Dispose(); _lifetime = new();
        Synchronization.Visibility = ShowSynchronization ? Visibility.Visible : Visibility.Collapsed;
        _player.PlaybackStateChanged -= StateChanged;
        _player.PlaybackStateChanged += StateChanged;
        await RunAsync(async token => Render(await _player.GetPlaybackStateAsync(token)));
    }
    private void Control_Unloaded(object sender, RoutedEventArgs e)
    { _player.PlaybackStateChanged -= StateChanged; _lifetime?.Cancel(); _lifetime?.Dispose(); _lifetime = null; }
    private void StateChanged(object? sender, VideoPlaybackStateChangedEventArgs e) => DispatcherQueue.TryEnqueue(() => { if (_lifetime is not null) Render(e.State); });
    private void Render(VideoPlaybackState state)
    {
        _updating = true;
        try {
            var sessionChanged = _sessionId != state.SessionId;
            _sessionId = state.SessionId;
            Decoder.SelectedIndex = (int)state.HardwareDecoding;
            ActualDecoder.Text = string.Format(_text.GetString("VideoOptions_ActualDecoder"), state.ActiveHardwareDecoder ?? _text.GetString("VideoOptions_UnknownDecoder"));
            if (sessionChanged || AudioDelay.FocusState == FocusState.Unfocused) AudioDelay.Value = state.AudioDelay;
            if (sessionChanged || SubtitleDelay.FocusState == FocusState.Unfocused) SubtitleDelay.Value = state.SubtitleDelay;
        } finally { _updating = false; }
    }
    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        var lifetime = _lifetime; if (lifetime is null) return;
        try { await action(lifetime.Token); if (ReferenceEquals(lifetime, _lifetime)) Failure.IsOpen = false; }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (ReferenceEquals(lifetime, _lifetime)) { Failure.Message = ex.Message; Failure.IsOpen = true; } }
    }
    private async void Decoder_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || Decoder.SelectedIndex < 0) return;
        var mode = (HardwareDecodingMode)Decoder.SelectedIndex;
        await RunAsync(async token => { await _player.SetHardwareDecodingAsync(mode, token); App.Services.GetRequiredService<HardwareDecodingPreferenceStore>().Save(mode); });
    }
    private async void AudioDelay_Changed(NumberBox sender, NumberBoxValueChangedEventArgs e)
    { if (!_updating && double.IsFinite(e.NewValue)) await SetDelaysAsync(e.NewValue, null); }
    private async void SubtitleDelay_Changed(NumberBox sender, NumberBoxValueChangedEventArgs e)
    { if (!_updating && double.IsFinite(e.NewValue)) await SetDelaysAsync(null, e.NewValue); }
    private async void Reset_Click(object sender, RoutedEventArgs e)
    { await SetDelaysAsync(0, 0); }
    private Task SetDelaysAsync(double? audio, double? subtitle)
    {
        var snapshot = _playback.Snapshot;
        var session = _sessionId;
        return snapshot.QueueEntryId is { } id ? RunAsync(token => _playback.SetVideoDelaysAsync(audio, subtitle, id, session, token)) : Task.CompletedTask;
    }
}
