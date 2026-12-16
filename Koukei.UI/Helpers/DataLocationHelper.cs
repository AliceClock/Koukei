using System;
using System.IO;
using System.Runtime.InteropServices;
using Windows.Storage;

namespace Koukei.UI.Helpers;

internal static class DataLocationHelper
{
    private const int ErrorInsufficientBuffer = 122;
    private static readonly bool HasPackageIdentity = CheckPackageIdentity();

    private static string? OverrideDirectory
    {
        get
        {
            var path = Environment.GetEnvironmentVariable("KOUKEI_PLAYER_DATA_HOME");
            return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
        }
    }

    private static ApplicationData? PackagedData =>
        HasPackageIdentity && OverrideDirectory is null ? ApplicationData.Current : null;

    public static ApplicationDataContainer? PackageSettings => PackagedData?.LocalSettings;

    /// <summary>Whether the process runs with package identity (MSIX), where Package.Current is available.</summary>
    public static bool IsPackaged => HasPackageIdentity;

    public static string UserDataLocation => OverrideDirectory ?? PackagedData?.LocalFolder.Path ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AliceClock", "Koukei");

    public static string CacheLocation => PackagedData?.LocalCacheFolder.Path ?? Path.Combine(UserDataLocation, "Cache");

    private static bool CheckPackageIdentity()
    {
        uint length = 0;
        return GetCurrentPackageFullName(ref length, IntPtr.Zero) == ErrorInsufficientBuffer;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);
}
