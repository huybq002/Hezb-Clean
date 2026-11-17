namespace HezbClean.App.Infrastructure;

using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using HezbClean.Core.Models;

public sealed class LinkRiskToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var risk = value is HezbClean.Core.LinkGuard.LinkRisk level ? level : HezbClean.Core.LinkGuard.LinkRisk.Safe;
        var foreground = string.Equals(parameter as string, "Fg", StringComparison.OrdinalIgnoreCase);

        var key = (risk, foreground) switch
        {
            (HezbClean.Core.LinkGuard.LinkRisk.Safe, false) => "GreenSoftBrush",
            (HezbClean.Core.LinkGuard.LinkRisk.Safe, true) => "GreenBrush",
            (HezbClean.Core.LinkGuard.LinkRisk.Suspicious, false) => "AmberSoftBrush",
            (HezbClean.Core.LinkGuard.LinkRisk.Suspicious, true) => "AmberBrush",
            (_, false) => "RedSoftBrush",
            _ => "RedBrush"
        };

        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Transparent;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class SeverityToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var severity = value is HezbClean.Core.Security.ThreatSeverity level
            ? level
            : HezbClean.Core.Security.ThreatSeverity.Low;
        var foreground = string.Equals(parameter as string, "Fg", StringComparison.OrdinalIgnoreCase);

        var key = (severity, foreground) switch
        {
            (HezbClean.Core.Security.ThreatSeverity.Low, false) => "BlueSoftBrush",
            (HezbClean.Core.Security.ThreatSeverity.Low, true) => "BlueBrush",
            (HezbClean.Core.Security.ThreatSeverity.Medium, false) => "AmberSoftBrush",
            (HezbClean.Core.Security.ThreatSeverity.Medium, true) => "AmberBrush",
            (_, false) => "RedSoftBrush",
            _ => "RedBrush"
        };

        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Transparent;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class SafetyToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var safety = value is SafetyLevel level ? level : SafetyLevel.Keep;
        var foreground = string.Equals(parameter as string, "Fg", StringComparison.OrdinalIgnoreCase);

        var key = (safety, foreground) switch
        {
            (SafetyLevel.Safe, false) => "GreenSoftBrush",
            (SafetyLevel.Safe, true) => "GreenBrush",
            (SafetyLevel.Caution, false) => "AmberSoftBrush",
            (SafetyLevel.Caution, true) => "AmberBrush",
            (SafetyLevel.Dangerous, false) => "RedSoftBrush",
            (SafetyLevel.Dangerous, true) => "RedBrush",
            (_, false) => "SurfaceAltBrush",
            _ => "TextSecondaryBrush"
        };

        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Transparent;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class EnumToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool checkedValue && checkedValue && parameter is not null)
        {
            var enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (enumType.IsEnum)
            {
                return Enum.Parse(enumType, parameter.ToString()!, true);
            }

            return parameter;
        }

        return Binding.DoNothing;
    }
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool flag ? !flag : true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool flag ? !flag : true;
}

/// <summary>
/// 0-100 to a StrokeDashArray that draws that share of a circular ring. The parameter is the
/// ring's circumference in stroke-thickness units (pi * (diameter - thickness) / thickness).
/// </summary>
public sealed class PercentToRingDashConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var circumference = double.Parse((string)parameter, CultureInfo.InvariantCulture);
        var percent = Math.Clamp(value is double number ? number : 0d, 0d, 100d);
        return new System.Windows.Media.DoubleCollection { circumference * percent / 100d, circumference * 2 };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class NonEmptyStringToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class StepStatusToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var status = value is StepStatus stepStatus ? stepStatus : StepStatus.Pending;
        var key = status switch
        {
            StepStatus.Done => "GreenBrush",
            StepStatus.Running => "AccentBrush",
            StepStatus.Skipped => "AmberBrush",
            StepStatus.Failed => "RedBrush",
            _ => "TextMutedBrush"
        };

        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Transparent;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class ZeroToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is int count && count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool flag && flag ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
