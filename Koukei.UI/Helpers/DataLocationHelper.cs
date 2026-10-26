using Koukei.Application;
using System;
using System.IO;
using System.Collections.Generic;
using System.Text.Json;
using Windows.Storage;

namespace Koukei.UI.Helpers;

/// <summary>
/// Manages the application data directory path with LocalSettings persistence.
/// </summary>
internal static class DataLocationHelper
{
    private const string USER_DATA_LOCATION_KEY = "UserDataLocation";
    private const string USER_DATA_LOCATION_ENVIRONMENT_VARIABLE = "KOUKEI_USER_DATA_HOME";

    /// <summary>
    /// The fallback path used when no custom location has been saved.
    /// Uses the package's LocalState folder, which is the correct-isolated
    /// storage location for WinUI 3 MSIX packaged apps.
    /// </summary>
    public static readonly string DefaultUserDataLocation =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Koukei");

    internal static bool HasEnvironmentOverride => GetEnvironmentLocation() is not null;

    public static string CacheLocation
    {
        get
        {
            var environmentLocation = GetEnvironmentLocation();
            if (environmentLocation is not null)
            {
                return Path.Combine(environmentLocation, "Cache");
            }

            return ApplicationData.Current.LocalCacheFolder.Path;
        }
    }

    public static string DatabasePath =>
        Path.Combine(UserDataLocation, KoukeiApplicationDefaults.DefaultDatabaseFileName);

    /// <summary>
    /// Gets the active data directory path. Changes are prepared and committed at startup.
    /// The value is persisted to LocalSettings; reads fall back to <see cref="DefaultUserDataLocation"/>.
    /// </summary>
    public static string UserDataLocation
    {
        get
        {
            var environmentLocation = GetEnvironmentLocation();
            if (environmentLocation is not null)
            {
                return environmentLocation;
            }

            var saved = ApplicationData.Current.LocalSettings.Values[USER_DATA_LOCATION_KEY] as string;
            return Path.GetFullPath(string.IsNullOrEmpty(saved) ? DefaultUserDataLocation : saved);
        }
    }

    private static DataLocationSettings Settings => new(ApplicationData.Current.LocalSettings.Values, DefaultUserDataLocation);
    internal static DataLocationRequest? PendingChange => HasEnvironmentOverride ? null : Settings.Pending;
    internal static DataLocationRequest QueueChange(string parentDirectory, Guid expectedOrigin)
    {
        if (HasEnvironmentOverride) throw new InvalidOperationException("The environment controls the data location.");
        return Settings.Queue(parentDirectory, expectedOrigin);
    }
    internal static DataLocationRequest QueueRebuild(string parentDirectory)
    {
        if (HasEnvironmentOverride) throw new InvalidOperationException("The environment controls the data location.");
        return Settings.QueueRebuild(parentDirectory);
    }
    internal static DataLocationRequest QueueFresh(string parentDirectory)
    {
        if (HasEnvironmentOverride) throw new InvalidOperationException("The environment controls the data location.");
        return Settings.QueueFresh(parentDirectory);
    }
    internal static void CommitChange(DataLocationRequest request) => Settings.Commit(request);
    internal static void CancelChange() => Settings.Cancel();

    /// <summary>
    /// Creates the current data directory if it does not already exist.
    /// </summary>
    public static void EnsureExists()
    {
        if (!Directory.Exists(UserDataLocation))
            Directory.CreateDirectory(UserDataLocation);
    }

    private static string? GetEnvironmentLocation()
    {
        var value = Environment.GetEnvironmentVariable(
            USER_DATA_LOCATION_ENVIRONMENT_VARIABLE);
        return string.IsNullOrWhiteSpace(value)
            ? null
            : Path.GetFullPath(value.Trim());
    }
}

