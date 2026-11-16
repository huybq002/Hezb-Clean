namespace HezbClean.App.Views;

using System.Windows;
using System.Windows.Media;
using HezbClean.App.Infrastructure;
using HezbClean.Core.LinkGuard;

/// <summary>
/// Shown when a clicked link is Suspicious or Dangerous (or cannot be opened).
/// "Close" is the default and cancel button; opening anyway takes a deliberate click.
/// </summary>
public partial class LinkWarningWindow : Window
{
    private readonly LinkVerdict _verdict;

    public LinkWarningWindow(LinkVerdict verdict, string? errorKey = null)
    {
        InitializeComponent();
        _verdict = verdict;

        var dangerous = verdict.Risk == LinkRisk.Dangerous;
        TitleText.Text = LocalizationService.T(dangerous ? "Link.TitleDangerous" : "Link.TitleSuspicious");
        SubtitleText.Text = LocalizationService.T(dangerous ? "Link.SubtitleDangerous" : "Link.SubtitleSuspicious");
        HostText.Text = string.IsNullOrEmpty(verdict.DisplayHost) ? verdict.Url : verdict.DisplayHost;
        UrlText.Text = verdict.Url;
        ReasonList.ItemsSource = verdict.Reasons.Select(reason => new
        {
            Text = LinkGuardText.Reason(reason),
            Brush = FindBrush(reason.Level == LinkRisk.Dangerous ? "RedBrush" : "AmberBrush")
        }).ToList();

        if (!dangerous)
        {
            IconBadge.Background = FindBrush("AmberSoftBrush");
            IconGlyph.Foreground = FindBrush("AmberBrush");
            IconGlyph.Text = "";
        }

        OpenButton.Content = LocalizationService.T(dangerous ? "Link.OpenAnyway" : "Link.Open");
        OpenButton.Foreground = FindBrush(dangerous ? "RedBrush" : "TextSecondaryBrush");
        OpenButton.Visibility = verdict.CanOpen ? Visibility.Visible : Visibility.Collapsed;

        if (errorKey is not null)
        {
            ErrorText.Text = LocalizationService.T(errorKey);
            ErrorText.Visibility = Visibility.Visible;
        }

        SourceInitialized += (_, _) => ThemeService.ApplyTitleBar(this);
        Loaded += (_, _) => CloseButton.Focus();
    }

    /// <summary>True when the user chose to open the link.</summary>
    public bool OpenRequested { get; private set; }

    private Brush FindBrush(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    private void OnOpenAnyway(object sender, RoutedEventArgs e)
    {
        OpenRequested = true;
        Close();
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_verdict.Url);
        }
        catch
        {
            // clipboard busy: ignore
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
