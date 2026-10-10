using System.Diagnostics;
using System.Text.Json;

namespace Koukei.Application.Tests;

public sealed class PackagingOutputTests
{
    [Theory]
    [InlineData("Debug")]
    [InlineData("Release")]
    public async Task UnpackagedTestsHaveSeparateOutputsAndIntermediates(string configuration)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Build.props"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var root = directory!.FullName;
        async Task<Dictionary<string, string>> Evaluate(bool isolated)
        {
            var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var arg in new[] { "msbuild", "Koukei.UI/Koukei.UI.csproj", "-nologo", "-p:Platform=x64", $"-p:Configuration={configuration}", "-getProperty:OutputPath,IntermediateOutputPath,MSBuildProjectExtensionsPath" }) start.ArgumentList.Add(arg);
            if (isolated) foreach (var arg in new[] { "-p:WindowsPackageType=None", "-p:BaseOutputPath=bin/UnpackagedTests/", "-p:KoukeiBuildFlavor=UnpackagedTests" }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(token);
            var errors = process.StandardError.ReadToEndAsync(token);
            try { await process.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(30), token); }
            catch { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
            Assert.True(process.ExitCode == 0, await errors);
            using var json = JsonDocument.Parse(await output);
            return json.RootElement.GetProperty("Properties").EnumerateObject().ToDictionary(item => item.Name, item => item.Value.GetString()!);
        }
        var packaged = await Evaluate(false);
        var unpackaged = await Evaluate(true);
        foreach (var property in packaged.Keys) {
            var first = Path.GetFullPath(Path.Combine(root, "Koukei.UI", packaged[property]));
            var second = Path.GetFullPath(Path.Combine(root, "Koukei.UI", unpackaged[property]));
            Assert.False(first.Equals(second, StringComparison.OrdinalIgnoreCase), $"{property} is shared: {first}");
            Assert.Contains("UnpackagedTests", second);
        }
    }
}
