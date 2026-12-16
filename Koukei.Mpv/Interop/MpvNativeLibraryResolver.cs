using Koukei.Native;
using LibMpv.Managed.Interop;

namespace Koukei.Mpv.Interop;

internal static class MpvNativeLibraryResolver
{
    private const string LibraryName = "libmpv-2.dll";
    private const string SupportedRuntimeIdentifier = "win-x64";
    private static readonly object InitializationLock = new();
    private static volatile bool _isRegistered;
    private static volatile bool _isValidated;
    private static string? _configurationDirectory;

    public static void EnsureRegistered()
    {
        if (_isRegistered)
        {
            return;
        }

        lock (InitializationLock)
        {
            if (_isRegistered)
            {
                return;
            }

            var location = NativeRuntimeLocator.Locate(
                "MPV",
                typeof(MpvNativeLibraryResolver).Assembly.Location,
                SupportedRuntimeIdentifier,
                [LibraryName]);
            _configurationDirectory = location.DirectoryPath;
            // Koukei selects its pinned runtime and configuration directory. The independent
            // library owns loading, Client API validation and all upstream native bindings.
            MpvNativeLibrary.Initialize(Path.Combine(location.DirectoryPath, LibraryName));
            _isRegistered = true;
        }
    }

    public static string? FindConfigurationDirectory()
    {
        EnsureRegistered();
        var directory = _configurationDirectory;
        return !string.IsNullOrWhiteSpace(directory) &&
               (Directory.Exists(Path.Combine(directory, "scripts")) ||
                Directory.Exists(Path.Combine(directory, "script-opts")) ||
                Directory.Exists(Path.Combine(directory, "fonts")))
            ? directory
            : null;
    }

    public static void ValidateRuntime()
    {
        EnsureRegistered();
        if (_isValidated) return;

        lock (InitializationLock)
        {
            if (_isValidated) return;
            var version = MpvNativeLibrary.ClientApiVersion;
            if (version.Major != 2 || version.Minor < 6)
            {
                throw new MpvException($"Koukei requires libmpv Client API 2.6 or a compatible newer minor version; found {version}. Restore the pinned native runtime package.");
            }

            try
            {
                foreach (var export in new[]
                {
                    "mpv_render_context_create",
                    "mpv_render_context_set_update_callback",
                    "mpv_render_context_update",
                    "mpv_render_context_render",
                    "mpv_render_context_report_swap",
                    "mpv_render_context_free"
                })
                {
                    _ = MpvNativeLibrary.GetExport(export);
                }
            }
            catch (EntryPointNotFoundException ex)
            {
                throw new MpvException("The loaded libmpv runtime does not provide the standard render API. Restore the pinned native runtime package.", ex);
            }

            _isValidated = true;
        }
    }
}
