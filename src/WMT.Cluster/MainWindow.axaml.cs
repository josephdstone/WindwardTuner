using Avalonia.Controls;

namespace WMT.Cluster;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();
    public MainWindow(ClusterRuntime runtime) : this() => Content = new MainView(runtime);
}
