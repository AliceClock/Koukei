using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Koukei.Video;
using Koukei.Mpv;
using KoukeiSonar.Exchange;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace Koukei.UI;

public partial class App : Microsoft.UI.Xaml.Application
{
    internal static ServiceProvider Services { get; private set; } = null!;
    internal static MainWindow? MainWindow { get; private set; }
    private static readonly Queue<AppActivationArguments> PendingActivations = new();
    private static DispatcherQueue? _dispatcher;
    private static AppInstance? _instance;

    [STAThread]
    public static void Main()
    {
        try
        {
            StartPlayer();
        }
        catch (Exception ex)
        {
            WriteStartupDiagnostic("Player startup failed.", ex);
            throw;
        }
    }

    private static void StartPlayer()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        _instance = AppInstance.FindOrRegisterForKey("Koukei.Player");
        if (!_instance.IsCurrent)
        {
            Task.Run(async () => await _instance.RedirectActivationToAsync(activation)).GetAwaiter().GetResult();
            return;
        }

        QueueActivation(activation);
        _instance.Activated += (_, args) => QueueActivation(args);
        Start(args =>
        {
            _dispatcher = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(_dispatcher));
            _ = new App();
        });
    }

    public App()
    {
        UnhandledException += (_, args) => WriteStartupDiagnostic("Unhandled XAML exception.", args.Exception);
        InitializeComponent();
    }

    private static void QueueActivation(AppActivationArguments args)
    {
        lock (PendingActivations) PendingActivations.Enqueue(args);
        _dispatcher?.TryEnqueue(DrainActivations);
    }

    private static void DrainActivations()
    {
        if (MainWindow is null) return;
        while (true)
        {
            AppActivationArguments activation;
            lock (PendingActivations)
            {
                if (!PendingActivations.TryDequeue(out activation!)) return;
            }

            MainWindow.AcceptActivation(activation);
        }
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        var options = new PlayerOptionStore(DataLocationHelper.UserDataLocation);
        try
        {
            var language = options.Current.Language is "en-US" or "zh-CN" ? options.Current.Language : "";
            if (Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride != language)
                Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = language;
        }
        catch (Exception ex) { WriteStartupDiagnostic("Using system language.", ex); }
        var services = new ServiceCollection();
        services.AddSingleton(new PlaybackExchange(PlaybackExchange.DefaultRoot));
        services.AddSingleton(options);
        services.AddSingleton(_ => new ShortcutProfiles(DataLocationHelper.UserDataLocation));
        services.AddSingleton<IPlayerOptions>(p => p.GetRequiredService<PlayerOptionStore>());
        services.AddSingleton(p => new PlayerHistory(p.GetRequiredService<PlaybackExchange>(), p.GetRequiredService<IPlayerOptions>(), DataLocationHelper.UserDataLocation));
        services.AddSingleton<IPlaybackHistory>(p => p.GetRequiredService<PlayerHistory>());
        services.AddSingleton<MpvThumbnailGenerator>();
        services.AddSingleton<IMpvMediaProbe, MpvMediaProbe>();
        services.AddSingleton<IVideoThumbnailService, VideoThumbnailService>();
        services.AddSingleton<IVideoMediaInfoService, MpvVideoMediaInfoService>();
        services.AddSingleton<IAudioMetadataService, MpvAudioMetadataService>();
        services.AddSingleton<IAudioOutputDeviceCatalog, WindowsAudioOutputDeviceCatalog>();
        services.AddSingleton<AudioOutputPreferenceStore>();
        services.AddSingleton<HardwareDecodingPreferenceStore>();
        services.AddSingleton(p =>
        {
            var player = new MpvAudioPlaybackService(p.GetRequiredService<IAudioMetadataService>(),
                p.GetRequiredService<IAudioOutputDeviceCatalog>(), p.GetRequiredService<AudioOutputPreferenceStore>().Load());
            player.ApplyEffectsAsync(options.Current.AudioEffects()).GetAwaiter().GetResult();
            return player;
        });
        services.AddSingleton<IAudioPlaybackService>(p => p.GetRequiredService<MpvAudioPlaybackService>());
        services.AddSingleton<IAudioOutputService>(p => p.GetRequiredService<MpvAudioPlaybackService>());
        services.AddSingleton<AudioOutputServices>();
        services.AddSingleton<IVideoPlaybackService>(p => new MpvVideoPlaybackService(p.GetRequiredService<HardwareDecodingPreferenceStore>().Load(),
            DataLocationHelper.UserDataLocation, DataLocationHelper.CacheLocation));
        services.AddSingleton(_ => new AudioLyricsPreferenceStore(DataLocationHelper.UserDataLocation));
        services.AddSingleton<IVideoPreferences, VideoPreferenceStore>();
        services.AddSingleton<AudioPlayerSession>();
        services.AddTransient<VideoPlayerView>();
        services.AddSingleton<Func<VideoPlayerView>>(sp => sp.GetRequiredService<VideoPlayerView>);
        services.AddSingleton<IPlaybackPresentation, PlaybackPresentation>();
        services.AddSingleton<IPlaybackPreferences, PlaybackPreferences>();
        services.AddSingleton<PlaybackCoordinator>();
        services.AddSingleton<IPlaybackService>(p => p.GetRequiredService<PlaybackCoordinator>());
        Services = services.BuildServiceProvider();
        MainWindow = new MainWindow(Services.GetRequiredService<PlaybackCoordinator>(),
            Services.GetRequiredService<PlaybackExchange>(), Services.GetRequiredService<PlayerHistory>(),
            Services.GetRequiredService<AudioPlayerSession>(), Services.GetRequiredService<IVideoThumbnailService>(),
            Services.GetRequiredService<IAudioMetadataService>());
        ThemeHelper.Initialize();
        MainWindow.Activate();
        WriteStartupDiagnostic("Player window activated.");
        try
        {
            MpvRuntime.Validate();
            WriteStartupDiagnostic("Native playback runtime ready.");
        }
        catch (Exception ex)
        {
            WriteStartupDiagnostic("Native playback runtime validation failed.", ex);
            MainWindow.ReportError(ex);
        }
        DrainActivations();
    }

    internal static void WriteStartupDiagnostic(string message, Exception? exception = null)
    {
        var detail = exception is null ? message : $"{message} {exception}";
        Debug.WriteLine(detail);
        var path = Environment.GetEnvironmentVariable("KOUKEI_UI_STARTUP_DIAGNOSTICS");
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var logPath = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            File.AppendAllText(logPath, $"{DateTimeOffset.Now:O} {detail}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Debug.WriteLine(ex);
        }
    }

    internal static async Task CloseAsync()
    {
        try { await Services.DisposeAsync(); }
        finally { MainWindow = null; }
    }
}
