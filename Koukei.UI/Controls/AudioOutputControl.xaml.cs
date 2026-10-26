using Koukei.Audio;
using Koukei.Application.Playback;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Koukei.UI.Controls;

public sealed partial class AudioOutputControl : UserControl
{
    private readonly IAudioOutputService _output = App.Services.GetRequiredService<IAudioOutputService>();
    private readonly IPlaybackService _playback = App.Services.GetRequiredService<IPlaybackService>();
    private readonly ResourceLoader _text = new();
    private CancellationTokenSource? _lifetime;
    private bool _updating;
    private bool _busy;
    public AudioOutputControl() => InitializeComponent();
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
            ModeSelector.SelectedIndex = (int)_output.OutputPreferences.Mode;
            Render(_output.Output);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowError(ex); }
        finally { if (ReferenceEquals(lifetime, _lifetime)) _updating = false; }
    }
    private void Control_Unloaded(object sender, RoutedEventArgs args)
    {
        _output.OutputChanged -= Output_Changed;
        _output.OutputDevicesChanged -= Devices_Changed;
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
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
                try { ApplyDevices(devices); }
                finally { _updating = updating; }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (_lifetime is not null) ShowError(ex); }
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
    private void Render(AudioOutputSnapshot snapshot)
    {
        OutputDetails.Text = string.Format(_text.GetString("AudioOutput_Details"), snapshot.Device?.Name ?? "—",
            snapshot.Source?.SampleRate.ToString() ?? "—", snapshot.SourceBitsPerSample?.ToString() ?? "—",
            snapshot.Source?.Channels.ToString() ?? "—", snapshot.ApiOutput?.SampleRate.ToString() ?? "—",
            snapshot.ApiOutput?.SampleFormat ?? "—",
            _text.GetString(snapshot.HasSoftwareProcessing ? "AudioOutput_Processing" : "AudioOutput_NoProcessing"),
            _text.GetString(snapshot.EffectiveMode == AudioOutputMode.Exclusive ? "AudioOutput_ExclusiveMode" : "AudioOutput_SharedMode"),
            snapshot.ApiOutput?.Channels.ToString() ?? "—");
        OutputFailure.IsOpen = snapshot.Failure is not null;
        OutputFailure.Message = snapshot.Failure?.Detail;
    }
    private async void Selection_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (_updating || _busy || DeviceSelector.SelectedItem is not AudioOutputDevice device || ModeSelector.SelectedIndex < 0) return;
        var preferences = new AudioOutputPreferences(device.Id, (AudioOutputMode)ModeSelector.SelectedIndex);
        try { App.Services.GetRequiredService<Koukei.UI.Services.AudioOutputPreferenceStore>().Save(preferences); }
        catch (Exception ex) { ShowError(ex); return; }
        await RunAsync(token => _playback.SetOutputPreferencesAsync(preferences, token));
    }
    private async void Retry_Click(object sender, RoutedEventArgs args) => await RunAsync(token => _playback.RetryOutputAsync(cancellationToken: token));
    private async void Shared_Click(object sender, RoutedEventArgs args) => await RunAsync(token => _playback.RetryOutputAsync(new(UseSharedMode: true), token));
    private async void Conversion_Click(object sender, RoutedEventArgs args) => await RunAsync(token => _playback.RetryOutputAsync(new(AllowSampleRateConversion: true), token));
    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_busy || _lifetime is null) return;
        var lifetime = _lifetime;
        _busy = true;
        DeviceSelector.IsEnabled = ModeSelector.IsEnabled = false;
        // A committed output choice belongs to playback, even when this flyout unloads.
        try { await action(CancellationToken.None); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { if (!lifetime.IsCancellationRequested) ShowError(ex); }
        finally { _busy = false; DeviceSelector.IsEnabled = ModeSelector.IsEnabled = true; }
    }
    private void ShowError(Exception ex) { OutputFailure.Message = ex.Message; OutputFailure.IsOpen = true; }
}
