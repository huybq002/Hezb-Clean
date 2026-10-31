namespace HezbClean.App.ViewModels;

using HezbClean.App.Infrastructure;

public sealed class NavItemViewModel : ObservableObject
{
    public NavItemViewModel(string key, string icon)
    {
        Key = key;
        Icon = icon;
    }

    public string Key { get; }

    public string Icon { get; }

    public string Title => LocalizationService.T($"Nav.{Key}");

    public void Refresh() => OnPropertyChanged(nameof(Title));
}
