using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Pages;

public sealed partial class SettingsPage
{
    private readonly Services.PlayerOptionStore _store = App.Services.GetRequiredService<Services.PlayerOptionStore>();
    private readonly PlaybackCoordinator _queue = App.Services.GetRequiredService<PlaybackCoordinator>();
    private event Action<PlayerOptions>? RefreshControls;
    private bool _refreshing;

    private void InitializeOptions()
    {
        Choice(PrefLanguage, "Language", new string[] { "", "zh-CN", "en-US" }, o => o.Language, (o, v) => o with { Language = v });
        Toggle(PrefRestoreQueue, "RestoreQueue", o => o.RestoreQueue, (o, v) => o with { RestoreQueue = v });
        Toggle(PrefRememberWindow, "RememberWindow", o => o.RememberWindow, (o, v) => o with { RememberWindow = v });
        Toggle(PrefMinimizeOnClose, "MinimizeOnClose", o => o.MinimizeOnClose, (o, v) => o with { MinimizeOnClose = v });
        Toggle(PrefResumeVideo, "ResumeVideo", o => o.ResumeVideo, (o, v) => o with { ResumeVideo = v });
        Toggle(PrefResumeAudio, "ResumeAudio", o => o.ResumeAudio, (o, v) => o with { ResumeAudio = v });
        Toggle(PrefRememberVolume, "RememberVolume", o => o.RememberVolume, (o, v) => o with { RememberVolume = v });
        Toggle(PrefRememberSpeed, "RememberSpeed", o => o.RememberSpeed, (o, v) => o with { RememberSpeed = v });
        Choice(PrefSeekSeconds, "SeekSeconds", new int[] { 0, 5, 10, 15, 30, 60 }, o => o.SeekSeconds, (o, v) => o with { SeekSeconds = v });
        Choice(PrefTimer, "Timer", new int[] { 0, 15, 30, 60, -1 }, o => _queue.SleepMinutes, null);
        Choice(PrefAspect, "Aspect", new int[] { 0, 1, 2, 3, 4 }, o => o.Aspect, (o, v) => o with { Aspect = v });
        Toggle(PrefNextEpisode, "NextEpisode", o => o.NextEpisode, (o, v) => o with { NextEpisode = v });
        Toggle(PrefMiniOnBack, "MiniOnBack", o => o.MiniOnBack, (o, v) => o with { MiniOnBack = v });
        Choice(PrefAudioLanguage, "AudioLanguage", new string[] { "", "zh", "en", "ja", "ko", "fr", "de", "es" }, o => o.AudioLanguage, (o, v) => o with { AudioLanguage = v });
        Choice(PrefSubtitleMode, "SubtitleMode", new int[] { 0, 1, 2 }, o => o.SubtitleMode, (o, v) => o with { SubtitleMode = v });
        Choice(PrefSubtitleLanguage, "SubtitleLanguage", new string[] { "", "zh", "en", "ja", "ko", "fr", "de", "es" }, o => o.SubtitleLanguage, (o, v) => o with { SubtitleLanguage = v });
        Toggle(PrefAutoSubtitles, "AutoSubtitles", o => o.AutoSubtitles, (o, v) => o with { AutoSubtitles = v });
        Choice(PrefSubtitleSize, "SubtitleSize", new int[] { 32, 42, 55, 68, 80 }, o => o.SubtitleSize, (o, v) => o with { SubtitleSize = v });
        Choice(PrefSubtitlePosition, "SubtitlePosition", new int[] { 60, 70, 80, 90, 95, 100 }, o => o.SubtitlePosition, (o, v) => o with { SubtitlePosition = v });
        Choice(PrefSubtitleOutline, "SubtitleOutline", new int[] { 0, 1, 2, 3, 4, 5 }, o => o.SubtitleOutline, (o, v) => o with { SubtitleOutline = v });
        Choice(PrefSubtitleBackground, "SubtitleBackground", new int[] { 0, 25, 50, 75, 100 }, o => o.SubtitleBackground, (o, v) => o with { SubtitleBackground = v });
        Choice(PrefLyricSize, "LyricSize", new int[] { 0, 18, 20, 22, 24, 28, 32 }, o => o.LyricSize, (o, v) => o with { LyricSize = v });
        Choice(PrefLyricAlignment, "LyricAlignment", new int[] { 0, 1, 2 }, o => o.LyricAlignment, (o, v) => o with { LyricAlignment = v });
        Toggle(PrefGapless, "Gapless", o => o.Gapless, (o, v) => o with { Gapless = v });
        Toggle(PrefFixedExclusiveRate, "FixedExclusiveRate", o => o.FixedExclusiveRate, (o, v) => o with { FixedExclusiveRate = v });
        RefreshControls += o => PrefFixedExclusiveRate.IsEnabled = o.Gapless;
        Toggle(PrefShowTranslation, "ShowTranslation", o => o.ShowTranslation, (o, v) => o with { ShowTranslation = v });
        Choice(PrefReplayGain, "ReplayGain", new int[] { 0, 1, 2 }, o => o.ReplayGain, (o, v) => o with { ReplayGain = v });
        Toggle(PrefRecordHistory, "RecordHistory", o => o.RecordHistory, (o, v) => o with { RecordHistory = v });
        RefreshControls += o =>
        {
            if (PrefVideoDevice.ItemsSource is System.Collections.Generic.List<Koukei.Audio.AudioOutputDevice> all)
                PrefVideoDevice.SelectedItem = all.Find(d => d.Id == o.VideoDevice);
        };
        PrefVideoDevice.SelectionChanged += async (_, _) =>
        {
            if (!_refreshing && PrefVideoDevice.SelectedItem is Koukei.Audio.AudioOutputDevice selected)
                await SaveOptionAsync(o => o with { VideoDevice = selected.Id });
        };
        RefreshOptions();
    }

