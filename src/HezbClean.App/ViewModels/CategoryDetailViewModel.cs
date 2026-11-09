namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using HezbClean.App.Infrastructure;
using HezbClean.Core;
using HezbClean.Core.Cleanup;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;

public sealed class DetailItemViewModel : ObservableObject
{
    private bool _isSelected;

    public DetailItemViewModel(
        ScanItem item,
        ScanCategory category,
        bool canDelete,
        bool canMove,
        Action<DetailItemViewModel> onMove)
    {
        Name = item.Name;
        Path = item.Path;
        SizeText = Formatting.Size(item.SizeBytes);
        SizeBytes = item.SizeBytes;
        Category = category;
        CanSelect = canDelete;
        CanMove = canMove;
        OpenCommand = new RelayCommand(() => Open(item.Path));
        MoveCommand = new RelayCommand(() => onMove(this), () => CanMove);
    }

    public string Name { get; }
    public string Path { get; }
    public string SizeText { get; }
    public long SizeBytes { get; }
    public ScanCategory Category { get; }
    public bool CanSelect { get; }
    public bool CanMove { get; }
    public ICommand OpenCommand { get; }
    public ICommand MoveCommand { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!CanSelect && value)
            {
                return;
            }

            SetProperty(ref _isSelected, value);
        }
    }

    private static void Open(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            else if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
        }
        catch
        {
            // explorer failures are non-fatal
        }
    }
}

public sealed class CategoryDetailViewModel : ObservableObject
{
    private readonly string _relocateRoot;
    private ScanCategory? _category;
    private string _statusMessage = string.Empty;

    public CategoryDetailViewModel(string? relocateRoot = null)
    {
        _relocateRoot = string.IsNullOrWhiteSpace(relocateRoot) ? AppRoot.Moved : relocateRoot;
        Items = new ObservableCollection<DetailItemViewModel>();
        BackCommand = new RelayCommand(() => BackRequested?.Invoke());
        OpenFolderCommand = new RelayCommand(OpenFolder);
        AddToPlanCommand = new RelayCommand(
            () => ItemsToPlanRequested?.Invoke(SelectedItems),
            () => HasSelection);
        SelectAllCommand = new RelayCommand(ToggleSelectAll);
    }

    public event Action? BackRequested;
    public event Action<IReadOnlyList<DetailItemViewModel>>? ItemsToPlanRequested;
    public event Action<DetailItemViewModel>? ItemMoveRequested;

    public string Title => LocalizationService.T("Details.Title");
    public string Subtitle => LocalizationService.T("Details.Subtitle");
    public ScanCategory? Category => _category;

    public ObservableCollection<DetailItemViewModel> Items { get; }

    public string BadgeText => _category is null
        ? "KEEP"
        : _category.Id.StartsWith("store:", StringComparison.OrdinalIgnoreCase) ||
          _category.Id.StartsWith("win32:", StringComparison.OrdinalIgnoreCase)
            ? "APP"
            : _category.Id switch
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

    public string CategoryName => _category is null ? string.Empty : LocalizationService.T(_category.NameKey);
    public string CategoryDescription => _category is null ? string.Empty : LocalizationService.T(_category.DescriptionKey);
    public string SizeText => _category is null ? "—" : Formatting.Size(_category.SizeBytes);
    public string ItemsText => _category is null ? "—" : Formatting.Count(_category.ItemCount);
    public SafetyLevel Safety => _category?.Safety ?? SafetyLevel.Keep;
    public string SafetyText => LocalizationService.T($"Safety.{Safety}");
    public bool RequiresAdmin => _category?.RequiresAdmin ?? false;
    public string PathText => _category?.Path ?? string.Empty;

    public int SelectedCount => Items.Count(item => item.IsSelected);
    public bool HasSelection => SelectedCount > 0;
    public string SelectedSummary => string.Format(
        LocalizationService.T("Details.SelectedSummary"),
        SelectedCount,
        Items.Count(item => item.CanSelect));

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public ICommand BackCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand AddToPlanCommand { get; }
    public ICommand SelectAllCommand { get; }

    public void Load(ScanCategory category, bool isPreview = false)
    {
        _category = category;
        Items.Clear();
        var isTargetAllowed = CleanupPlanner.CreateTargetFilter(category.Id, RuleCatalog.Default);
        foreach (var item in category.Items)
        {
            var canDelete = category.Id.Equals("apps", StringComparison.OrdinalIgnoreCase) ||
                            isPreview ||
                            isTargetAllowed(item.Path);
            var canMove = canDelete &&
                          Directory.Exists(item.Path) &&
                          !item.Path.StartsWith(_relocateRoot, StringComparison.OrdinalIgnoreCase);

            var row = new DetailItemViewModel(
                item,
                category,
                canDelete,
                canMove,
                target => ItemMoveRequested?.Invoke(target));

            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(DetailItemViewModel.IsSelected))
                {
                    RefreshSelection();
                }
            };

            Items.Add(row);
        }

        StatusMessage = string.Empty;
        RefreshSelection();
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(Category));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(CategoryName));
        OnPropertyChanged(nameof(CategoryDescription));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(ItemsText));
        OnPropertyChanged(nameof(Safety));
        OnPropertyChanged(nameof(SafetyText));
        OnPropertyChanged(nameof(RequiresAdmin));
        OnPropertyChanged(nameof(PathText));
    }

    private IReadOnlyList<DetailItemViewModel> SelectedItems
        => Items.Where(item => item.IsSelected).ToList();

    private void ToggleSelectAll()
    {
        var allSelected = Items.Where(item => item.CanSelect).All(item => item.IsSelected);
        foreach (var item in Items.Where(item => item.CanSelect))
        {
            item.IsSelected = !allSelected;
        }

        RefreshSelection();
    }

    private void RefreshSelection()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedSummary));
        (AddToPlanCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void OpenFolder()
    {
        var path = _category?.Path;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
                StatusMessage = string.Empty;
            }
            else
            {
                StatusMessage = LocalizationService.T("Details.PathMissing");
            }
        }
        catch
        {
            StatusMessage = LocalizationService.T("Details.PathMissing");
        }
    }
}
