namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Windows.Input;
using HezbClean.App.Infrastructure;
using HezbClean.Core;
using HezbClean.Core.Cleanup;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;

public sealed class MoveItemViewModel : ObservableObject
{
    private bool _isSelected;

    public MoveItemViewModel(ScanCategory category)
    {
        Category = category;
        Name = category.Items.Count == 1 ? category.Items[0].Name : category.NameKey;
        Path = category.Path;
        SizeBytes = category.SizeBytes;
        SizeText = Formatting.Size(category.SizeBytes);
        ItemsText = string.Format(LocalizationService.T("Results.ItemsValue"), Formatting.Count(category.ItemCount));
    }

    public event Action? SelectionChanged;

    public ScanCategory Category { get; }
    public string Name { get; }
    public string Path { get; }
    public long SizeBytes { get; }
    public string SizeText { get; }
    public string ItemsText { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                SelectionChanged?.Invoke();
            }
        }
    }
}

/// <summary>
/// "Move" tab: relocates top-level folders of the scanned data drive to another
/// location and leaves a junction behind. Independent of the cleanup results.
/// </summary>
public sealed class MoveViewModel : ObservableObject
{
    private readonly string _relocateRoot;
    private string _destination;
    private bool _isPreview;
    private bool _hasScan;
    private int _selectedCount;
    private long _selectedBytes;
    private bool _bulkSelecting;

    public MoveViewModel(string? relocateRoot = null)
    {
        _relocateRoot = string.IsNullOrWhiteSpace(relocateRoot) ? AppRoot.Moved : relocateRoot;
        _destination = _relocateRoot;
        Items = new ObservableCollection<MoveItemViewModel>();
        CreatePlanCommand = new RelayCommand(CreatePlan, () => SelectedCount > 0 && DestinationValid);
        SelectAllCommand = new RelayCommand(() => SetAll(true));
        ClearSelectionCommand = new RelayCommand(() => SetAll(false));
        BrowseDestinationCommand = new RelayCommand(BrowseDestination);
    }

    public event Action<IReadOnlyList<CleanupAction>, bool>? CreatePlanRequested;

    public string Title => LocalizationService.T("Move.Title");
    public string Subtitle => LocalizationService.T("Move.Subtitle");

    public ObservableCollection<MoveItemViewModel> Items { get; }

    public bool HasItems => Items.Count > 0;
    public string EmptyStateText => LocalizationService.T(_hasScan ? "Move.Empty" : "Move.NoScan");

    public int SelectedCount => _selectedCount;
    public long SelectedBytes => _selectedBytes;
    public string SelectedSummary => string.Format(
        LocalizationService.T("Results.SelectedSummary"),
        SelectedCount,
        Formatting.Size(SelectedBytes));

    public string Destination
    {
        get => _destination;
        set
        {
            if (SetProperty(ref _destination, value))
            {
                OnPropertyChanged(nameof(DestinationValid));
                (CreatePlanCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Resolved destination (falls back to the relocate root).</summary>
    public string DestinationRoot
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_destination))
            {
                try
                {
                    return System.IO.Path.GetFullPath(_destination);
                }
                catch
                {
                    // fall through to the default below
                }
            }

            return _relocateRoot;
        }
    }

    public bool DestinationValid
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_destination))
            {
                return true;
            }

            try
            {
                var full = System.IO.Path.GetFullPath(_destination);
                return !full.Equals(System.IO.Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    public ICommand CreatePlanCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand BrowseDestinationCommand { get; }

    /// <summary>Loads the movable top-level folders ("drive:*" categories) from a scan.</summary>
    public void Load(ScanResult result)
    {
        _isPreview = result.IsPreview;
        _hasScan = true;
        Items.Clear();

        foreach (var category in result.Categories.Where(c => CleanupPlanner.IsDriveFolderCategory(c.Id)))
        {
            var item = new MoveItemViewModel(category);
            item.SelectionChanged += UpdateSelection;
            Items.Add(item);
        }

        UpdateSelection();
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(EmptyStateText));
    }

    public IReadOnlyList<CleanupAction> BuildActions()
    {
        var destination = DestinationRoot;
        var actions = new List<CleanupAction>();
        foreach (var item in Items.Where(i => i.IsSelected))
        {
            if (CleanupPlanner.CreateMoveAction(
                    item.Category,
                    item.Path,
                    item.SizeBytes,
                    _isPreview,
                    destination,
                    RuleCatalog.Default) is { } action)
            {
                actions.Add(action);
            }
        }

        return actions;
    }

    private void CreatePlan()
    {
        var actions = BuildActions();
        if (actions.Count > 0)
        {
            CreatePlanRequested?.Invoke(actions, _isPreview);
        }
    }

    private void SetAll(bool selected)
    {
        _bulkSelecting = true;
        try
        {
            foreach (var item in Items)
            {
                item.IsSelected = selected;
            }
        }
        finally
        {
            _bulkSelecting = false;
        }

        UpdateSelection();
    }

    private void UpdateSelection()
    {
        if (_bulkSelecting)
        {
            return;
        }

        _selectedCount = Items.Count(item => item.IsSelected);
        _selectedBytes = Items.Where(item => item.IsSelected).Sum(item => item.SizeBytes);
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedBytes));
        OnPropertyChanged(nameof(SelectedSummary));
        (CreatePlanCommand as RelayCommand)?.RaiseCanExecuteChanged();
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
            Destination = dialog.FolderName;
        }
    }
}