    private async void LoadVideoDevices(object sender, RoutedEventArgs args)
    {
        try
        {
            var devices = await _queue.GetOutputDevicesAsync();
            if (!PrefVideoDevice.IsLoaded) return;
            var all = new System.Collections.Generic.List<Koukei.Audio.AudioOutputDevice>
            {
                new("auto", T("AudioOutput_DefaultDevice"), true)
            };
            all.AddRange(devices);
            var device = _store.Current.VideoDevice;
            if (!all.Exists(d => d.Id == device))
                all.Add(new(device, string.Format(T("AudioOutput_UnavailableDevice"), device), false, false));
            PrefVideoDevice.ItemsSource = all;
            RefreshOptions();
        }
        catch (Exception ex) { App.WriteStartupDiagnostic("Video device list unavailable.", ex); }
    }

    private void SleepTimerChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(RefreshOptions);

    private void RefreshOptions()
    {
        _refreshing = true;
        try
        {
            RefreshControls?.Invoke(_store.Current);
            PrefTimer.IsEnabled = _queue.Snapshot.CurrentItem is not null;
            PrefSubtitleLanguage.IsEnabled = _store.Current.SubtitleMode == 1;
        }
        finally { _refreshing = false; }
    }

    private void Toggle(ToggleSwitch control, string key, Func<PlayerOptions, bool> get, Func<PlayerOptions, bool, PlayerOptions> set)
    {
        AutomationProperties.SetName(control, T("Opt" + key + "/Text"));
        RefreshControls += o => control.IsOn = get(o);
        control.Toggled += async (_, _) =>
        {
            if (_refreshing) return;
            var selected = control.IsOn;
            await SaveOptionAsync(o => set(o, selected));
        };
    }

    private void Choice<TValue>(ComboBox control, string key, TValue[] values, Func<PlayerOptions, TValue> get,
        Func<PlayerOptions, TValue, PlayerOptions>? set)
    {
        AutomationProperties.SetName(control, T("Opt" + key + "/Header"));
        control.ItemsSource = T("Options" + key + "Values").Split('|');
        RefreshControls += o => control.SelectedIndex = Math.Max(0, Array.IndexOf(values, get(o)));
        control.SelectionChanged += async (_, _) =>
        {
            if (_refreshing || control.SelectedIndex < 0) return;
            var selected = values[control.SelectedIndex];
            if (set is null) _queue.SetSleepTimer(Convert.ToInt32(selected));
            else await SaveOptionAsync(o => set(o, selected));
        };
    }

    private Task SaveOptionAsync(Func<PlayerOptions, PlayerOptions> change) => RunAsync(() => ApplyOptionsAsync(change));

    private async Task ApplyOptionsAsync(Func<PlayerOptions, PlayerOptions> change)
    {
        try
        {
            var previousDisplay = _store.Current.DisplayOptions();
            var display = change(_store.Current).DisplayOptions();
            var video = App.Services.GetRequiredService<Koukei.Video.IVideoPlaybackService>() as Koukei.Video.IVideoAdjustments;
            var original = _store.Current.AudioEffects();
            var effects = change(_store.Current).AudioEffects();
            var audio = App.Services.GetRequiredService<Koukei.Audio.MpvAudioPlaybackService>();
            try
            {
                if (display != previousDisplay && video is not null) await video.ConfigureAsync(display);
                if (effects != original) await audio.ApplyEffectsAsync(effects);
                await _history.ChangeTrackingAsync(() => _store.Update(change));
            }
            catch
            {
                if (display != previousDisplay && video is not null) await video.ConfigureAsync(previousDisplay);
                if (effects != original) await audio.ApplyEffectsAsync(original);
                throw;
            }
            Shell?.RefreshHome();
        }
        finally { RefreshOptions(); }
    }

