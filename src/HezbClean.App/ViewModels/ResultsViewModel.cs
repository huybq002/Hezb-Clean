namespace HezbClean.App.ViewModels;

using System.ComponentModel;
using System.Windows.Input;
using HezbClean.App.Infrastructure;
using HezbClean.Core;
using HezbClean.Core.Cleanup;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;

public sealed class ResultItemRowViewModel : ObservableObject
{
    private bool _isSelected;

    public ResultItemRowViewModel(ScanItem item, ScanCategory category, bool canSelect)
    {
        Item = item;
        Name = item.Name;
        Path = item.Path;
        SizeBytes = item.SizeBytes;
        SizeText = Formatting.Size(item.SizeBytes);
        CategoryId = category.Id;
        CanSelect = canSelect;
    }

    public event Action? SelectionChanged;

    public ScanItem Item { get; }
    public string Name { get; }
    public string Path { get; }
    public long SizeBytes { get; }
    public string SizeText { get; }
    public string CategoryId { get; }
    public bool CanSelect { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!CanSelect && value)
            {
                return;
            }

            if (SetProperty(ref _isSelected, value))
            {
                SelectionChanged?.Invoke();
            }
        }
    }
}

public sealed class CategoryRowViewModel : ObservableObject
{
    private bool _isSelected;
    private bool _isExpanded;
    private bool _updating;
    private ScanItem? _singleItem;

    public CategoryRowViewModel(ScanCategory category)
    {
        Category = category;
        SafetyText = LocalizationService.T($"Safety.{category.Safety}");
        BadgeText = Id.StartsWith("store:", StringComparison.OrdinalIgnoreCase) ||
                    Id.StartsWith("win32:", StringComparison.OrdinalIgnoreCase)
            ? "APP"
            : IsDriveFolder
                ? "MOV"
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

        Items = new System.Collections.ObjectModel.ObservableCollection<ResultItemRowViewModel>();
        ToggleExpandCommand = new RelayCommand(() => IsExpanded = !IsExpanded, () => HasItems);
    }

    public event Action? ItemsSelectionChanged;

    public ScanCategory Category { get; }
    public string Id => Category.Id;
    public string Name => _singleItem is null ? LocalizationService.T(Category.NameKey) : _singleItem.Name;
    public string Description => _singleItem is null ? LocalizationService.T(Category.DescriptionKey) : _singleItem.Path;
    public string SizeText => Formatting.Size(Category.SizeBytes);
    public string ItemsText => string.Format(LocalizationService.T("Results.ItemsValue"), Formatting.Count(Category.ItemCount));
    public SafetyLevel Safety => Category.Safety;
    public string SafetyText { get; }
    public bool RequiresAdmin => Category.RequiresAdmin;
    public string AdminText => LocalizationService.T("Common.Admin");
    public string Path => Category.Path;
    public string BadgeText { get; }
    public bool IsDriveFolder => CleanupPlanner.IsDriveFolderCategory(Category.Id);
    public bool CanSelect => Category.Safety != SafetyLevel.Keep;
    public System.Collections.ObjectModel.ObservableCollection<ResultItemRowViewModel> Items { get; }
    public bool HasItems => Items.Count > 0;
    public ICommand? DetailsCommand { get; set; }
    public ICommand ToggleExpandCommand { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public bool IsSelected
    {
        get
        {
            if (!HasItems)
            {
                return _isSelected && CanSelect;
            }

            var selectable = Items.Where(item => item.CanSelect).ToList();
            return selectable.Count > 0 && selectable.All(item => item.IsSelected);
        }
        set
        {
            if (!CanSelect || _updating)
            {
                return;
            }

            _updating = true;
            if (!HasItems)
            {
                _isSelected = value;
            }
            else
            {
                foreach (var item in Items.Where(item => item.CanSelect))
                {
                    item.IsSelected = value;
                }
            }

            _updating = false;
            OnPropertyChanged(nameof(IsSelected));
        }
    }

    public void OnItemSelectionChanged()
    {
        if (_updating)
        {
            return;
        }

        OnPropertyChanged(nameof(IsSelected));
        ItemsSelectionChanged?.Invoke();
    }

    public void SetSingleItem(ScanItem item)
    {
        _singleItem = item;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Description));
    }
}

