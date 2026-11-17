namespace HezbClean.App.Infrastructure;

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

public enum ThemeMode
{
    System,
    Light,
    Dark
}

/// <summary>
/// Swaps the light/dark palette dictionary at runtime. Brushes are referenced
/// with DynamicResource, so open views restyle immediately. "System" follows
/// the Windows app theme and re-applies when the user changes it.
/// </summary>
public static class ThemeService
{
    private const int DwmUseImmersiveDarkMode = 20;
    private static bool _listening;

    public static ThemeMode Mode { get; private set; } = ThemeMode.System;

    public static bool IsDark { get; private set; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static ThemeMode Parse(string? value)
        => Enum.TryParse<ThemeMode>(value, ignoreCase: true, out var mode) ? mode : ThemeMode.System;

    public static void Apply(ThemeMode mode)
    {
        Mode = mode;
        var dark = mode == ThemeMode.Dark || (mode == ThemeMode.System && SystemPrefersDark());
        var app = Application.Current;
        if (app is null)
        {
            IsDark = dark;
            return;
        }

        var dictionaries = app.Resources.MergedDictionaries;
        var existing = dictionaries.FirstOrDefault(d =>
            d.Source?.OriginalString.Contains("Themes/Colors", StringComparison.OrdinalIgnoreCase) == true);

        if (existing is null || IsDark != dark)
        {
            var palette = new ResourceDictionary
            {
                Source = new Uri(
                    $"pack://application:,,,/HezbClean.App;component/Themes/{(dark ? "Colors.Dark.xaml" : "Colors.xaml")}",
                    UriKind.Absolute)
            };

            if (existing is null)
            {
                dictionaries.Insert(0, palette);
            }
            else
            {
                dictionaries[dictionaries.IndexOf(existing)] = palette;
            }
        }

        IsDark = dark;
        foreach (Window window in app.Windows)
        {
            ApplyTitleBar(window);
        }

        if (mode == ThemeMode.System && !_listening)
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            _listening = true;
        }
    }

    /// <summary>Matches the native title bar to the palette (Windows 10 20H1+ / 11).</summary>
    public static void ApplyTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var value = IsDark ? 1 : 0;
        DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref value, sizeof(int));

        try
        {
            window.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(
                $"pack://application:,,,/Assets/hezb-logo-{(IsDark ? "dark" : "light")}.png", UriKind.Absolute));
        }
        catch
        {
            // keep the exe icon
        }
    }

    private static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (Mode != ThemeMode.System || e.Category != UserPreferenceCategory.General)
        {
            return;
        }

        Application.Current?.Dispatcher.BeginInvoke(() => Apply(ThemeMode.System));
    }
}
