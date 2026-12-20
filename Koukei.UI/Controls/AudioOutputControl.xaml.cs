using Koukei.Audio;
using Koukei.Application.Playback;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI.Controls;

public sealed partial class AudioOutputControl : UserControl
{
    private readonly IAudioOutputService _output;
    private readonly IPlaybackService _playback;
    private readonly AudioOutputPreferenceStore _store;
    private readonly ResourceLoader _text = new();
    private enum Recovery { ChooseDevice, Retry, Shared, Pcm, Conversion, RefreshDevices }
    private Recovery _recovery;
    private bool _offerShared;
    private AudioOutputPreferences? _unsavedPreferences;
    private CancellationTokenSource? _lifetime;
    private bool _updating;
    private bool _busy;
    public AudioOutputControl() : this(App.Services.GetRequiredService<AudioOutputServices>()) { }

    internal AudioOutputControl(AudioOutputServices services)
    {
        _output = services.Output;
        _playback = services.Playback;
        _store = services.Preferences;
        InitializeComponent();
    }

    private async void Control_Loaded(object sender, RoutedEventArgs args)
    {
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = new();
        var lifetime = _lifetime;
        _output.OutputChanged -= Output_Changed;
        _output.OutputChanged += Output_Changed;
        _output.OutputDevicesChanged -= Devices_Changed;
        _output.OutputDevicesChanged += Devices_Changed;
        _updating = true;
        try
        {
            var devices = await _output.GetOutputDevicesAsync(lifetime.Token);
            if (!ReferenceEquals(lifetime, _lifetime) || lifetime.IsCancellationRequested) return;
            ApplyDevices(devices);
            UpdateModes(_output.OutputPreferences);
            Render(_output.Output);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (lifetime == _lifetime) ShowDevicesError(ex); }
        finally { if (ReferenceEquals(lifetime, _lifetime)) _updating = false; }
    }
    private void Control_Unloaded(object sender, RoutedEventArgs args)
    {
        _output.OutputChanged -= Output_Changed;
        _output.OutputDevicesChanged -= Devices_Changed;
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        PreferenceFailure.IsOpen = false;
    }
    private void Output_Changed(object? sender, AudioOutputChangedEventArgs args) => DispatcherQueue.TryEnqueue(() =>
    { if (_lifetime is not null) Render(_output.Output); });
    private bool _refreshingDevices;
    private bool _devicesDirty;
    private void Devices_Changed(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(RefreshDevices);
    private async void RefreshDevices()
    {
        _devicesDirty = true;
        if (_refreshingDevices || _lifetime is null) return;
        _refreshingDevices = true;
        try
        {
            while (_devicesDirty && _lifetime is { } lifetime)
            {
                _devicesDirty = false;
                var devices = await _output.GetOutputDevicesAsync(lifetime.Token);
                if (!ReferenceEquals(lifetime, _lifetime) || lifetime.IsCancellationRequested) return;
                var updating = _updating;
                _updating = true;
                try
                {
                    ApplyDevices(devices);
                    UpdateModes(_output.OutputPreferences);
                    if (_recovery == Recovery.RefreshDevices) Render(_output.Output);
                }
                finally { _updating = updating; }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (_lifetime is not null) ShowDevicesError(ex); }
        finally { _refreshingDevices = false; }
    }
    private void ApplyDevices(System.Collections.Generic.IReadOnlyList<AudioOutputDevice> devices)
    {
        var selectedId = _output.OutputPreferences.DeviceId;
        var all = new[] { new AudioOutputDevice("auto", _text.GetString("AudioOutput_DefaultDevice"), true) }.Concat(devices.Select(device => device.IsAvailable ? device : device with { Name = string.Format(_text.GetString("AudioOutput_UnavailableDevice"), device.Name) })).ToList();
        if (!all.Any(device => device.Id == selectedId))
            all.Add(new(selectedId, string.Format(_text.GetString("AudioOutput_UnavailableDevice"), _output.Output.Device?.Name ?? selectedId), false, false));
        DeviceSelector.ItemsSource = all;
        DeviceSelector.SelectedItem = all.First(device => device.Id == selectedId);
    }
    private void UpdateModes(AudioOutputPreferences preferences)
    {
        ModeSelector.SelectedIndex = (int)preferences.Mode;
        DsdSelector.SelectedIndex = (int)preferences.DsdMode;
        DsdSelector.IsEnabled = !_busy && preferences.Mode == AudioOutputMode.Exclusive && preferences.DeviceId != "auto";
    }

    internal static string FormatDsd(ResourceLoader text, AudioOutputSnapshot snapshot)
    {
        if (snapshot.DsdRate is not { } rate || snapshot.Source is not { } source || snapshot.ApiOutput is not { } api)
            return "—";
        if (snapshot.IsDoP)
            return string.Format(text.GetString("AudioOutput_DopActive"), DsdAudio.Name(rate), api.SampleRate);
        return string.Format(text.GetString(snapshot.DsdFallback ? "AudioOutput_DsdFallback" : "AudioOutput_DsdToPcm"),
            DsdAudio.Name(rate), source.SampleRate, api.SampleRate);
    }

    private void Render(AudioOutputSnapshot snapshot)
    {
        // Before anything plays there is no format to report; one sentence reads better than a row of dashes.
        OutputDetails.Text = snapshot.Source is null && snapshot.ApiOutput is null
            ? _text.GetString("AudioOutput_Idle")
            : string.Format(_text.GetString("AudioOutput_Details"), snapshot.Device?.Name ?? "—",
            (snapshot.DsdRate ?? snapshot.Source?.SampleRate)?.ToString() ?? "—",
            snapshot.DsdRate.HasValue ? "1" : snapshot.SourceBitsPerSample?.ToString() ?? "—",
            snapshot.Source?.Channels.ToString() ?? "—", snapshot.ApiOutput?.SampleRate.ToString() ?? "—",
            snapshot.ApiOutput?.SampleFormat ?? "—",
            snapshot.DsdRate.HasValue ? FormatDsd(_text, snapshot)
                : _text.GetString(snapshot.HasSoftwareProcessing ? "AudioOutput_Processing" : "AudioOutput_NoProcessing"),
            _text.GetString(snapshot.EffectiveMode == AudioOutputMode.Exclusive ? "AudioOutput_ExclusiveMode" : "AudioOutput_SharedMode"),
            snapshot.ApiOutput?.Channels.ToString() ?? "—");
        if (snapshot.Failure is not { } failure)
        {
            OutputFailure.IsOpen = false;
            return;
        }
        var exclusive = snapshot.EffectiveMode == AudioOutputMode.Exclusive;
        var (reason, action) = failure.Code switch
        {
            AudioOutputFailureCode.DeviceUnavailable => ("DeviceDisconnected", Recovery.ChooseDevice),
            AudioOutputFailureCode.DoPUnavailable => ("DopUnavailable", Recovery.Pcm),
            AudioOutputFailureCode.SampleRateMismatch => ("SampleRateMismatch", Recovery.Conversion),
            AudioOutputFailureCode.FormatUnavailable when exclusive => ("ExclusiveUnavailable", Recovery.Shared),
            AudioOutputFailureCode.FormatUnavailable => ("FormatUnavailable", Recovery.ChooseDevice),
            AudioOutputFailureCode.TimedOut => ("TimedOut", Recovery.Retry),
            _ => ("OpenFailed", Recovery.Retry)
        };
        ShowFailure(reason, failure.Detail, action, exclusive && failure.Code != AudioOutputFailureCode.DeviceUnavailable);
    }

    private void ShowDevicesError(Exception ex) =>
        ShowFailure("DevicesFailed", ex.Message, Recovery.RefreshDevices, false);

    private void ShowFailure(string reason, string detail, Recovery primary, bool offerShared)
    {
        if (!OutputFailure.IsOpen || _recovery != primary || OutputErrorText.Text != detail)
            OutputFailureDetails.IsExpanded = false;
        _recovery = primary;
        _offerShared = offerShared;
        OutputFailure.Title = _text.GetString("AudioOutput_" + reason);
        OutputErrorText.Text = detail;
        OutputFailureDetails.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        OutputRecoveryButton.Content = ActionText(primary);
        OutputMoreButton.Visibility = primary == Recovery.RefreshDevices ? Visibility.Collapsed : Visibility.Visible;
        OutputFailure.IsOpen = true;
    }

    private string ActionText(Recovery action) => _text.GetString(action switch
    {
        Recovery.Pcm => "AudioOutput_UsePcm",
        Recovery.ChooseDevice => "AudioOutput_ChooseDevice",
        Recovery.Conversion => "AudioOutput_AllowConversion/Content",
        Recovery.Shared => "AudioOutput_UseShared/Content",
        _ => "AudioOutput_Retry/Content"
    });

    private void OutputActionsMenu_Opening(object sender, object args)
    {
        OutputActionsMenu.Items.Clear();
        foreach (var action in new[] { Recovery.ChooseDevice, Recovery.Retry, Recovery.Shared })
        {
            if (action == _recovery || (action == Recovery.Shared && !_offerShared)) continue;
            var item = new MenuFlyoutItem { Text = ActionText(action) };
            item.Click += async (_, _) => await RecoverAsync(action);
            OutputActionsMenu.Items.Add(item);
        }
    }

    private async void OutputRecovery_Click(object sender, RoutedEventArgs args) => await RecoverAsync(_recovery);

    private Task RecoverAsync(Recovery action)
    {
        if (action == Recovery.ChooseDevice)
        {
            DeviceSelector.Focus(FocusState.Keyboard);
            DeviceSelector.StartBringIntoView();
            DeviceSelector.IsDropDownOpen = true;
            return Task.CompletedTask;
        }
        if (action == Recovery.RefreshDevices)
        {
            RefreshDevices();
            return Task.CompletedTask;
        }
        AudioOutputRetry? retry = action switch
        {
            Recovery.Pcm => new() { UsePcm = true },
            Recovery.Shared => new(UseSharedMode: true),
            Recovery.Conversion => new(AllowSampleRateConversion: true),
            _ => null
        };
        return RunAsync(token => _playback.RetryOutputAsync(retry, token));
    }

    private async void Selection_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (_updating || _busy || DeviceSelector.SelectedItem is not AudioOutputDevice device || ModeSelector.SelectedIndex < 0) return;
        var mode = (AudioOutputMode)ModeSelector.SelectedIndex;
        var dsd = ReferenceEquals(sender, DsdSelector) && mode == AudioOutputMode.Exclusive && device.Id != "auto" && DsdSelector.SelectedIndex >= 0
            ? (DsdOutputMode)DsdSelector.SelectedIndex : DsdOutputMode.Pcm;
        await ApplyPreferencesAsync(new(device.Id, mode) { DsdMode = dsd });
    }

    internal Task ResetOutputAsync() => ApplyPreferencesAsync(new());

    private async Task ApplyPreferencesAsync(AudioOutputPreferences preferences)
    {
        try { _store.Save(preferences); }
        catch (Exception ex) { ShowPreferenceError(preferences, ex); return; }
        PreferenceFailure.IsOpen = false;
        SelectPreferences(preferences);
        await RunAsync(token => _playback.SetOutputPreferencesAsync(preferences, token));
    }

    private void SelectPreferences(AudioOutputPreferences preferences)
    {
        _updating = true;
        try
        {
            DeviceSelector.SelectedItem = DeviceSelector.Items.OfType<AudioOutputDevice>().FirstOrDefault(d => d.Id == preferences.DeviceId);
            UpdateModes(preferences);
        }
        finally { _updating = false; }
    }

    private void ShowPreferenceError(AudioOutputPreferences preferences, Exception ex)
    {
        _unsavedPreferences = preferences;
        SelectPreferences(_output.OutputPreferences);
        PreferenceErrorText.Text = ex.Message;
        PreferenceFailureDetails.IsExpanded = false;
        PreferenceFailure.IsOpen = true;
        PreferenceFailure.StartBringIntoView();
    }

    private void PreferenceFailure_Closed(InfoBar sender, InfoBarClosedEventArgs args) => _unsavedPreferences = null;
    private async void PreferenceRetry_Click(object sender, RoutedEventArgs args)
    {
        if (_unsavedPreferences is { } preferences) await ApplyPreferencesAsync(preferences);
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_busy || _lifetime is null) return;
        var lifetime = _lifetime;
        _busy = true;
        DsdSelector.IsEnabled = false;
        DeviceSelector.IsEnabled = ModeSelector.IsEnabled = OutputRecoveryButton.IsEnabled =
            OutputMoreButton.IsEnabled = PreferenceRetryButton.IsEnabled = false;
        // A committed output choice belongs to playback, even when this flyout unloads.
        try { await action(CancellationToken.None); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (lifetime.IsCancellationRequested) return;
            var output = _output.Output;
            if (output.Failure is not null || ex is System.IO.FileNotFoundException) Render(output);
            else ShowFailure("OpenFailed", ex.Message, Recovery.Retry, output.EffectiveMode == AudioOutputMode.Exclusive);
        }
        finally
        {
            _busy = false;
            SelectPreferences(_output.OutputPreferences);
            DeviceSelector.IsEnabled = ModeSelector.IsEnabled = OutputRecoveryButton.IsEnabled =
                OutputMoreButton.IsEnabled = PreferenceRetryButton.IsEnabled = true;
        }
    }
}
