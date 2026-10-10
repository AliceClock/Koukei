using Microsoft.UI.Xaml;

namespace Koukei.UI.Navigation;

/// <summary>
/// A page that puts its tabs and commands on the window surface above the shell's content
/// card (the Phone Link layout) instead of in a header inside its own content.
/// </summary>
public interface IShellPageBarProvider
{
    FrameworkElement? ShellPageBar { get; }
}
