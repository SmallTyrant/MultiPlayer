using Microsoft.UI.Xaml;
using MultiPlayer.Core.Abstractions;

namespace MultiPlayer.App.Panes;

/// <summary>
/// UI-layer extension implemented by WinUI 3 IMediaPane implementations
/// so MultiPlayer.Core stays decoupled from WinUI XAML types.
/// </summary>
public interface IMediaPaneViewHost : IMediaPane
{
    FrameworkElement RootElement { get; }
}