public enum ResultsFilter
{
    All,
    Safe,
    Caution,
    Dangerous,
    Keep
}

public sealed class ResultsViewModel : ObservableObject
{
    private readonly List<CategoryRowViewModel> _allRows = new();
    private readonly string _relocateRoot;
    private ScanResult? _result;
    private ResultsFilter _filter = ResultsFilter.All;
    private string _searchText = string.Empty;
    private string _lastScanText = string.Empty;
    private string _totalText = "—";
    private string _filesText = "—";
    private string _moveDestination = string.Empty;
    private int _selectedCount;
    private long _selectedBytes;
    private bool _bulkSelecting;

    public ResultsViewModel(string? relocateRoot = null)
    {
        _relocateRoot = string.IsNullOrWhiteSpace(relocateRoot) ? AppRoot.Moved : relocateRoot;
        _moveDestination = _relocateRoot;
        Rows = new System.Collections.ObjectModel.ObservableCollection<CategoryRowViewModel>();
        DeleteCommand = new RelayCommand(DeleteSelected, () => SelectedCount > 0 && MoveDestinationValid);
        SelectSafeCommand = new RelayCommand(SelectSafe);
        ClearSelectionCommand = new RelayCommand(ClearSelection);
        BrowseDestinationCommand = new RelayCommand(BrowseDestination);
    }

    public event Action<CategoryRowViewModel>? DetailsRequested;
    public event Action<IReadOnlyList<CleanupAction>, bool>? DeleteRequested;

    public string Title => LocalizationService.T("Results.Title");
    public string Subtitle => LocalizationService.T("Results.Subtitle");

    public System.Collections.ObjectModel.ObservableCollection<CategoryRowViewModel> Rows { get; }

