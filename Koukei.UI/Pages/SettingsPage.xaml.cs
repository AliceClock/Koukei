using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Storage;
using Windows.System;

namespace Koukei.UI.Pages;

/// <summary>
/// One settings shell owns the return route, feedback and preference bindings.
/// </summary>
public sealed partial class SettingsPage : Page
{
    private readonly ResourceLoader _resources = new();
    private readonly PlayerHistory _history = App.Services.GetRequiredService<PlayerHistory>();
    private readonly RadioButton[] _themeChoices;
    private CancellationTokenSource? _lifetime;
    private Func<Task>? _retry;
    private bool _applyingTheme;
    private static MainWindow? Shell => App.MainWindow as MainWindow;
    private static string ThumbnailFolder => Path.Combine(DataLocationHelper.CacheLocation, "Thumbnails");

    public SettingsPage()
    {
        InitializeComponent();
        SizeChanged += (_, _) => { UpdateNavigationWidth(); UpdateNoticeHeight(); };
        // ElementTheme order: Default (follow Windows), Light, Dark.
        _themeChoices = [SystemThemeChoice, LightThemeChoice, DarkThemeChoice];
        SystemThemeLabel.Text = T("PlayerHome_SystemTheme");
        LightThemeLabel.Text = T("PlayerHome_LightTheme");
        DarkThemeLabel.Text = T("PlayerHome_DarkTheme");
        AutomationProperties.SetName(SystemThemeChoice, SystemThemeLabel.Text);
        AutomationProperties.SetName(LightThemeChoice, LightThemeLabel.Text);
        AutomationProperties.SetName(DarkThemeChoice, DarkThemeLabel.Text);
        AboutCard.Header = T("PlayerSettings_AboutTitle");
        AboutCard.Description = string.Format(CultureInfo.CurrentCulture, T("PlayerSettings_AboutDescription"), AppVersion());
        AutomationProperties.SetName(NoticesButton, T("PlayerSettings_NoticesLabel/Text"));
        ToolTipService.SetToolTip(NoticesButton, T("PlayerSettings_NoticesLabel/Text"));
        DataLocationText.Text = DataLocationHelper.UserDataLocation;
        SelectTheme(ThemeHelper.RootTheme);
        InitializeOptions();
        ShortcutVideoTab.Text = T("ShortcutProfileVideo");
        ShortcutMusicTab.Text = T("ShortcutProfileMusic");
        AutomationProperties.SetName(ShortcutTabs, T("ShortcutProfileLabel"));
        ShortcutTabs.SelectionChanged += ShortcutProfileChanged;
        InitializeNavigation();
    }

    private string T(string key) => _resources.GetString(key);

    private void Page_Loaded(object sender, RoutedEventArgs args)
    {
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _queue.TimerChanged -= SleepTimerChanged;
        _store.Changed -= DesktopLyricsOptionsChanged;
        _profiles.Music.Changed -= ShortcutBindingsChanged;
        _profiles.Video.Changed -= ShortcutBindingsChanged;
        _lifetime = new CancellationTokenSource();
        _queue.TimerChanged += SleepTimerChanged;
        _store.Changed += DesktopLyricsOptionsChanged;
        RefreshOptions();
        _profiles.Music.Changed += ShortcutBindingsChanged;
        _profiles.Video.Changed += ShortcutBindingsChanged;
        UpdateNavigationWidth();
        SelectCategory(Location.Category);
        BackButton.Focus(FocusState.Programmatic);
    }

    private void Page_Unloaded(object sender, RoutedEventArgs args)
    {
        RememberCategory();
        _queue.TimerChanged -= SleepTimerChanged;
        _store.Changed -= DesktopLyricsOptionsChanged;
        _profiles.Music.Changed -= ShortcutBindingsChanged;
        _profiles.Video.Changed -= ShortcutBindingsChanged;
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        _retry = null;
        Notice.IsOpen = false;
    }

    private void Back_Click(object sender, RoutedEventArgs args) => Shell?.ReturnFromSettings();

