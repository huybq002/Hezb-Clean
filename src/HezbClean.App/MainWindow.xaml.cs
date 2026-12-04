namespace HezbClean.App;

using System.ComponentModel;
using System.Windows;
using HezbClean.App.Infrastructure;
using HezbClean.App.ViewModels;
using HezbClean.App.Views;

public partial class MainWindow : Window
{
    private bool _closeAfterStop;

    public MainWindow()
    {
        InitializeComponent();

        // The native title bar needs a window handle before it can be themed.
        SourceInitialized += (_, _) => ThemeService.ApplyTitleBar(this);
    }

    /// <summary>
    /// The app can be minimized during a cleaning run but not closed by accident: closing asks
    /// whether to end the run. Ending it stops the operations first, then the window closes.
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        // Background mode: closing hides the window; Boost keeps watching for games and a running
        // cleanup goes on. Exit from the tray menu really quits.
        if (!App.QuitRequested && DataContext is MainViewModel { StayInBackgroundOnClose: true } && App.Background is { } tray)
        {
            e.Cancel = true;
            Hide();
            tray.NotifyHidden();
            tray.WindowHidden();
            return;
        }

        if (DataContext is MainViewModel { IsCleaning: true } viewModel)
        {
            e.Cancel = true;

            if (_closeAfterStop)
            {
                return; // already stopping: wait for the run to wind down
            }

            var dialog = new ConfirmStopWindow { Owner = this };
            dialog.ShowDialog();
            if (!dialog.EndRequested)
            {
                return;
            }

            // The run finished while the dialog was open: nothing left to stop, just close.
            if (!viewModel.IsCleaning)
            {
                e.Cancel = false;
                base.OnClosing(e);
                return;
            }

            _closeAfterStop = true;
            viewModel.PropertyChanged += CloseWhenStopped;
            viewModel.StopCleaning();
            return;
        }

        base.OnClosing(e);
    }

    private void CloseWhenStopped(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsCleaning) && sender is MainViewModel { IsCleaning: false } viewModel)
        {
            viewModel.PropertyChanged -= CloseWhenStopped;
            Dispatcher.BeginInvoke(Close);
        }
    }
}
