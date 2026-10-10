using System.Text.RegularExpressions;
using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class XamlGridLengthContractTests
{
    /// <summary>
    /// A double resource cannot become a GridLength: the page compiles but fails to load at runtime.
    /// Column widths and row heights must use GridLength resources or size their content instead.
    /// </summary>
    [Fact]
    public void Grid_definitions_do_not_reference_double_resources()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doubles = Directory.EnumerateFiles(Path.Combine(RepositoryPaths.UiProjectDirectory, "Themes"), "*.xaml")
            .Concat(Directory.EnumerateFiles(Path.Combine(RepositoryPaths.UiProjectDirectory, "Resources"), "*.xaml"))
            .SelectMany(file => XDocument.Load(file).Descendants().Where(element => element.Name.LocalName == "Double"))
            .Select(element => (string?)element.Attribute(x + "Key"))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var reference = new Regex(@"^\{StaticResource\s+(?<key>[^}\s]+)\s*\}$");
        var violations = Directory.EnumerateFiles(RepositoryPaths.UiProjectDirectory, "*.xaml", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(file => XDocument.Load(file).Descendants()
                .Where(element => element.Name.LocalName is "ColumnDefinition" or "RowDefinition")
                .SelectMany(element => element.Attributes().Where(attribute => attribute.Name.LocalName is "Width" or "Height"))
                .Select(attribute => (File: Path.GetFileName(file), Match: reference.Match(attribute.Value)))
                .Where(item => item.Match.Success && doubles.Contains(item.Match.Groups["key"].Value))
                .Select(item => $"{item.File}: {item.Match.Groups["key"].Value}"))
            .ToArray();

        Assert.Empty(violations);
    }
}