    private void Back_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (!EditingShortcut) Shell?.ReturnFromSettings();
    }

    // 外观 ---------------------------------------------------------------------------------------

    private void SelectTheme(ElementTheme theme)
    {
        _applyingTheme = true;
        try
        {
            var selected = _themeChoices[Math.Clamp((int)theme, 0, _themeChoices.Length - 1)];
            selected.IsChecked = true;
            UpdateThemeTabStops(selected);
        }
        finally { _applyingTheme = false; }
    }

    private void ThemeChoice_Checked(object sender, RoutedEventArgs args)
    {
        if (sender is not RadioButton choice) return;
        UpdateThemeTabStops(choice);
        if (!_applyingTheme) ThemeHelper.RootTheme = (ElementTheme)Array.IndexOf(_themeChoices, choice);
    }

    // A radio group is one tab stop (the selected tile); arrow keys move the selection.
    private void UpdateThemeTabStops(RadioButton selected)
    {
        foreach (var choice in _themeChoices) choice.IsTabStop = ReferenceEquals(choice, selected);
    }

    private void ThemeChoices_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        var step = args.Key switch
        {
            VirtualKey.Left or VirtualKey.Up => -1,
            VirtualKey.Right or VirtualKey.Down => 1,
            _ => 0
        };
        if (step == 0) return;
        var current = Array.FindIndex(_themeChoices, choice => choice.IsChecked == true);
        var next = _themeChoices[(Math.Max(0, current) + step + _themeChoices.Length) % _themeChoices.Length];
        next.IsChecked = true;
        next.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    // 存储与隐私 ----------------------------------------------------------------------------------

    private void RefreshHistory()
    {
        var count = _history.ReadRecent().Count;
        HistoryDescription.Text = count switch
        {
            0 => T("PlayerSettings_HistoryEmpty"),
            1 => T("PlayerSettings_HistoryOne"),
            _ => string.Format(CultureInfo.CurrentCulture, T("PlayerSettings_HistoryMany"), count)
        };
        var streams = _history.NetworkPositionCount;
        if (streams > 0)
        {
            var positions = string.Format(CultureInfo.CurrentCulture, T("PlayerSettings_NetworkPositions"), streams);
            HistoryDescription.Text = count == 0 ? positions : HistoryDescription.Text + " " + positions;
        }
        ClearHistoryButton.IsEnabled = count > 0 || streams > 0;
    }

    private async void ClearHistory_Click(object sender, RoutedEventArgs args) => await ConfirmClearHistoryAsync();

    private async Task ConfirmClearHistoryAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = T("PlayerSettings_HistoryConfirmTitle"),
            Content = T("PlayerSettings_HistoryConfirmBody"),
            PrimaryButtonText = T("PlayerSettings_HistoryConfirmButton"),
            CloseButtonText = T("PlayerSettings_Cancel"),
            // Destructive: Enter keeps the history.
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await RunAsync(async () =>
        {
            await _history.ClearRecentAsync();
            Shell?.RefreshHome();
            RefreshHistory();
        }, "PlayerSettings_HistoryFailed", ConfirmClearHistoryAsync);
    }

    private async Task RefreshCacheAsync(CancellationToken token)
    {
        CacheDescription.Text = T("PlayerSettings_CacheMeasuring");
        var folder = ThumbnailFolder;
        var bytes = await Task.Run(() =>
        {
            try { return Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles().Sum(file => file.Length) : 0L; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0L; }
        });
        if (token.IsCancellationRequested) return;
        CacheDescription.Text = bytes > 0
            ? string.Format(CultureInfo.CurrentCulture, T("PlayerSettings_CacheSize"), FormatBytes(bytes))
            : T("PlayerSettings_CacheEmpty");
        ClearCacheButton.IsEnabled = bytes > 0;
    }

    private async void ClearCache_Click(object sender, RoutedEventArgs args) => await ClearCacheAsync();

    private async Task ClearCacheAsync()
    {
        ClearCacheButton.IsEnabled = false;
        await RunAsync(async () =>
        {
            var folder = ThumbnailFolder;
            await Task.Run(() =>
            {
                if (!Directory.Exists(folder)) return;
                Exception? skipped = null;
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
                {
                    // Continue past busy previews, then report a partial cleanup once.
                    try { file.Delete(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped ??= ex; }
                }
                if (skipped is not null) throw skipped;
            });
        }, "PlayerSettings_CacheFailed", ClearCacheAsync);
        Shell?.ForgetArtwork();
        if (_lifetime is { } lifetime) await RefreshCacheAsync(lifetime.Token);
    }

    private async void OpenData_Click(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var path = DataLocationHelper.UserDataLocation;
        Directory.CreateDirectory(path);
        var folder = await StorageFolder.GetFolderFromPathAsync(path);
        if (!await Launcher.LaunchFolderAsync(folder)) throw new IOException(T("PlayerSettings_ActionFailed"));
    }, "PlayerSettings_DataFailed");

    // 关于 ---------------------------------------------------------------------------------------

    private async void Notices_Click(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");
        if (!File.Exists(path)) throw new FileNotFoundException(T("PlayerSettings_NoticesMissing"), path);
        var file = await StorageFile.GetFileFromPathAsync(path);
        if (!await Launcher.LaunchFileAsync(file)) throw new IOException(T("PlayerSettings_ActionFailed"));
    }, "PlayerSettings_NoticesFailed");

    private static string AppVersion()
    {
        // Package.Current exists only with package identity; checking first avoids a thrown exception.
        if (DataLocationHelper.IsPackaged)
        {
            var version = Windows.ApplicationModel.Package.Current.Id.Version;
            return $"{version.Major}.{version.Minor}.{version.Build}";
        }

        var assembly = typeof(App).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return !string.IsNullOrWhiteSpace(informational)
            ? informational.Split('+')[0]
            : assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? string.Format(CultureInfo.CurrentCulture, "{0} {1}", bytes, units[unit])
            : string.Format(CultureInfo.CurrentCulture, "{0:0.#} {1}", value, units[unit]);
    }

    private void UpdateNoticeHeight()
    {
        var available = ActualHeight - TitleRow.ActualHeight - HeaderHost.Padding.Top - HeaderHost.Padding.Bottom;
        NoticeViewport.MaxHeight = Math.Max(0, available / 2);
    }

    private async void NoticeRetry_Click(object sender, RoutedEventArgs args)
    {
        if (_retry is { } retry) await retry();
    }

    private void Notice_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        _retry = null;
        NoticeViewport.Visibility = Visibility.Collapsed;
    }

    private async Task RunAsync(Func<Task> action, string titleKey = "PlayerSettings_ActionFailed", Func<Task>? retry = null)
    {
        var lifetime = _lifetime;
        Notice.IsOpen = false;
        try { await action(); }
        catch (Exception ex)
        {
            if (lifetime != _lifetime) return;
            _retry = retry ?? (() => RunAsync(action, titleKey));
            Notice.Title = T(titleKey);
            Notice.Message = ex is FileNotFoundException && titleKey == "PlayerSettings_NoticesFailed"
                ? T("PlayerSettings_NoticesMissing") : string.Empty;
            NoticeErrorText.Text = ex.Message;
            NoticeDetails.IsExpanded = false;
            UpdateNoticeHeight();
            NoticeViewport.Visibility = Visibility.Visible;
            Notice.IsOpen = true;
            NoticeViewport.ChangeView(null, 0, null, disableAnimation: true);
        }
    }
}
