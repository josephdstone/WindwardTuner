using Avalonia.Controls;

namespace WMT.Cluster;

// DRM/fbdev lifetime hosts a single view instead of a Window.
public sealed class MainSingleView : UserControl
{
    public MainSingleView() { }
    public MainSingleView(ClusterRuntime runtime) => Content = new MainView(runtime);
}
