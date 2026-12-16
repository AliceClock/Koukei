using Microsoft.UI.Xaml;
using System;
using System.IO;
using System.Linq;
using Windows.UI.ViewManagement;

namespace Koukei.UI.Helpers;

/// <summary>
/// Provides functionality for switching and persisting the app theme.
/// </summary>
internal static class ThemeHelper
{
    private const string APP_THEME_KEY = "AppTheme";
    private static string _environmentTheme = "Default";
    // Unpackaged runs keep the choice beside the other player preferences (audio output, decoding).
    private static string ThemeFilePath => Path.Combine(DataLocationHelper.UserDataLocation, "app-theme.txt");

    public static event EventHandler<AppThemeChangedEventArgs>? ThemeChanged;

    // Native caption and timeline colours must follow their own view, including
    // a dark video surface inside a light window.
    internal static ResourceDictionary Palette(ElementTheme theme)
    {
        var key = new AccessibilitySettings().HighContrast ? "HighContrast" : theme.ToString();
        return Microsoft.UI.Xaml.Application.Current.Resources.MergedDictionaries
            .Select(resources => resources.ThemeDictionaries)
            .Where(themes => themes.ContainsKey(key))
            .Select(themes => (ResourceDictionary)themes[key])
            .First(resources => resources.ContainsKey("KoukeiAccentBrush"));
    }

    /// <summary>
    /// Gets the actual resolved theme: the root element's RequestedTheme if it is not Default,
    /// otherwise the system ApplicationTheme.
    /// </summary>
    public static ElementTheme ActualTheme
    {
        get
        {
            if (App.MainWindow?.Content is FrameworkElement rootElement)
            {
                if (rootElement.RequestedTheme != ElementTheme.Default)
                {
                    return rootElement.RequestedTheme;
                }

                if (rootElement.ActualTheme is ElementTheme.Light or ElementTheme.Dark)
                {
                    return rootElement.ActualTheme;
                }
            }

            return Microsoft.UI.Xaml.Application.Current.RequestedTheme == ApplicationTheme.Dark
                ? ElementTheme.Dark
                : ElementTheme.Light;
        }
    }

    /// <summary>
    /// Gets or sets the RequestedTheme of the root element, persisting the value to LocalSettings
    /// (packaged) or to the player data folder (unpackaged).
    /// </summary>
    public static ElementTheme RootTheme
    {
        get
        {
            if (App.MainWindow?.Content is FrameworkElement rootElement)
                return rootElement.RequestedTheme;

            return ElementTheme.Default;
        }
        set
        {
            var previousTheme = RootTheme;

            if (App.MainWindow?.Content is FrameworkElement rootElement)
                rootElement.RequestedTheme = value;

            if (DataLocationHelper.PackageSettings is { } settings)
                settings.Values[APP_THEME_KEY] = value.ToString();
            else
                SaveThemeFile(value.ToString());

            if (previousTheme != value)
            {
                ThemeChanged?.Invoke(
                    null,
                    new AppThemeChangedEventArgs(value, ActualTheme));
            }
        }
    }

    /// <summary>
    /// Reads the persisted theme from LocalSettings and applies it to the root element.
    /// Call this after the main window has been created.
    /// </summary>
    public static void Initialize() => RootTheme = SavedTheme;

    internal static ElementTheme SavedTheme
    {
        get
        {
            var settings = DataLocationHelper.PackageSettings;
            var saved = settings is null
                ? ReadThemeFile()
                : settings.Values[APP_THEME_KEY] as string ?? "Default";
            return saved switch
            {
                "Light" => ElementTheme.Light,
                "Dark"  => ElementTheme.Dark,
                _       => ElementTheme.Default
            };
        }
    }

    private static string ReadThemeFile()
    {
        try
        {
            if (File.Exists(ThemeFilePath)) _environmentTheme = File.ReadAllText(ThemeFilePath).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.WriteStartupDiagnostic("The app theme preference could not be read.", ex);
        }

        return _environmentTheme;
    }

    private static void SaveThemeFile(string value)
    {
        _environmentTheme = value;
        try
        {
            var path = ThemeFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", value);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The choice still applies for this session.
            App.WriteStartupDiagnostic("The app theme preference could not be saved.", ex);
        }
    }
}

internal sealed class AppThemeChangedEventArgs(
    ElementTheme requestedTheme,
    ElementTheme actualTheme) : EventArgs
{
    public ElementTheme RequestedTheme { get; } = requestedTheme;

    public ElementTheme ActualTheme { get; } = actualTheme;
}
