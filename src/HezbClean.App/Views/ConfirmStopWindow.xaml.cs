namespace HezbClean.App.Views;

using System.Windows;
using HezbClean.App.Infrastructure;

/// <summary>
/// Asked when the user closes the app during a cleaning run. "Continue" is the default and
/// the cancel button; ending the run takes a deliberate click.
/// </summary>
public partial class ConfirmStopWindow : Window
{
    public ConfirmStopWindow()
    {
        InitializeComponent();
        Title = LocalizationService.T("Exec.CloseTitle");
        HeadingText.Text = LocalizationService.T("Exec.CloseTitle");
        BodyText.Text = LocalizationService.T("Exec.CloseBody");
        EndButton.Content = LocalizationService.T("Exec.CloseEnd");
        ContinueButton.Content = LocalizationService.T("Exec.CloseContinue");
        SourceInitialized += (_, _) => ThemeService.ApplyTitleBar(this);
    }

    /// <summary>True when the user chose to end the running process.</summary>
    public bool EndRequested { get; private set; }

    private void OnEndClick(object sender, RoutedEventArgs e)
    {
        EndRequested = true;
        DialogResult = true;
    }

    private void OnContinueClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
