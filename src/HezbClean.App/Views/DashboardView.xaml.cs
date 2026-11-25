namespace HezbClean.App.Views;

using System.Windows.Controls;
using HezbClean.App.ViewModels;

public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        InitializeComponent();

        // Live CPU / RAM readings run only while the overview is on screen.
        Loaded += (_, _) => (DataContext as DashboardViewModel)?.StartMetrics();
        Unloaded += (_, _) => (DataContext as DashboardViewModel)?.StopMetrics();
    }
}
