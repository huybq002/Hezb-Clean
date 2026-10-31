namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using HezbClean.App.Infrastructure;
using HezbClean.Core.Cleanup;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;

public sealed class CleanupActionRowViewModel : ObservableObject
{
    private bool _isSelected = true;

    public CleanupActionRowViewModel(CleanupAction action)
    {
        Action = action;
        Title = LocalizationService.T(action.TitleKey);
        Detail = LocalizationService.T(action.DetailKey);
        SafetyText = LocalizationService.T($"Safety.{action.Safety}");
        WarningText = string.Join("  ·  ", action.WarningKeys.Select(LocalizationService.T));
    }

    public CleanupAction Action { get; }
    public string Title { get; }
    public string Detail { get; }
    public string SizeText => Formatting.Size(Action.EstimatedBytes);
    public SafetyLevel Safety => Action.Safety;
    public string SafetyText { get; }
    public bool RequiresAdmin => Action.RequiresAdmin;
    public string AdminText => LocalizationService.T("Common.Admin");
    public string WarningText { get; }
    public bool HasWarnings => !string.IsNullOrWhiteSpace(WarningText);

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed class CleanupPlanViewModel : ObservableObject
{
    private readonly List<CleanupActionRowViewModel> _allRows = new();
    private string _confirmationText = string.Empty;
    private bool _hasSelection;
    private string _selectedSummary = string.Empty;
    private string _selectedBytesText = "—";

    public CleanupPlanViewModel()
    {
        Actions = new ObservableCollection<CleanupActionRowViewModel>();
        Warnings = new ObservableCollection<string>();
        ApplyCommand = new RelayCommand(Apply, () => IsConfirmed);
        CancelCommand = new RelayCommand(() => CancelRequested?.Invoke());
    }

    public event Action<CleanupPlan>? ApplyRequested;
    public event Action? CancelRequested;

    public string Title => LocalizationService.T("Plan.Title");
    public string Subtitle => LocalizationService.T("Plan.Subtitle");
    public ObservableCollection<CleanupActionRowViewModel> Actions { get; }
    public ObservableCollection<string> Warnings { get; }

    public bool HasSelection
    {
        get => _hasSelection;
        private set => SetProperty(ref _hasSelection, value);
    }

    public string SelectedSummary
    {
        get => _selectedSummary;
        private set => SetProperty(ref _selectedSummary, value);
    }

    public string SelectedBytesText
    {
        get => _selectedBytesText;
        private set => SetProperty(ref _selectedBytesText, value);
    }

    public string ConfirmationWord => LocalizationService.T("Plan.ConfirmWord");

    public string ConfirmationText
    {
        get => _confirmationText;
        set
        {
            if (SetProperty(ref _confirmationText, value))
            {
                OnPropertyChanged(nameof(IsConfirmed));
                (ApplyCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsConfirmed =>
        HasSelection &&
        string.Equals(ConfirmationText.Trim(), ConfirmationWord, StringComparison.OrdinalIgnoreCase);

    public ICommand ApplyCommand { get; }
    public ICommand CancelCommand { get; }

    public void Load(IEnumerable<ScanCategory> categories, bool isPreview)
    {
        LoadActions(CleanupPlanner.CreateActions(categories, isPreview, RuleCatalog.Default));
    }

    public void LoadActions(IEnumerable<CleanupAction> actions)
    {
        _allRows.Clear();
        Actions.Clear();
        Warnings.Clear();

        foreach (var row in actions.Select(a => new CleanupActionRowViewModel(a)))
        {
            row.PropertyChanged += RowOnPropertyChanged;
            _allRows.Add(row);
            Actions.Add(row);
        }

        ConfirmationText = string.Empty;
        Refresh();
    }

    private void RowOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CleanupActionRowViewModel.IsSelected))
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        HasSelection = _allRows.Any(r => r.IsSelected);
        var bytes = _allRows.Where(r => r.IsSelected).Sum(r => r.Action.EstimatedBytes);
        SelectedBytesText = Formatting.Size(bytes);
        SelectedSummary = string.Format(
            LocalizationService.T("Plan.SelectedSummary"),
            _allRows.Count(r => r.IsSelected),
            Formatting.Size(bytes));

        Warnings.Clear();
        foreach (var warning in _allRows
                     .Where(r => r.IsSelected)
                     .SelectMany(r => r.Action.WarningKeys)
                     .Distinct())
        {
            Warnings.Add(LocalizationService.T(warning));
        }

        OnPropertyChanged(nameof(IsConfirmed));
        (ApplyCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void Apply()
    {
        var actions = _allRows.Where(r => r.IsSelected).Select(r => r.Action).ToList();
        if (actions.Count == 0)
        {
            return;
        }

        ApplyRequested?.Invoke(new CleanupPlan(actions));
    }
}
