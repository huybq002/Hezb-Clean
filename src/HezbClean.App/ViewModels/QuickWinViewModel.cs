namespace HezbClean.App.ViewModels;

using HezbClean.App.Infrastructure;
using HezbClean.Core.Models;

public sealed class QuickWinViewModel
{
    public QuickWinViewModel(ScanCategory category)
    {
        Id = category.Id;
        Name = LocalizationService.T(category.NameKey);
        Description = LocalizationService.T(category.DescriptionKey);
        SizeText = Formatting.Size(category.SizeBytes);
        Safety = category.Safety;
        SafetyText = LocalizationService.T($"Safety.{category.Safety}");
        BadgeText = Id.StartsWith("store:", StringComparison.OrdinalIgnoreCase) ||
                    Id.StartsWith("win32:", StringComparison.OrdinalIgnoreCase)
            ? "APP"
            : category.Id switch
        {
            "dev" => "DEV",
            "docker" => "DKR",
            "android" => "AND",
            "browser" => "WEB",
            "appdata" => "APP",
            "temp" => "TMP",
            "windows" => "WIN",
            "apps" => "APP",
            "drive" => "DRV",
            "recycle" => "REC",
            "windowsold" => "OLD",
            _ => "KEEP"
        };
    }

    public string Id { get; }
    public string Name { get; }
    public string Description { get; }
    public string SizeText { get; }
    public SafetyLevel Safety { get; }
    public string SafetyText { get; }
    public string BadgeText { get; }
}
