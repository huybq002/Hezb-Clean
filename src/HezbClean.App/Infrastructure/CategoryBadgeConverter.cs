namespace HezbClean.App.Infrastructure;

using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

public sealed class CategoryBadgeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var id = value as string ?? string.Empty;
        var foreground = string.Equals(parameter as string, "Fg", StringComparison.OrdinalIgnoreCase);

        if (id.StartsWith("store:", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith("win32:", StringComparison.OrdinalIgnoreCase))
        {
            return Application.Current?.TryFindResource(foreground ? "BlueBrush" : "BlueSoftBrush") as Brush
                   ?? Brushes.Transparent;
        }

        var key = (id, foreground) switch
        {
            ("dev", false) => "AccentSoftBrush",
            ("dev", true) => "AccentDarkBrush",
            ("docker", false) => "BlueSoftBrush",
            ("docker", true) => "BlueBrush",
            ("android", false) => "GreenSoftBrush",
            ("android", true) => "GreenBrush",
            ("browser", false) => "AmberSoftBrush",
            ("browser", true) => "AmberBrush",
            ("appdata", false) => "BlueSoftBrush",
            ("appdata", true) => "BlueBrush",
            ("windows", false) => "RedSoftBrush",
            ("windows", true) => "RedBrush",
            ("apps", false) => "BlueSoftBrush",
            ("apps", true) => "BlueBrush",
            ("drive", false) => "BlueSoftBrush",
            ("drive", true) => "BlueBrush",
            ("recycle", false) => "AmberSoftBrush",
            ("recycle", true) => "AmberBrush",
            ("windowsold", false) => "RedSoftBrush",
            ("windowsold", true) => "RedBrush",
            (_, false) => "SurfaceAltBrush",
            _ => "TextSecondaryBrush"
        };

        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Transparent;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
