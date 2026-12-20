using System;
using System.IO;

namespace Koukei.UI.Services;

internal static class PreferenceFile
{
    // On Windows, replacing a file held without delete sharing can return
    // ACCESS_DENIED as well as SHARING_VIOLATION. Bound retries to 225 ms.
    public static bool CanRetry(Exception error, string path, int delay) =>
        delay <= 120 && OperatingSystem.IsWindows() &&
        (error is IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) } ||
         error is UnauthorizedAccessException && File.Exists(path) && !new FileInfo(path).IsReadOnly);
}
