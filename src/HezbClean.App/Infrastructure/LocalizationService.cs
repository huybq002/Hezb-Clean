namespace HezbClean.App.Infrastructure;

using System.Windows;

public static class LocalizationService
{
    public static string CurrentLanguage { get; private set; } = "vi-VN";

    public static event Action? LanguageChanged;

    public static string T(string key)
    {
        return Application.Current?.TryFindResource(key) as string ?? key;
    }

    public static void SetLanguage(string languageCode)
    {
        var suffix = languageCode.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "vi";
        var normalized = suffix == "en" ? "en-US" : "vi-VN";

        // Sizes and counts are formatted with the current culture: follow the chosen language
        // ("41,5 GB" next to English text looked wrong).
        var culture = System.Globalization.CultureInfo.GetCultureInfo(normalized);
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = culture;
        System.Globalization.CultureInfo.CurrentCulture = culture;

        var app = Application.Current;
        if (app is null)
        {
            CurrentLanguage = normalized;
            return;
        }

        var dictionaries = app.Resources.MergedDictionaries;
        var existing = dictionaries.FirstOrDefault(d =>
            d.Source?.OriginalString.Contains("Strings.", StringComparison.OrdinalIgnoreCase) == true);

        if (normalized == CurrentLanguage && existing is not null)
        {
            return;
        }

        var replacement = new ResourceDictionary
        {
            Source = new Uri(
                $"pack://application:,,,/HezbClean.App;component/Resources/Strings.{suffix}.xaml",
                UriKind.Absolute)
        };

        if (existing is not null)
        {
            var index = dictionaries.IndexOf(existing);
            dictionaries.RemoveAt(index);
            dictionaries.Insert(index, replacement);
        }
        else
        {
            dictionaries.Add(replacement);
        }

        CurrentLanguage = normalized;
        LanguageChanged?.Invoke();
    }
}
