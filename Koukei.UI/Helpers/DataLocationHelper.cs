using System;
using System.IO;
using Windows.Storage;

namespace Koukei.UI.Helpers;

internal static class DataLocationHelper
{
    internal static bool HasEnvironmentOverride => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME"));
    public static string UserDataLocation => HasEnvironmentOverride
        ? Path.GetFullPath(Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME")!)
        : ApplicationData.Current.LocalFolder.Path;
    public static string CacheLocation => HasEnvironmentOverride
        ? Path.Combine(UserDataLocation, "Cache")
        : ApplicationData.Current.LocalCacheFolder.Path;
}
