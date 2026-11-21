using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Koukei.Video;
using Koukei.Ffmpeg;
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

    public App() => InitializeComponent();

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
        var services = new ServiceCollection();
        services.AddSingleton(new PlaybackExchange(PlaybackExchange.DefaultRoot));
        services.AddSingleton<PlayerHistory>();
        services.AddSingleton<IPlaybackHistory>(p => p.GetRequiredService<PlayerHistory>());
        services.AddSingleton<IFfmpegMediaProbe, FfmpegMediaProbe>();
        services.AddSingleton<IFfmpegVideoThumbnailGenerator, FfmpegVideoThumbnailGenerator>();
        services.AddSingleton<IVideoThumbnailService, VideoThumbnailService>();
        services.AddSingleton<IVideoMediaInfoService, FfmpegVideoMediaInfoService>();
        services.AddSingleton<IAudioMetadataService, FfmpegAudioMetadataService>();
        services.AddSingleton<IAudioOutputDeviceCatalog, WindowsAudioOutputDeviceCatalog>();
        services.AddSingleton<AudioOutputPreferenceStore>();
        services.AddSingleton<HardwareDecodingPreferenceStore>();
        services.AddSingleton<IAudioPlaybackService>(p => new MpvAudioPlaybackService(p.GetRequiredService<IAudioMetadataService>(),
            p.GetRequiredService<IAudioOutputDeviceCatalog>(), p.GetRequiredService<AudioOutputPreferenceStore>().Load()));
        services.AddSingleton<IAudioOutputService>(p => (IAudioOutputService)p.GetRequiredService<IAudioPlaybackService>());
        services.AddSingleton<IVideoPlaybackService>(p => new MpvVideoPlaybackService(p.GetRequiredService<HardwareDecodingPreferenceStore>().Load()));
        services.AddSingleton<AudioLyricsPreferenceStore>();
        services.AddSingleton<AudioPlayerSession>();
        services.AddSingleton<IPlaybackPresentation, PlaybackPresentation>();
        services.AddSingleton<IPlaybackPreferences, PlaybackPreferences>();
        services.AddSingleton<PlaybackCoordinator>();
        services.AddSingleton<IPlaybackService>(p => p.GetRequiredService<PlaybackCoordinator>());
        Services = services.BuildServiceProvider();
        MainWindow = new MainWindow();
        ThemeHelper.Initialize();
        MainWindow.Activate();
        try { Koukei.Mpv.MpvRuntime.Validate(); }
        catch (Exception ex) { MainWindow.ReportError(ex); }
        DrainActivations();
    }

    internal static void WriteStartupDiagnostic(string message, Exception? exception = null) =>
        Debug.WriteLine(exception is null ? message : $"{message} {exception}");

    internal static async Task CloseAsync()
    {
        await Services.DisposeAsync();
        MainWindow = null;
    }
}
