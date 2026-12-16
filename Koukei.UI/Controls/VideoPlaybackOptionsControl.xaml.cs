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
    private readonly IVideoPlaybackService _player;
    private readonly IPlaybackService _playback;
    private readonly HardwareDecodingPreferenceStore _preferences;
    private readonly ResourceLoader _text = new();
    private CancellationTokenSource? _lifetime;
    private bool _updating;
    private Guid _sessionId;
    public bool ShowSynchronization { get; set; }
    public VideoPlaybackOptionsControl() : this(App.Services.GetRequiredService<IVideoPlaybackService>(),
        App.Services.GetRequiredService<IPlaybackService>(), App.Services.GetRequiredService<HardwareDecodingPreferenceStore>()) { }

    internal VideoPlaybackOptionsControl(IVideoPlaybackService player, IPlaybackService playback,
        HardwareDecodingPreferenceStore preferences)
    {
        _player = player;
        _playback = playback;
        _preferences = preferences;
        InitializeComponent();
    }

    private async void Control_Loaded(object sender, RoutedEventArgs e)
    {
        _lifetime = new();
        if (!ShowSynchronization) Frame.Style = null;
        Synchronization.Visibility = ShowSynchronization ? Visibility.Visible : Visibility.Collapsed;
        if (ShowSynchronization) DecoderCard.Header = _text.GetString("VideoOptions_GlobalDecoder");
        _player.PlaybackStateChanged += StateChanged;
        _player.PlaybackClosed += PlaybackClosed;
        await RunAsync(async token => Render(await _player.GetPlaybackStateAsync(token)));
    }

    private void Control_Unloaded(object sender, RoutedEventArgs e)
    {
        _player.PlaybackStateChanged -= StateChanged;
        _player.PlaybackClosed -= PlaybackClosed;
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
    }

    private void PlaybackClosed(object? sender, VideoPlaybackClosedEventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        // Closing the mini-player may leave Settings open. The final event carries the old session.
        if (_lifetime is not null && e.SessionId == _sessionId)
            Render(VideoPlaybackState.Empty with { HardwareDecoding = e.State.HardwareDecoding });
    });

    private void StateChanged(object? sender, VideoPlaybackStateChangedEventArgs e) => DispatcherQueue.TryEnqueue(() => { if (_lifetime is not null) Render(e.State); });
    private void Render(VideoPlaybackState state)
    {
        _updating = true;
        try {
            var sessionChanged = _sessionId != state.SessionId;
            _sessionId = state.SessionId;
            Decoder.SelectedIndex = (int)state.HardwareDecoding;
            ActualDecoder.Text = state.Status == VideoPlaybackStatus.Idle || _sessionId == Guid.Empty
                ? _text.GetString("VideoOptions_NoVideo")
                : string.Format(_text.GetString("VideoOptions_ActualDecoder"), state.ActiveHardwareDecoder ?? _text.GetString("VideoOptions_UnknownDecoder"));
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
        await SaveDecoderAsync(mode);
    }

    internal Task ResetDecoderAsync() => SaveDecoderAsync(HardwareDecodingMode.Auto);

    private Task SaveDecoderAsync(HardwareDecodingMode mode) => RunAsync(async token =>
    {
        var previous = _preferences.Load();
        try
        {
            await _player.SetHardwareDecodingAsync(mode, token);
            _preferences.Save(mode);
        }
        catch
        {
            await _player.SetHardwareDecodingAsync(previous, CancellationToken.None);
            throw;
        }
        finally
        {
            Render(await _player.GetPlaybackStateAsync(CancellationToken.None));
        }
    });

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
