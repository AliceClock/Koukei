using System;
using System.Collections.Generic;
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
    private readonly PlayerOptionStore _options;
    private static readonly string[] ToneValues = ["auto", "mobius", "reinhard", "hable", "clip"];
    private static readonly string[] PresetValues = ["auto", "balanced", "highlights", "bright", "custom"];
    private const int Custom = -1;
    private static readonly int[] PeakValues = [0, 400, 600, 1000, 1500, 2000, 4000, Custom];
    private static readonly int[] SubtitleWhiteValues = [0, 80, 120, 160, 203];
    private VideoColorOptions? _pendingColor;
    private bool _savingColor;
    internal Func<VideoColorOptions, Task>? ApplyColor { get; set; }
    private readonly ResourceLoader _text = new();
    private CancellationTokenSource? _lifetime;
    private bool _updating;
    private Guid _sessionId;
    public bool ShowSynchronization { get; set; }
    public VideoPlaybackOptionsControl() : this(App.Services.GetRequiredService<IVideoPlaybackService>(),
        App.Services.GetRequiredService<IPlaybackService>(), App.Services.GetRequiredService<HardwareDecodingPreferenceStore>(),
        App.Services.GetRequiredService<PlayerOptionStore>()) { }

    internal VideoPlaybackOptionsControl(IVideoPlaybackService player, IPlaybackService playback,
        HardwareDecodingPreferenceStore preferences, PlayerOptionStore options)
    {
        _player = player;
        _playback = playback;
        _preferences = preferences;
        _options = options;
        InitializeComponent();
        ToneMapping.ItemsSource = _text.GetString("VideoOptions_ToneValues").Split('|');
        TonePreset.ItemsSource = _text.GetString("VideoOptions_TonePresets").Split('|');
        HdrPeak.ItemsSource = Array.ConvertAll(PeakValues, n => n == Custom ? _text.GetString("VideoOptions_Custom") : FormatNits(n));
        SubtitleWhite.ItemsSource = Array.ConvertAll(SubtitleWhiteValues, FormatNits);
    }

    private string FormatNits(int nits) => nits == 0
        ? _text.GetString("VideoOptions_Auto/Content")
        : string.Format(_text.GetString("VideoOptions_Nits"), nits);

    private async void Control_Loaded(object sender, RoutedEventArgs e)
    {
        _lifetime = new();
        if (!ShowSynchronization) Frame.Style = null;
        Synchronization.Visibility = ShowSynchronization ? Visibility.Visible : Visibility.Collapsed;
        if (ShowSynchronization) DecoderCard.Header = _text.GetString("VideoOptions_GlobalDecoder");
        _player.PlaybackStateChanged += StateChanged;
        _player.PlaybackClosed += PlaybackClosed;
        if (_player is IVideoColorOutput color)
        {
            ColorSection.Visibility = Visibility.Visible;
            color.ColorStatusChanged += ColorStatusChanged;
            StartDisplayTracking();
            RenderColorStatus(color.ColorStatus);
            if (ColorDetails.IsExpanded) StartCounters();
        }
        await RunAsync(async token => Render(await _player.GetPlaybackStateAsync(token)));
    }

    private void Control_Unloaded(object sender, RoutedEventArgs e)
    {
        _player.PlaybackStateChanged -= StateChanged;
        _player.PlaybackClosed -= PlaybackClosed;
        if (_player is IVideoColorOutput color) color.ColorStatusChanged -= ColorStatusChanged;
        StopDisplayTracking();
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
            if (_paused != state.IsPaused || sessionChanged)
            {
                _paused = state.IsPaused;
                if (_player is IVideoColorOutput output) RenderComparison(output.ColorStatus);
            }
            Decoder.SelectedIndex = (int)state.HardwareDecoding;
            ActualDecoder.Text = state.Status == VideoPlaybackStatus.Idle || _sessionId == Guid.Empty
                ? _text.GetString("VideoOptions_NoVideo")
                : string.Format(_text.GetString("VideoOptions_ActualDecoder"), state.ActiveHardwareDecoder is null or "" or "no"
                    ? _text.GetString("VideoOptions_UnknownDecoder") : state.ActiveHardwareDecoder);
            if (sessionChanged || AudioDelay.FocusState == FocusState.Unfocused) AudioDelay.Value = state.AudioDelay;
            if (sessionChanged || SubtitleDelay.FocusState == FocusState.Unfocused) SubtitleDelay.Value = state.SubtitleDelay;
        } finally { _updating = false; }
    }
    private async Task RunAsync(Func<CancellationToken, Task> action, string? failureKey = null)
    {
        var lifetime = _lifetime; if (lifetime is null) return;
        try { await action(lifetime.Token); if (ReferenceEquals(lifetime, _lifetime)) Failure.IsOpen = false; }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ReferenceEquals(lifetime, _lifetime)) return;
            if (failureKey != null) App.WriteStartupDiagnostic("Video color settings failed.", ex);
            Failure.Message = failureKey == null ? ex.Message : _text.GetString(failureKey);
            Failure.IsOpen = true;
        }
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

    internal void RefreshColorOptions()
    {
        if (_savingColor || _player is not IVideoColorOutput) return;
        var all = _options.Current.VideoColor;
        var key = _screen.MonitorKey;
        var options = all.ForDisplay(key);
        _updating = true;
        try
        {
            UseDisplayProfile.IsEnabled = key.Length > 0;
            UseDisplayProfile.IsOn = all.HasProfile(key);
            ResetProfile.Visibility = all.Displays?.GetValueOrDefault(key) != null ? Visibility.Visible : Visibility.Collapsed;
            HdrCard.Header = _text.GetString(UseDisplayProfile.IsOn ? "VideoOptions_LocalHdr" : "VideoOptions_GlobalHdr");
            HdrMode.SelectedIndex = options.ForceSdr ? 1 : 0;
            var preset = Array.IndexOf(PresetValues, options.ToneMapping);
            TonePreset.SelectedIndex = preset < 0 ? PresetValues.Length - 1 : preset;
            ToneMapping.SelectedIndex = Math.Max(0, Array.IndexOf(ToneValues, options.ToneMapping));
            CurveAmount.Value = options.CurvePercent;
            DynamicPeak.IsOn = options.PeakDetection == "yes";
            UpdateCurveRows();
            var index = Array.IndexOf(PeakValues, options.PeakNits);
            HdrPeak.SelectedIndex = index < 0 ? PeakValues.Length - 1 : index;
            CustomPeak.Value = options.PeakNits > 0 ? options.PeakNits : _screen.HasPeak ? Math.Round(_screen.PeakNits) : 1000;
            SubtitleWhite.SelectedIndex = Array.IndexOf(SubtitleWhiteValues, options.SubtitleWhiteNits);
            UpdatePeakState();
            UpdateCalibration();
        }
        finally { _updating = false; }
    }

    private void UpdatePeakState()
    {
        HdrPeak.IsEnabled = CustomPeak.IsEnabled = SubtitleWhite.IsEnabled = HdrMode.SelectedIndex == 0;
        CustomPeakRow.Visibility = HdrPeak.SelectedIndex == PeakValues.Length - 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Profile_Toggled(object sender, RoutedEventArgs e)
    {
        if (_updating || _lifetime is null) return;
        SaveColor(_options.Current.VideoColor.UseProfile(_screen.MonitorKey, UseDisplayProfile.IsOn));
    }

    private void ResetProfile_Click(object sender, RoutedEventArgs e) =>
        SaveColor(_options.Current.VideoColor.WithProfile(_screen.MonitorKey, null));

    private void CustomPeak_Changed(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (_updating || CustomPeakRow.Visibility != Visibility.Visible) return;
        if (!double.IsFinite(e.NewValue)) { RefreshColorOptions(); return; }
        SaveSelection();
    }

    private void UpdateCurveRows()
    {
        var custom = TonePreset.SelectedIndex == PresetValues.Length - 1;
        CurveRow.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        CurveAmountRow.Visibility = custom && ToneMapping.SelectedIndex is 1 or 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Preset_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (_updating || _lifetime == null || TonePreset.SelectedIndex < 0) return;
        _updating = true;
        try
        {
            if (TonePreset.SelectedIndex == PresetValues.Length - 1) ToneMapping.SelectedIndex = 1;
            CurveAmount.Value = 0;
            UpdateCurveRows();
        }
        finally { _updating = false; }
        SaveSelection();
    }

    private void CurveAmount_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_updating && _lifetime != null && CurveAmountRow.Visibility == Visibility.Visible) SaveSelection();
    }

    private void DynamicPeak_Toggled(object sender, RoutedEventArgs args) => SaveSelection();

    private void ColorOption_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _lifetime is null) return;
        if (ReferenceEquals(sender, ToneMapping)) UpdateCurveRows();
        if (ReferenceEquals(sender, HdrPeak) && HdrPeak.SelectedIndex == PeakValues.Length - 1)
        {
            _updating = true;
            try { CustomPeak.Value = double.NaN; UpdatePeakState(); }
            finally { _updating = false; }
            return;
        }
        SaveSelection();
    }

    private void SaveSelection()
    {
        if (_updating || _lifetime is null ||
            HdrMode.SelectedIndex < 0 || TonePreset.SelectedIndex < 0 || ToneMapping.SelectedIndex < 0 || HdrPeak.SelectedIndex < 0 ||
            SubtitleWhite.SelectedIndex < 0) return;
        UpdatePeakState();
        var peak = PeakValues[HdrPeak.SelectedIndex];
        if (peak == Custom && !double.IsFinite(CustomPeak.Value))
            peak = _options.Current.VideoColor.ForDisplay(_screen.MonitorKey).PeakNits;
        var mode = PresetValues[TonePreset.SelectedIndex];
        var selected = new VideoColorOptions(HdrMode.SelectedIndex == 1,
            mode == "custom" ? ToneValues[ToneMapping.SelectedIndex] : mode,
            peak == Custom ? (int)Math.Round(CustomPeak.Value) : peak, SubtitleWhiteValues[SubtitleWhite.SelectedIndex])
        {
            CurvePercent = double.IsFinite(CurveAmount.Value) ? (int)Math.Round(CurveAmount.Value) : 0,
            PeakDetection = DynamicPeak.IsOn ? "yes" : "no"
        }.Normalize();
        var current = _options.Current.VideoColor;
        SaveColor(UseDisplayProfile.IsOn ? current.WithProfile(_screen.MonitorKey, selected) :
            selected with { Displays = current.Displays });
    }

    private async void SaveColor(VideoColorOptions options)
    {
        if (_player is not IVideoColorOutput color || _lifetime is null) return;
        _pendingColor = options;
        // Arrow-key changes can arrive before the render thread finishes a format switch.
        if (_savingColor) return;
        _savingColor = true;
        ResetProfile.IsEnabled = UseDisplayProfile.IsEnabled = false;
        try
        {
            while (_pendingColor is { } next)
            {
                _pendingColor = null;
                var previous = _options.Current.VideoColor;
                if (next == previous) continue;
                if (ApplyColor != null) await ApplyColor(next);
                else await RunAsync(async token =>
                {
                    await color.SetColorOptionsAsync(next, token);
                    try { await _options.UpdateAsync(o => o with { VideoColor = next }); }
                    catch
                    {
                        await color.SetColorOptionsAsync(previous);
                        throw;
                    }
                }, "VideoOptions_ColorFailed");
            }
        }
        finally
        {
            _savingColor = false;
            ResetProfile.IsEnabled = true;
            RefreshColorOptions();
        }
    }

    private void ColorStatusChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_lifetime is not null && _player is IVideoColorOutput color)
        {
            RefreshScreen();
            RenderColorStatus(color.ColorStatus);
        }
    });

    private void RenderColorStatus(VideoColorStatus status)
    {
        RenderComparison(status);
        SignalDetails.Visibility = status.Source == VideoTransfer.Unknown ? Visibility.Collapsed : Visibility.Visible;
        if (status.Source == VideoTransfer.Unknown)
        {
            ColorStatusText.Text = _text.GetString("VideoOptions_HdrHint");
            return;
        }
        var source = _text.GetString("VideoOptions_Source" + status.Source);
        if (status.Primaries is not ("" or "unknown" or "auto"))
            source = string.Format(_text.GetString("VideoOptions_Primaries"), source, status.Primaries.ToUpperInvariant());
        if (status.SourceDepth > 0)
            source = string.Format(_text.GetString("VideoOptions_Depth"), source, status.SourceDepth);
        var summary = status.Hdr10
            ? string.Format(_text.GetString("VideoOptions_HdrOutput"), source, status.PeakNits)
            : string.Format(_text.GetString("VideoOptions_SdrOutput"), source);
        if (status.Fallback != HdrFallback.None && !(status.Comparing && status.Fallback == HdrFallback.ForcedSdr))
            summary += "\n" + _text.GetString("VideoOptions_Reason" + status.Fallback);
        ColorStatusText.Text = summary;
        RenderDiagnostics(status, source);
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
