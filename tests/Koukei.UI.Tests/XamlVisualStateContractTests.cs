using System.Text.RegularExpressions;
using System.Xml.Linq;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class XamlVisualStateContractTests
{
    /// <summary>
    /// Translation, Scale, Rotation and the other UIElement composition properties are not dependency
    /// properties: a Setter that targets them compiles but throws when the state is entered.
    /// </summary>
    [Fact]
    public void Visual_state_setters_do_not_target_composition_properties()
    {
        var compositionProperty = new Regex(@"\.(Translation|Scale|Rotation|RotationAxis|CenterPoint|TransformMatrix)$");
        var violations = Directory.EnumerateFiles(RepositoryPaths.UiProjectDirectory, "*.xaml", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(file => XDocument.Load(file).Descendants()
                .Where(element => element.Name.LocalName == "Setter")
                .Select(element => (string?)element.Attribute("Target"))
                .OfType<string>()
                .Where(target => compositionProperty.IsMatch(target))
                .Select(target => $"{Path.GetFileName(file)}: {target}"))
            .ToArray();

        Assert.Empty(violations);
    }
}