    private async void ResetOptions_Click(object sender, RoutedEventArgs args)
    {
        var group = ((Button)sender).Tag as string;
        await RunAsync(() => ResetGroupAsync(group));
    }

    private async Task ResetGroupAsync(string? group)
    {
        var defaults = new PlayerOptions();
        await ApplyOptionsAsync(o => group switch
        {
            "Appearance" => o with { Language = defaults.Language },
            "General" => o with { RestoreQueue = defaults.RestoreQueue, RememberWindow = defaults.RememberWindow, MinimizeOnClose = defaults.MinimizeOnClose },
            "Playback" => o with { ResumeVideo = defaults.ResumeVideo, ResumeAudio = defaults.ResumeAudio, RememberVolume = defaults.RememberVolume, RememberSpeed = defaults.RememberSpeed, SeekSeconds = defaults.SeekSeconds },
            "Video" => o with { Aspect = defaults.Aspect, VideoDevice = "auto", NextEpisode = defaults.NextEpisode, MiniOnBack = defaults.MiniOnBack },
            "Tracks" => o with { AudioLanguage = defaults.AudioLanguage, SubtitleMode = defaults.SubtitleMode, SubtitleLanguage = defaults.SubtitleLanguage, AutoSubtitles = defaults.AutoSubtitles, SubtitleSize = defaults.SubtitleSize, SubtitlePosition = defaults.SubtitlePosition, SubtitleOutline = defaults.SubtitleOutline, SubtitleBackground = defaults.SubtitleBackground },
            "Music" => o with { Gapless = false, FixedExclusiveRate = false, LyricSize = defaults.LyricSize, LyricAlignment = defaults.LyricAlignment, ShowTranslation = defaults.ShowTranslation, ReplayGain = defaults.ReplayGain, Bass = 0, Mid = 0, Treble = 0 },
            "Privacy" => o with { RecordHistory = defaults.RecordHistory },
            _ => o
        });
        if (group == "Appearance") SelectTheme(ThemeHelper.RootTheme = ElementTheme.Default);
        if (group == "Playback") _queue.SetSleepTimer(0);
        if (group == "Video") await VideoOptions.ResetDecoderAsync();
        if (group == "Output") await MusicOutput.ResetOutputAsync();
    }

    private async void Equalizer_Click(object sender, RoutedEventArgs args)
    {
        var o = _store.Current;
        var root = new StackPanel { Spacing = 8 };
        var preset = new ComboBox { ItemsSource = T("OptionsPresets").Split('|'), PlaceholderText = T("OptionsPreset"),
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiGlassComboBoxStyle"] };
        AutomationProperties.SetName(preset, T("OptionsPreset"));
        root.Children.Add(preset);
        var names = T("OptionsBands").Split('|');
        var sliders = new Slider[3];
        void Apply(int[] values)
        {
            for (int i = 0; i < sliders.Length; i++) sliders[i].Value = values[i];
        }
        for (int i = 0; i < sliders.Length; i++)
        {
            var slider = sliders[i] = new Slider { Minimum = -12, Maximum = 12, StepFrequency = 1, Header = names[i] + " (dB)" };
            AutomationProperties.SetName(slider, names[i]);
            root.Children.Add(slider);
        }
        Apply([o.Bass, o.Mid, o.Treble]);
        preset.SelectionChanged += (_, _) => Apply(preset.SelectedIndex switch
        {
            1 => [5, 0, -1], 2 => [-2, 4, 1], 3 => [-2, 0, 4], _ => [0, 0, 0]
        });
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = T("OptionsEqualizer"), Content = root,
            PrimaryButtonText = T("OptionsConfirm"), CloseButtonText = T("PlayerSettings_Cancel") };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await SaveOptionAsync(p => p with { Bass = (int)sliders[0].Value, Mid = (int)sliders[1].Value, Treble = (int)sliders[2].Value });
    }

    private async void CleanMissing_Click(object sender, RoutedEventArgs args) =>
        await RunAsync(async () =>
        {
            await _history.RemoveUnavailableAsync();
            Shell?.RefreshHome();
            RefreshHistory();
        }, "PlayerSettings_HistoryFailed");
}
