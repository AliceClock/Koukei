using Koukei.UI.Helpers;
using Koukei.Application;
using Koukei.Audio;
using Koukei.Application.Services;
using Koukei.Ffmpeg;
using Koukei.Video;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Foundation.Collections;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace Koukei.UI
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : Microsoft.UI.Xaml.Application
    {
        private const string StartupDiagnosticsEnvironmentVariable =
            "KOUKEI_UI_STARTUP_DIAGNOSTICS";
        private Window? _window;
        private DataLocationProgressWindow? _dataLocationProgressWindow;
        private System.Threading.CancellationTokenSource? _maintenanceCancellation;

        /// <summary>
        /// Gets the main application window.
        /// </summary>
        public static Window? MainWindow { get; private set; }

        public static IServiceProvider Services { get; private set; } = null!;

        public static Exception? DataInitializationException { get; private set; }
        internal static Exception? NativeRuntimeException { get; private set; }
        internal static Exception? DataLocationChangeError { get; private set; }
        internal static string? AppliedDataLocation { get; private set; }

        internal static void ReleaseMainWindow(Window window)
        {
            if (ReferenceEquals(MainWindow, window))
            {
                MainWindow = null;
            }

            if (Current is App app && ReferenceEquals(app._window, window))
            {
                app._window = null;
                var maintenance = System.Threading.Interlocked.Exchange(ref app._maintenanceCancellation, null);
                try { maintenance?.Cancel(); }
                catch (ObjectDisposedException) { /* The background loop already finished. */ }
            }
        }

        /// <summary>
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App()
        {
            WriteStartupDiagnostic("App constructor started.");
            // Failures off the UI thread end the process without reaching the XAML handler; record them too.
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                WriteStartupDiagnostic("Unhandled exception.", e.ExceptionObject as Exception);
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
                WriteStartupDiagnostic("Unobserved task exception.", e.Exception);
            UnhandledException += (_, e) =>
            {
#if DEBUG
                Debug.WriteLine("Unhandled XAML exception:");
                Debug.WriteLine(e.Message);
                Debug.WriteLine(e.Exception);
#endif
                WriteStartupDiagnostic($"Unhandled XAML exception: {e.Message}", e.Exception);
            };
            try
            {
                LanguageHelper.Initialize();
                WriteStartupDiagnostic("Language initialized.");
                InitializeComponent();
                WriteStartupDiagnostic("Application XAML initialized.");
            }
            catch (Exception ex)
            {
                WriteStartupDiagnostic("App constructor failed.", ex);
                throw;
            }
        }

        /// <summary>
        /// Invoked when the application is launched.
        /// </summary>
        /// <param name="args">Details about the launch request and process.</param>
        protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            WriteStartupDiagnostic("OnLaunched started.");
            try
            {
                DataLocationHelper.EnsureExists();
                WriteStartupDiagnostic("Data directory initialized.");
                Services = ConfigureServices();
                WriteStartupDiagnostic("Services configured.");

                try
                {
                    using var scope = Services.CreateScope();
                    var initializer = scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>();
                    await initializer.EnsureReadyAsync();
                    WriteStartupDiagnostic("Data store initialized.");
                }
                catch (Exception ex)
                {
                    DataInitializationException = ex;
                    WriteStartupDiagnostic("Data store initialization failed; continuing.", ex);
                }

                if (DataInitializationException is null || DataLocationHelper.PendingChange?.Fresh == true) await ApplyPendingDataLocationAsync();
                _window = new MainWindow();
                MainWindow = _window;
                WriteStartupDiagnostic("Main window created.");
                ThemeHelper.Initialize();
                var resolvedTheme = ThemeHelper.RootTheme == ElementTheme.Default
                    ? ThemeHelper.ActualTheme
                    : ThemeHelper.RootTheme;
                TitleBarHelper.ApplySystemThemeToCaptionButtons(_window, resolvedTheme);
                _window.Activate();
                _dataLocationProgressWindow?.Complete();
                _dataLocationProgressWindow = null;
                WriteStartupDiagnostic("Main window activated.");
                try { Koukei.Mpv.MpvRuntime.Validate(); }
                catch (Exception error)
                {
                    WriteStartupDiagnostic("Native playback runtime validation failed.", error);
                    NativeRuntimeException = error;
                }
                if (DataLocationChangeError is not null || AppliedDataLocation is not null || DataInitializationException is not null || NativeRuntimeException is not null)
                    ((MainWindow)_window).Navigate(typeof(Pages.SettingsPage));
#if DEBUG
                if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KOUKEI_WORKSPACE_PREVIEW")) &&
                    !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KOUKEI_USER_DATA_HOME")))
                    Controls.WorkspaceTemplatePreview.Show();
#endif

                if (DataInitializationException is null)
                {
                    try
                    {
                        await Services.GetRequiredService<ILibraryRuntime>().InitializeAsync();
                        WriteStartupDiagnostic("Metadata refresh jobs recovered.");
                    }
                    catch (Exception ex)
                    {
                        // Metadata task recovery is independent of the filesystem source of truth.
                        WriteStartupDiagnostic("Metadata refresh recovery failed; continuing.", ex);
                    }

                    if (_window is not null) StartMaintenance();

                }
            }
            catch (Exception ex)
            {
                WriteStartupDiagnostic("OnLaunched failed.", ex);
                throw;
            }
        }

        private void StartMaintenance()
        {
            var cancellation = new System.Threading.CancellationTokenSource();
            _maintenanceCancellation = cancellation;
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await Services.GetRequiredService<IDataMaintenanceBus>().RunAsync(
                        result => WriteStartupDiagnostic($"Maintenance {result.Phase}: {result.RemovedCount} removed.", result.Error),
                        cancellation.Token);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (Exception error) { WriteStartupDiagnostic("Background maintenance stopped.", error); }
                finally
                {
                    System.Threading.Interlocked.CompareExchange(ref _maintenanceCancellation, null, cancellation);
                    cancellation.Dispose();
                }
            });
        }

        private async System.Threading.Tasks.Task ApplyPendingDataLocationAsync()
        {
            ServiceProvider? candidate = null;
            try
            {
                var request = DataLocationHelper.PendingChange;
                if (request is null) return;
                if (!string.Equals(DataLocationHelper.UserDataLocation, request.SourceDirectory, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The pending data location no longer matches the active directory.");
                _dataLocationProgressWindow = new DataLocationProgressWindow();
                _dataLocationProgressWindow.Activate();
                var cancellationToken = _dataLocationProgressWindow.CancellationToken;
                var expectedOrigin = request.ExpectedOrigin;
                if (request.Fresh)
                {
                    if (System.IO.Directory.Exists(request.DestinationDirectory)) throw new System.IO.IOException("A new library requires a new directory.");
                    System.IO.Directory.CreateDirectory(request.DestinationDirectory);
                }
                else using (var scope = Services.CreateScope())
                {
                    var archives = scope.ServiceProvider.GetRequiredService<IDatabaseArchiveBus>();
                    if (request.Rebuild)
                    {
                        var prepared = await archives.PrepareRebuildAsync(request.ArchiveDirectory, request.DestinationDirectory,
                            cancellationToken: cancellationToken);
                        expectedOrigin = prepared.OriginId;
                    }
                    else
                    {
                        if (await archives.GetOriginIdAsync(cancellationToken) != request.ExpectedOrigin)
                            throw new InvalidOperationException("The database identity changed after the location request.");
                        await archives.CreateAsync(request.ArchiveDirectory, cancellationToken: cancellationToken);
                        _dataLocationProgressWindow.ShowPhase("DataLocationProgressRestore");
                        await archives.RestoreToNewDirectoryAsync(request.ArchiveDirectory, request.DestinationDirectory, cancellationToken);
                    }
                }
                _dataLocationProgressWindow.ShowPhase("DataLocationProgressValidate");
                candidate = ConfigureServices(request.DestinationDirectory);
                using (var scope = candidate.CreateScope())
                {
                    await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(cancellationToken);
                    if (!request.Fresh && await scope.ServiceProvider.GetRequiredService<IDatabaseArchiveBus>().GetOriginIdAsync(cancellationToken) != expectedOrigin)
                        throw new InvalidOperationException("The restored database identity does not match the location request.");
                }
                cancellationToken.ThrowIfCancellationRequested();
                DataLocationHelper.CommitChange(request);
                var previous = Services;
                Services = candidate;
                candidate = null;
                AppliedDataLocation = request.DestinationDirectory;
                DataInitializationException = null;
                try { (previous as IDisposable)?.Dispose(); }
                catch (Exception error) { WriteStartupDiagnostic("Previous services could not be fully disposed after the directory switch.", error); }
            }
            catch (Exception error)
            {
                DataLocationChangeError = error;
                try { DataLocationHelper.CancelChange(); }
                catch (Exception cleanupError) { WriteStartupDiagnostic("Could not clear the pending data location request.", cleanupError); }
                WriteStartupDiagnostic("Data location change failed; retaining the previous directory.", error);
            }
            finally
            {
                try { candidate?.Dispose(); }
                catch (Exception error) { WriteStartupDiagnostic("Candidate services could not be fully disposed.", error); }
            }
        }

        /// <summary>
        /// A complete, separate set of services over another database, such as the preview library the add
        /// window builds. It shares the metadata runtime configuration but none of the library's state, and
        /// leaves out playback, which owns native players and must exist only once.
        /// </summary>
        internal static ServiceProvider CreateServiceProvider(string dataDirectory) => ConfigureServices(dataDirectory, includePlayback: false);

        private static ServiceProvider ConfigureServices(string? dataDirectory = null, bool includePlayback = true)
        {
            var services = new ServiceCollection();
            var root = dataDirectory ?? DataLocationHelper.UserDataLocation;
            services.AddKoukeiApplication(new ApplicationOptions(
                dataDirectory is null ? DataLocationHelper.DatabasePath : System.IO.Path.Combine(root, KoukeiApplicationDefaults.DefaultDatabaseFileName),
                System.IO.Path.Combine(root, "Assets"),
                dataDirectory is null ? DataLocationHelper.CacheLocation : System.IO.Path.Combine(root, "Cache")));
            services.AddKoukeiMetadataRuntime();
            services.AddSingleton<IFfmpegMediaProbe, FfmpegMediaProbe>();
            services.AddSingleton<IFfmpegVideoThumbnailGenerator, FfmpegVideoThumbnailGenerator>();
            services.AddSingleton<IAudioMetadataService, FfmpegAudioMetadataService>();
            services.AddSingleton<MediaContentChangeNotifier>();
            services.AddSingleton<MediaOrganizationSuggestionCoordinator>();
            services.AddSingleton<IMediaOrganizationSuggestionCoordinator>(provider => provider.GetRequiredService<MediaOrganizationSuggestionCoordinator>());
            services.AddSingleton<IApplicationText, ApplicationText>();
            services.AddSingleton<IImportWorkspaceFactory>(p => new ImportWorkspaceFactory(p, CreateServiceProvider));
            if (includePlayback)
            {
                services.AddSingleton<HardwareDecodingPreferenceStore>();
                services.AddSingleton<IVideoPlaybackService>(p => new MpvVideoPlaybackService(p.GetRequiredService<HardwareDecodingPreferenceStore>().Load()));
                services.AddSingleton<IAudioOutputDeviceCatalog, WindowsAudioOutputDeviceCatalog>();
                services.AddSingleton<AudioOutputPreferenceStore>();
                services.AddSingleton(provider => {
                    return new MpvAudioPlaybackService(provider.GetRequiredService<IAudioMetadataService>(), provider.GetRequiredService<IAudioOutputDeviceCatalog>(), provider.GetRequiredService<AudioOutputPreferenceStore>().Load());
                });
                services.AddSingleton<IAudioPlaybackService>(provider => provider.GetRequiredService<MpvAudioPlaybackService>());
                services.AddSingleton<IAudioOutputService>(provider => provider.GetRequiredService<MpvAudioPlaybackService>());
                services.AddSingleton<IPlaybackPresentation, PlaybackPresentation>();
                services.AddSingleton<IPlaybackPreferences, PlaybackPreferences>();
                services.AddSingleton<PlaybackCoordinator>();
                services.AddSingleton<IPlaybackService>(p => p.GetRequiredService<PlaybackCoordinator>());
                services.AddSingleton<AudioPlayerSession>();
                services.AddSingleton<AudioLyricsPreferenceStore>();
                services.AddSingleton<PlaybackQueueBuilder>();
                services.AddSingleton<LocalMediaImportProbeService>();
                services.AddSingleton<MediaImportDialogService>();
            }
            services.AddSingleton<IVideoThumbnailService, VideoThumbnailService>();
            services.AddSingleton<IVideoMediaInfoService, FfmpegVideoMediaInfoService>();
            return services.BuildServiceProvider();
        }

        internal static void WriteStartupDiagnostic(string message, Exception? exception = null)
        {
            var path = Environment.GetEnvironmentVariable(
                StartupDiagnosticsEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(path) && exception is null)
            {
                return;
            }

            try
            {
                // Packaged launches do not normally have a diagnostics environment variable.
                // Preserve native XAML messages as well as managed exceptions for those failures.
                if (string.IsNullOrWhiteSpace(path))
                {
                    var directory = System.IO.Path.Combine(DataLocationHelper.CacheLocation, "Diagnostics");
                    Directory.CreateDirectory(directory);
                    path = System.IO.Path.Combine(directory, "errors.log");
                }

                var line = $"{DateTimeOffset.Now:O} {message}";
                if (exception is not null)
                {
                    line += Environment.NewLine + exception;
                }

                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch
            {
                // Diagnostics must never affect application startup.
            }
        }
    }
}
