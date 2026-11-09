namespace HezbClean.App;

using System.Windows;
using HezbClean.App.Infrastructure;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // The native title bar needs a window handle before it can be themed.
        SourceInitialized += (_, _) => ThemeService.ApplyTitleBar(this);
    }
}