    public ResultsFilter Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                ApplyFilter();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ApplyFilter();
            }
        }
    }

    public string LastScanText
    {
        get => _lastScanText;
        private set => SetProperty(ref _lastScanText, value);
    }

    public string TotalText
    {
        get => _totalText;
        private set => SetProperty(ref _totalText, value);
    }

    public string FilesText
    {
        get => _filesText;
        private set => SetProperty(ref _filesText, value);
    }

    // Recomputed once per UpdateSelection instead of on every property read.
    public int SelectedCount => _selectedCount;
    public long SelectedBytes => _selectedBytes;
    public string SelectedSummary => string.Format(
        LocalizationService.T("Results.SelectedSummary"),
        SelectedCount,
        Formatting.Size(SelectedBytes));
    public bool HasSelection => SelectedCount > 0;
    public bool IsPreview => _result?.IsPreview ?? false;
    public bool HasData => _result is not null;
    public string EmptyStateText => HasData ? LocalizationService.T("Results.Empty") : LocalizationService.T("Results.NoScan");

    public string MoveDestination
    {
        get => _moveDestination;
        set
        {
            if (SetProperty(ref _moveDestination, value))
            {
                OnPropertyChanged(nameof(MoveDestinationValid));
                (DeleteCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasDriveFolders => _allRows.Any(row => row.IsDriveFolder);

    /// <summary>Resolved move destination (falls back to the relocate root).</summary>
    public string MoveDestinationRoot => ResolveMoveDestination();

    public bool MoveDestinationValid
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_moveDestination))
            {
                return true;
            }

            try
            {
                var full = System.IO.Path.GetFullPath(_moveDestination);
                return !full.Equals(System.IO.Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    public ICommand DeleteCommand { get; }
    public ICommand SelectSafeCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand BrowseDestinationCommand { get; }

    public void Load(ScanResult result)
    {
        _result = result;
        _allRows.Clear();
        Rows.Clear();

        // Default selection below fires per-row notifications; the summary is
        // recomputed once by UpdateSelection() at the end of Load.
        _bulkSelecting = true;
        foreach (var category in result.Categories)
        {
            var row = new CategoryRowViewModel(category);
            row.DetailsCommand = new RelayCommand(() => DetailsRequested?.Invoke(row));

            if (category.Safety != SafetyLevel.Keep &&
                category.Items.Count == 1 &&
                !category.Id.Equals("apps", StringComparison.OrdinalIgnoreCase) &&
                // Catalog categories keep their own name ("Docker data"), not the
                // name of the one folder found (e.g. "disk").
                RuleCatalog.Default.GetRule(category.Id) is null)
            {
                row.SetSingleItem(category.Items[0]);
            }
            else if ((category.Safety == SafetyLevel.Caution &&
                      !category.RequiresAdmin &&
                      category.Items.Count > 1) ||
                     category.Id.Equals("apps", StringComparison.OrdinalIgnoreCase))
            {
                // One filter per category: roots are expanded once, not per item.
                var isTargetAllowed = CleanupPlanner.CreateTargetFilter(category.Id, RuleCatalog.Default);
                foreach (var item in category.Items)
                {
                    var canSelect = category.Id.Equals("apps", StringComparison.OrdinalIgnoreCase) ||
                                    result.IsPreview ||
                                    isTargetAllowed(item.Path);

                    var itemRow = new ResultItemRowViewModel(item, category, canSelect);
                    itemRow.SelectionChanged += () => row.OnItemSelectionChanged();
                    row.Items.Add(itemRow);
                }

                // Dropdowns stay closed after a scan; the user opens them on click.
            }

            row.ItemsSelectionChanged += UpdateSelection;
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(CategoryRowViewModel.IsSelected))
                {
                    UpdateSelection();
                }
            };

            _allRows.Add(row);
            if (row.CanSelect && row.Safety == SafetyLevel.Safe)
            {
                row.IsSelected = true;
            }
        }

        _bulkSelecting = false;

        LastScanText = string.Format(LocalizationService.T("Results.LastScanValue"), result.FinishedAt.ToString("HH:mm"));
        TotalText = Formatting.Size(result.TotalBytes);
        FilesText = Formatting.Count(result.TotalFiles);
        Filter = ResultsFilter.All;
        SearchText = string.Empty;
        ApplyFilter();
        UpdateSelection();
        OnPropertyChanged(nameof(HasData));
        OnPropertyChanged(nameof(HasDriveFolders));
        OnPropertyChanged(nameof(EmptyStateText));
    }

    public void SelectOnly(string categoryId)
    {
        BulkSelect(() =>
        {
            foreach (var row in _allRows)
            {
                row.IsSelected = row.Id.Equals(categoryId, StringComparison.OrdinalIgnoreCase);
            }
        });

        Filter = ResultsFilter.All;
        SearchText = string.Empty;
        ApplyFilter();
    }

    public IReadOnlyList<ScanCategory> GetSelectedCategories()
        => _allRows.Where(row => row.IsSelected).Select(row => row.Category).ToList();

    private (int Count, long Bytes) ComputeSelection()
    {
        var count = 0;
        long bytes = 0;

        foreach (var row in _allRows)
        {
            if (row.HasItems)
            {
                foreach (var item in row.Items)
                {
                    if (item.IsSelected)
                    {
                        count++;
                        bytes += item.SizeBytes;
                    }
                }
            }
            else if (row.IsSelected)
            {
                count++;
                bytes += row.Category.SizeBytes;
            }
        }

        return (count, bytes);
    }

    /// <summary>
    /// Runs a bulk selection change with per-row notifications suppressed, then
    /// recomputes the selection summary once.
    /// </summary>
    private void BulkSelect(Action change)
    {
        _bulkSelecting = true;
        try
        {
            change();
        }
        finally
        {
            _bulkSelecting = false;
        }

        UpdateSelection();
    }

    private void DeleteSelected()
    {
        var preview = _result?.IsPreview ?? false;
        var destination = ResolveMoveDestination();
        var actions = new List<CleanupAction>();

        foreach (var row in _allRows)
        {
            if (row.HasItems)
            {
                foreach (var item in row.Items.Where(item => item.IsSelected))
                {
                    if (row.Id.Equals("apps", StringComparison.OrdinalIgnoreCase))
                    {
                        if (CleanupPlanner.CreateAppItemAction(item.Item, preview) is { } appAction)
                        {
                            actions.Add(appAction);
                        }
                    }
                    else if (CleanupPlanner.CreateTargetAction(row.Category, item.Path, item.SizeBytes, preview, RuleCatalog.Default)
                             is { } action)
                    {
                        actions.Add(action);
                    }
                }
            }
            else if (row.IsSelected)
            {
                if (row.Id.Equals("apps", StringComparison.OrdinalIgnoreCase) && row.Category.Items.Count == 1)
                {
                    if (CleanupPlanner.CreateAppItemAction(row.Category.Items[0], preview) is { } appAction)
                    {
                        actions.Add(appAction);
                    }
                }
                else if (CleanupPlanner.IsDriveFolderCategory(row.Id))
                {
                    if (CleanupPlanner.CreateMoveAction(
                            row.Category,
                            row.Category.Path,
                            row.Category.SizeBytes,
                            preview,
                            destination,
                            RuleCatalog.Default) is { } moveAction)
                    {
                        actions.Add(moveAction);
                    }
                }
                else
                {
                    actions.AddRange(CleanupPlanner.CreateActions(new[] { row.Category }, preview, RuleCatalog.Default));
                }
            }
        }

        if (actions.Count == 0)
        {
            return;
        }

        DeleteRequested?.Invoke(actions, preview);
    }

    private string ResolveMoveDestination()
    {
        if (!string.IsNullOrWhiteSpace(_moveDestination))
        {
            try
            {
                return System.IO.Path.GetFullPath(_moveDestination);
            }
            catch
            {
                // fall through to the default below
            }
        }

        return _relocateRoot;
    }

    private void BrowseDestination()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = LocalizationService.T("Results.ChooseMoveDestination"),
            Multiselect = false
        };

        if (dialog.ShowDialog() == true)
        {
            MoveDestination = dialog.FolderName;
        }
    }

    private void ApplyFilter()
    {
        var search = SearchText.Trim();
        var desired = _allRows.Where(row => MatchesFilter(row, search)).ToList();

        // Update Rows in place instead of Clear() + re-Add(): rows that stay
        // visible keep their generated item containers, so typing in the search
        // box no longer rebuilds every row template.
        var keep = new HashSet<CategoryRowViewModel>(desired);
        for (var index = Rows.Count - 1; index >= 0; index--)
        {
            if (!keep.Contains(Rows[index]))
            {
                Rows.RemoveAt(index);
            }
        }

        // Rows is now an ordered subsequence of desired (both follow _allRows).
        for (var index = 0; index < desired.Count; index++)
        {
            if (index >= Rows.Count || !ReferenceEquals(Rows[index], desired[index]))
            {
                Rows.Insert(index, desired[index]);
            }
        }

        OnPropertyChanged(nameof(EmptyStateText));
    }

    private bool MatchesFilter(CategoryRowViewModel row, string search)
    {
        if (Filter != ResultsFilter.All && row.Safety.ToString() != Filter.ToString())
        {
            return false;
        }

        return search.Length == 0 ||
               row.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
               row.Description.Contains(search, StringComparison.OrdinalIgnoreCase) ||
               row.Path.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    private void SelectSafe()
    {
        BulkSelect(() =>
        {
            foreach (var row in _allRows)
            {
                row.IsSelected = row.CanSelect && row.Safety == SafetyLevel.Safe;
            }
        });
    }

    private void ClearSelection()
    {
        BulkSelect(() =>
        {
            foreach (var row in _allRows)
            {
                row.IsSelected = false;
            }
        });
    }

    private void UpdateSelection()
    {
        if (_bulkSelecting)
        {
            return;
        }

        (_selectedCount, _selectedBytes) = ComputeSelection();
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedBytes));
        OnPropertyChanged(nameof(SelectedSummary));
        OnPropertyChanged(nameof(HasSelection));
        (DeleteCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }
}