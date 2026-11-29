namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Windows.Input;
using HezbClean.App.Infrastructure;
using HezbClean.Core.Cleanup;
using HezbClean.Core.Models;

public sealed class ConfirmActionRowViewModel
{
    public ConfirmActionRowViewModel(CleanupAction action)
    {
        Action = action;
        Title = LocalizationService.T(action.TitleKey);
        SizeText = Formatting.Size(action.EstimatedBytes);
    }

    public CleanupAction Action { get; }
    public string Title { get; }
    public string SizeText { get; }
}

/// <summary>
/// Modal "are you sure?" step shown after the user picks what to delete.
/// Replaces the old full-screen cleanup plan.
/// </summary>
public sealed class ConfirmCleanupViewModel : ObservableObject
{
    private bool _isOpen;
    private string _summary = string.Empty;
    private string _bytesText = "—";
    private bool _hasAdminActions;
    private bool _isMoveOnly;

    public ConfirmCleanupViewModel()
    {
        Actions = new ObservableCollection<ConfirmActionRowViewModel>();
        Warnings = new ObservableCollection<string>();
        ConfirmCommand = new RelayCommand(Confirm);
        CancelCommand = new RelayCommand(Close);
    }

    public event Action<CleanupPlan>? Confirmed;

    public ObservableCollection<ConfirmActionRowViewModel> Actions { get; }
    public ObservableCollection<string> Warnings { get; }

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    public string BytesText
    {
        get => _bytesText;
        private set => SetProperty(ref _bytesText, value);
    }

    public bool HasWarnings => Warnings.Count > 0;

    /// <summary>Every action moves a folder: the popup must not say "delete".</summary>
    public bool IsMoveOnly
    {
        get => _isMoveOnly;
        private set
        {
            if (SetProperty(ref _isMoveOnly, value))
            {
                OnPropertyChanged(nameof(TitleText));
                OnPropertyChanged(nameof(MessageText));
                OnPropertyChanged(nameof(AcceptText));
            }
        }
    }

    public string TitleText => LocalizationService.T(IsMoveOnly ? "Confirm.TitleMove" : "Confirm.Title");
    public string MessageText => LocalizationService.T(IsMoveOnly ? "Confirm.MessageMove" : "Confirm.Message");
    public string AcceptText => LocalizationService.T(IsMoveOnly ? "Confirm.AcceptMove" : "Confirm.Accept");

    public bool HasAdminActions
    {
        get => _hasAdminActions;
        private set => SetProperty(ref _hasAdminActions, value);
    }

    public ICommand ConfirmCommand { get; }
    public ICommand CancelCommand { get; }

    public void Open(IReadOnlyList<CleanupAction> actions)
    {
        if (actions.Count == 0)
        {
            return;
        }

        Actions.Clear();
        Warnings.Clear();
        foreach (var action in actions)
        {
            Actions.Add(new ConfirmActionRowViewModel(action));
        }

        foreach (var warning in actions.SelectMany(a => a.WarningKeys).Distinct())
        {
            Warnings.Add(LocalizationService.T(warning));
        }

        var bytes = actions.Sum(a => a.EstimatedBytes);
        BytesText = Formatting.Size(bytes);
        Summary = string.Format(LocalizationService.T("Confirm.Summary"), actions.Count, Formatting.Size(bytes));
        HasAdminActions = actions.Any(a => a.RequiresAdmin);
        IsMoveOnly = actions.All(a => a.Kind.Equals("move", StringComparison.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(HasWarnings));
        IsOpen = true;
    }

    public void Close() => IsOpen = false;

    private void Confirm()
    {
        if (!IsOpen)
        {
            return;
        }

        var plan = new CleanupPlan(Actions.Select(row => row.Action).ToList());
        IsOpen = false;
        Confirmed?.Invoke(plan);
    }
}
