using System;
using System.IO;
using Koukei.UI.Helpers;
using Koukei.Video;

namespace Koukei.UI.Services;

internal sealed class HardwareDecodingPreferenceStore
{
    private string PathName => Path.Combine(DataLocationHelper.UserDataLocation, "hardware-decoding.txt");
    public HardwareDecodingMode Load()
    {
        try { return File.Exists(PathName) && Enum.TryParse<HardwareDecodingMode>(File.ReadAllText(PathName), out var mode) && Enum.IsDefined(mode) ? mode : HardwareDecodingMode.Auto; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.WriteStartupDiagnostic("Hardware decoding preference could not be read.", ex); return HardwareDecodingMode.Auto; }
    }
    public void Save(HardwareDecodingMode mode)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
        File.WriteAllText(PathName + ".tmp", mode.ToString());
        File.Move(PathName + ".tmp", PathName, true);
    }
}
