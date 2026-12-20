using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Koukei.UI.Helpers;
using Koukei.Video;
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
        Toggle(PrefMinimizeToTray, "MinimizeToTray", o => o.MinimizeToTray, (o, v) => o with { MinimizeToTray = v });
        Toggle(PrefHideSystemMediaDetails, "HideSystemMediaDetails", o => o.HideSystemMediaDetails, (o, v) => o with { HideSystemMediaDetails = v });
        Toggle(PrefRememberMiniPin, "RememberMiniPin", o => o.RememberMiniPin, (o, v) => o with { RememberMiniPin = v });
        Toggle(PrefMinimizeOnClose, "MinimizeOnClose", o => o.MinimizeOnClose, (o, v) => o with { MinimizeOnClose = v });
        Toggle(PrefResumeVideo, "ResumeVideo", o => o.ResumeVideo, (o, v) => o with { ResumeVideo = v });
        Toggle(PrefResumeAudio, "ResumeAudio", o => o.ResumeAudio, (o, v) => o with { ResumeAudio = v });
        Toggle(PrefRememberVolume, "RememberVolume", o => o.RememberVolume, (o, v) => o with { RememberVolume = v });
        Toggle(PrefRememberSpeed, "RememberSpeed", o => o.RememberSpeed, (o, v) => o with { RememberSpeed = v });
        Choice(PrefSeekSeconds, "SeekSeconds", new int[] { 0, 5, 10, 15, 30, 60 }, o => o.SeekSeconds, (o, v) => o with { SeekSeconds = v });
        Choice(PrefTimer, "Timer", new int[] { 0, 15, 30, 60, -1 }, o => _queue.SleepMinutes, null);
        RefreshControls += _ => (VideoOptionsHost.Content as Controls.VideoPlaybackOptionsControl)?.RefreshColorOptions();
        Choice(PrefStartPaused, "StartPaused", new[] { false, true },
            o => o.VideoBehavior.StartPaused, (o, v) => o with { VideoBehavior = o.VideoBehavior with { StartPaused = v } });
        Choice(PrefResumeRewind, "ResumeRewind", new[] { 0, 2, 3, 5, 10 },
            o => o.VideoBehavior.ResumeRewind, (o, v) => o with { VideoBehavior = o.VideoBehavior with { ResumeRewind = v } });
        Choice(PrefEndAction, "EndAction", Enum.GetValues<VideoEndAction>(),
            o => o.VideoBehavior.EndAction, (o, v) => o with { VideoBehavior = o.VideoBehavior with { EndAction = v } });
        Choice(PrefPauseOnMinimize, "PauseOnMinimize", new[] { false, true },
            o => o.VideoBehavior.PauseOnMinimize, (o, v) => o with { VideoBehavior = o.VideoBehavior with { PauseOnMinimize = v } });
        Choice(PrefResumeOnRestore, "ResumeOnRestore", new[] { false, true },
            o => o.VideoBehavior.ResumeOnRestore, (o, v) => o with { VideoBehavior = o.VideoBehavior with { ResumeOnRestore = v } });
        Choice(PrefPauseOnLock, "PauseOnLock", new[] { false, true },
            o => o.VideoBehavior.PauseOnLock, (o, v) => o with { VideoBehavior = o.VideoBehavior with { PauseOnLock = v } });
        Choice(PrefMinimizeOnDisplayLoss, "MinimizeOnDisplayLoss", new[] { false, true },
            o => o.VideoBehavior.MinimizeOnDisplayLoss, (o, v) => o with { VideoBehavior = o.VideoBehavior with { MinimizeOnDisplayLoss = v } });
        Choice(PrefPauseOnDeviceLoss, "PauseOnDeviceLoss", new[] { false, true },
            o => o.VideoBehavior.PauseOnDeviceLoss, (o, v) => o with { VideoBehavior = o.VideoBehavior with { PauseOnDeviceLoss = v } });
        Choice(PrefClick, "Click", Enum.GetValues<VideoClickAction>(),
            o => o.VideoInteraction.Click, (o, v) => o with { VideoInteraction = o.VideoInteraction with { Click = v } });
        Choice(PrefDoubleClick, "DoubleClick", Enum.GetValues<VideoClickAction>(),
            o => o.VideoInteraction.DoubleClick, (o, v) => o with { VideoInteraction = o.VideoInteraction with { DoubleClick = v } });
        Choice(PrefMiddleClick, "MiddleClick", Enum.GetValues<VideoClickAction>(),
            o => o.VideoInteraction.MiddleClick, (o, v) => o with { VideoInteraction = o.VideoInteraction with { MiddleClick = v } });
        Choice(PrefWheel, "Wheel", Enum.GetValues<VideoWheelAction>(),
            o => o.VideoInteraction.Wheel, (o, v) => o with { VideoInteraction = o.VideoInteraction with { Wheel = v } });
        Choice(PrefCtrlWheel, "CtrlWheel", Enum.GetValues<VideoWheelAction>(),
            o => o.VideoInteraction.CtrlWheel, (o, v) => o with { VideoInteraction = o.VideoInteraction with { CtrlWheel = v } });
        Choice(PrefShiftWheel, "ShiftWheel", Enum.GetValues<VideoWheelAction>(),
            o => o.VideoInteraction.ShiftWheel, (o, v) => o with { VideoInteraction = o.VideoInteraction with { ShiftWheel = v } });
        Choice(PrefVolumeStep, "VolumeStep", new[] { 1, 2, 5, 10 },
            o => o.VideoInteraction.VolumeStep, (o, v) => o with { VideoInteraction = o.VideoInteraction with { VolumeStep = v } });
        Choice(PrefHideDelayMs, "HideDelayMs", new[] { 1000, 2000, 2500, 3000, 5000, 0 },
            o => o.VideoInteraction.HideDelayMs, (o, v) => o with { VideoInteraction = o.VideoInteraction with { HideDelayMs = v } });
        Choice(PrefHideCursor, "HideCursor", new[] { false, true },
            o => o.VideoInteraction.HideCursor, (o, v) => o with { VideoInteraction = o.VideoInteraction with { HideCursor = v } });
        Choice(PrefPreview, "Preview", new[] { false, true },
            o => o.VideoInteraction.Preview, (o, v) => o with { VideoInteraction = o.VideoInteraction with { Preview = v } });
        Choice(PrefPauseWhileSeeking, "PauseWhileSeeking", new[] { false, true },
            o => o.VideoInteraction.PauseWhileSeeking, (o, v) => o with { VideoInteraction = o.VideoInteraction with { PauseWhileSeeking = v } });
        Choice(PrefAspect, "Aspect", new int[] { 0, 1, 2, 3, 4 }, o => o.Aspect, (o, v) => o with { Aspect = v });
        Toggle(PrefNextEpisode, "NextEpisode", o => o.NextEpisode, (o, v) => o with { NextEpisode = v });
        Toggle(PrefMiniOnBack, "MiniOnBack", o => o.MiniOnBack, (o, v) => o with { MiniOnBack = v });
        string[] languages = ["", "zh", "en", "ja", "ko", "fr", "de", "es", "zh-Hans", "zh-Hant"];
        Choice(PrefAudioLanguage, "AudioLanguage", languages, o => o.AudioLanguage, (o, v) => o with { AudioLanguage = v });
        Choice(PrefSubtitleMode, "SubtitleMode", new int[] { 0, 1, 2 }, o => o.SubtitleMode, (o, v) => o with { SubtitleMode = v });
        Choice(PrefSubtitleLanguage, "SubtitleLanguage", languages, o => o.SubtitleLanguage, (o, v) => o with { SubtitleLanguage = v });
        Choice(PrefSecondAudio, "SecondAudio", languages,
            o => o.TrackSelection.SecondAudio, (o, v) => o with { TrackSelection = o.TrackSelection with { SecondAudio = v } });
        Choice(PrefThirdAudio, "ThirdAudio", languages,
            o => o.TrackSelection.ThirdAudio, (o, v) => o with { TrackSelection = o.TrackSelection with { ThirdAudio = v } });
        Choice(PrefSecondSubtitle, "SecondSubtitle", languages,
            o => o.TrackSelection.SecondSubtitle, (o, v) => o with { TrackSelection = o.TrackSelection with { SecondSubtitle = v } });
        Choice(PrefThirdSubtitle, "ThirdSubtitle", languages,
            o => o.TrackSelection.ThirdSubtitle, (o, v) => o with { TrackSelection = o.TrackSelection with { ThirdSubtitle = v } });
        Choice(PrefSource, "Source", Enum.GetValues<SubtitleSource>(),
            o => o.TrackSelection.Source, (o, v) => o with { TrackSelection = o.TrackSelection with { Source = v } });
        Choice(PrefPreferBilingual, "PreferBilingual", new[] { false, true },
            o => o.TrackSelection.PreferBilingual, (o, v) => o with { TrackSelection = o.TrackSelection with { PreferBilingual = v } });
        Choice(PrefForcedFallback, "ForcedFallback", new[] { false, true },
            o => o.TrackSelection.ForcedFallback, (o, v) => o with { TrackSelection = o.TrackSelection with { ForcedFallback = v } });
        Choice(PrefPreferOriginal, "PreferOriginal", new[] { false, true },
            o => o.TrackSelection.PreferOriginal, (o, v) => o with { TrackSelection = o.TrackSelection with { PreferOriginal = v } });
        Choice(PrefAvoidCommentary, "AvoidCommentary", new[] { false, true },
            o => o.TrackSelection.AvoidCommentary, (o, v) => o with { TrackSelection = o.TrackSelection with { AvoidCommentary = v } });
        Choice(PrefRememberSeries, "RememberSeries", new[] { false, true },
            o => o.TrackSelection.RememberSeries, (o, v) => o with { TrackSelection = o.TrackSelection with { RememberSeries = v } });
        Choice(PrefScanFolders, "ScanFolders", new[] { false, true },
            o => o.TrackSelection.ScanFolders, (o, v) => o with { TrackSelection = o.TrackSelection with { ScanFolders = v } });
        Choice(PrefPreset, "Preset", Enum.GetValues<RenderPreset>(),
            o => o.Rendering.Preset, (o, v) => o with { Rendering = o.Rendering with { Preset = v } });
        Choice(PrefUpscale, "Upscale", new[] { "", "bilinear", "lanczos", "spline36", "ewa_lanczossharp" },
            o => o.Rendering.Upscale, (o, v) => o with { Rendering = o.Rendering with { Upscale = v } });
        Choice(PrefDownscale, "Downscale", new[] { "", "bilinear", "hermite", "mitchell", "lanczos" },
            o => o.Rendering.Downscale, (o, v) => o with { Rendering = o.Rendering with { Downscale = v } });
        Choice(PrefChroma, "Chroma", new[] { "", "bilinear", "bicubic_fast", "spline36", "lanczos" },
            o => o.Rendering.Chroma, (o, v) => o with { Rendering = o.Rendering with { Chroma = v } });
        Choice(PrefDeband, "Deband", new[] { "", "no", "yes" },
            o => o.Rendering.Deband, (o, v) => o with { Rendering = o.Rendering with { Deband = v } });
        Choice(PrefDeinterlace, "Deinterlace", new[] { "no", "auto", "yes" },
            o => o.Rendering.Deinterlace, (o, v) => o with { Rendering = o.Rendering with { Deinterlace = v } });
        Choice(PrefDither, "Dither", new[] { "", "auto", "no", "8", "10" },
            o => o.Rendering.Dither, (o, v) => o with { Rendering = o.Rendering with { Dither = v } });
        Choice(PrefSync, "Sync", Enum.GetValues<VideoSyncMode>(),
            o => o.Rendering.Sync, (o, v) => o with { Rendering = o.Rendering with { Sync = v } });
        Choice(PrefDisplayIcc, "DisplayIcc", new[] { false, true },
            o => o.Rendering.DisplayIcc, (o, v) => o with { Rendering = o.Rendering with { DisplayIcc = v } });
        Toggle(PrefAutoSubtitles, "AutoSubtitles", o => o.AutoSubtitles, (o, v) => o with { AutoSubtitles = v });
        RefreshControls += o => (SubtitleStyleHost.Content as Controls.SubtitleStyleEditor)?.Refresh(o.DisplayOptions());
        Choice(PrefLyricSize, "LyricSize", new int[] { 0, 18, 20, 22, 24, 28, 32 }, o => o.LyricSize, (o, v) => o with { LyricSize = v });
        Choice(PrefLyricAlignment, "LyricAlignment", new int[] { 0, 1, 2 }, o => o.LyricAlignment, (o, v) => o with { LyricAlignment = v });
        Toggle(PrefShowTranslation, "ShowTranslation", o => o.ShowTranslation, (o, v) => o with { ShowTranslation = v });
        Toggle(PrefShowRomanization, "ShowRomanization", o => o.ShowRomanization, (o, v) => o with { ShowRomanization = v });
        Toggle(PrefHighlightLyricWords, "HighlightLyricWords", o => o.HighlightLyricWords, (o, v) => o with { HighlightLyricWords = v });
        Toggle(PrefSmoothLyricScrolling, "SmoothLyricScrolling", o => o.SmoothLyricScrolling, (o, v) => o with { SmoothLyricScrolling = v });
        Choice(PrefLyricFollowPosition, "LyricFollowPosition", new[] { 25, 40, 50 },
            o => o.LyricFollowPosition, (o, v) => o with { LyricFollowPosition = v });
        Choice(PrefLyricSpacing, "LyricSpacing", new[] { 0, 4, 8, 12 },
            o => o.LyricSpacing, (o, v) => o with { LyricSpacing = v });
        Choice(PrefLyricWeight, "LyricWeight", new[] { 0, 1, 2 },
            o => o.LyricWeight, (o, v) => o with { LyricWeight = v });
        Choice(PrefLyricOpacity, "LyricOpacity", new[] { 60, 70, 80, 90, 100 },
            o => o.LyricOpacity, (o, v) => o with { LyricOpacity = v });
        Toggle(PrefLyricCountdown, "LyricCountdown", o => o.LyricCountdown, (o, v) => o with { LyricCountdown = v });
        InitializeDesktopLyricsOptions();
        Toggle(PrefGapless, "Gapless", o => o.Gapless, (o, v) => o with { Gapless = v });
        Toggle(PrefFixedExclusiveRate, "FixedExclusiveRate", o => o.FixedExclusiveRate, (o, v) => o with { FixedExclusiveRate = v });
        RefreshControls += o => PrefFixedExclusiveRate.IsEnabled = o.Gapless;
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
            PrefSecondAudio.IsEnabled = PrefAudioLanguage.SelectedIndex > 0;
            PrefThirdAudio.IsEnabled = PrefSecondAudio.IsEnabled && PrefSecondAudio.SelectedIndex > 0;
            PrefSecondSubtitle.IsEnabled = PrefSubtitleLanguage.IsEnabled && PrefSubtitleLanguage.SelectedIndex > 0;
            PrefThirdSubtitle.IsEnabled = PrefSecondSubtitle.IsEnabled && PrefSecondSubtitle.SelectedIndex > 0;
            PrefScanFolders.IsEnabled = _store.Current.AutoSubtitles;
            PrefResumeRewind.IsEnabled = _store.Current.ResumeVideo;
            PrefResumeOnRestore.IsEnabled = _store.Current.VideoBehavior.PauseOnMinimize;
        }
        finally { _refreshing = false; }
    }

    private void Toggle(ToggleSwitch control, string key, Func<PlayerOptions, bool> get, Func<PlayerOptions, bool, PlayerOptions> set)
    {
        AutomationProperties.SetName(control, T("Opt" + key + "/Header"));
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
            var before = _store.Current;
            var next = change(before);
            var previousDisplay = before.DisplayOptions();
            var display = next.DisplayOptions();
            var player = App.Services.GetRequiredService<Koukei.Video.IVideoPlaybackService>();
            var video = player as Koukei.Video.IVideoAdjustments;
            var color = before.VideoColor != next.VideoColor ? player as Koukei.Video.IVideoColorOutput : null;
            var renderer = before.Rendering != next.Rendering ? player as MpvVideoPlaybackService : null;
            var editor = video as Koukei.Video.ISubtitlePresentation;
            var session = player.SessionId;
            var live = session != Guid.Empty && editor != null && previousDisplay.WithSubtitles(display) != previousDisplay;
            var currentDisplay = editor?.CurrentDisplay ?? previousDisplay;
            var original = before.AudioEffects();
            var effects = next.AudioEffects();
            var audio = App.Services.GetRequiredService<Koukei.Audio.MpvAudioPlaybackService>();
            try
            {
                if (live) await editor!.SetSubtitleStyleAsync(session, display with
                {
                    Position = _queue.SubtitlePositions(session).PrimaryPosition ?? display.Position
                });
                else if (display != previousDisplay && video is not null)
                    await video.ConfigureAsync(session == Guid.Empty ? display : display.WithSubtitles(currentDisplay));
                if (color is not null) await color.SetColorOptionsAsync(next.VideoColor);
                if (renderer != null) await renderer.SetRenderingAsync(next.Rendering);
                if (effects != original) await audio.ApplyEffectsAsync(effects);
                await _history.ChangeTrackingAsync(() => _store.UpdateAsync(change));
            }
            catch
            {
                if (renderer != null) await renderer.SetRenderingAsync(before.Rendering);
                if (color is not null) await color.SetColorOptionsAsync(before.VideoColor);
                if (live) await editor!.SetSubtitleStyleAsync(session, currentDisplay);
                else if (display != previousDisplay && video is not null) await video.ConfigureAsync(currentDisplay);
                if (effects != original) await audio.ApplyEffectsAsync(original);
                throw;
            }
            Shell?.RefreshHome();
        }
        finally { RefreshOptions(); }
    }

    private void ResetSubtitles_Click(object sender, RoutedEventArgs args) =>
        SubtitleEditor.Change(new PlayerOptions().DisplayOptions());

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
            "General" => o with { RestoreQueue = defaults.RestoreQueue, RememberWindow = defaults.RememberWindow, MinimizeOnClose = defaults.MinimizeOnClose,
                MinimizeToTray = defaults.MinimizeToTray,
                HideSystemMediaDetails = defaults.HideSystemMediaDetails,
                RememberMiniPin = defaults.RememberMiniPin },
            "Playback" => o with { ResumeVideo = defaults.ResumeVideo, ResumeAudio = defaults.ResumeAudio, RememberVolume = defaults.RememberVolume, RememberSpeed = defaults.RememberSpeed, SeekSeconds = defaults.SeekSeconds },
            "Video" => o with { Aspect = defaults.Aspect, VideoColor = defaults.VideoColor,
                VideoBehavior = defaults.VideoBehavior, Rendering = defaults.Rendering,
                VideoInteraction = o.VideoInteraction with
                { HideDelayMs = defaults.VideoInteraction.HideDelayMs, HideCursor = defaults.VideoInteraction.HideCursor,
                  Preview = defaults.VideoInteraction.Preview, PauseWhileSeeking = defaults.VideoInteraction.PauseWhileSeeking },
                NextEpisode = defaults.NextEpisode, MiniOnBack = defaults.MiniOnBack },
            "Mouse" => o with { VideoInteraction = defaults.VideoInteraction with
                { HideDelayMs = o.VideoInteraction.HideDelayMs, HideCursor = o.VideoInteraction.HideCursor,
                  Preview = o.VideoInteraction.Preview, PauseWhileSeeking = o.VideoInteraction.PauseWhileSeeking } },
            "Output" => o with { VideoDevice = defaults.VideoDevice },
            "DesktopLyrics" => o with { DesktopLyrics = defaults.DesktopLyrics },
            "Tracks" => o with { TrackSelection = defaults.TrackSelection, AudioLanguage = defaults.AudioLanguage, SubtitleMode = defaults.SubtitleMode, SubtitleLanguage = defaults.SubtitleLanguage, AutoSubtitles = defaults.AutoSubtitles, SubtitleAppearance = defaults.SubtitleAppearance, SubtitleSize = defaults.SubtitleSize, SubtitlePosition = defaults.SubtitlePosition, SubtitleOutline = defaults.SubtitleOutline, SubtitleBackground = defaults.SubtitleBackground },
            "Music" => o with
            {
                LyricSize = defaults.LyricSize, LyricAlignment = defaults.LyricAlignment,
                ShowTranslation = defaults.ShowTranslation, ShowRomanization = defaults.ShowRomanization,
                HighlightLyricWords = defaults.HighlightLyricWords, LyricCountdown = defaults.LyricCountdown,
                SmoothLyricScrolling = defaults.SmoothLyricScrolling,
                LyricFollowPosition = defaults.LyricFollowPosition, LyricSpacing = defaults.LyricSpacing,
                LyricWeight = defaults.LyricWeight, LyricOpacity = defaults.LyricOpacity,
                Gapless = defaults.Gapless, FixedExclusiveRate = defaults.FixedExclusiveRate,
                ReplayGain = defaults.ReplayGain, Bass = defaults.Bass, Mid = defaults.Mid, Treble = defaults.Treble
            },
            "Privacy" => o with { RecordHistory = defaults.RecordHistory },
            _ => o
        });
        if (group == "Appearance") SelectTheme(ThemeHelper.RootTheme = ElementTheme.Default);
        if (group == "Playback") _queue.SetSleepTimer(0);
        if (group == "DesktopLyrics") Shell?.ResetDesktopLyricsPosition();
        if (group == "Video") await ((Controls.VideoPlaybackOptionsControl)VideoOptionsHost.Content).ResetDecoderAsync();
        if (group == "Output") await ((Controls.AudioOutputControl)OutputHost.Content).ResetOutputAsync();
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
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var bass = (int)sliders[0].Value;
        var mid = (int)sliders[1].Value;
        var treble = (int)sliders[2].Value;
        await SaveOptionAsync(p => p with { Bass = bass, Mid = mid, Treble = treble });
    }

    private async void CleanMissing_Click(object sender, RoutedEventArgs args) =>
        await RunAsync(async () =>
        {
            await _history.RemoveUnavailableAsync();
            Shell?.RefreshHome();
            RefreshHistory();
        }, "PlayerSettings_HistoryFailed");
}
