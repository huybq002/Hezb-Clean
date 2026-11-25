namespace HezbClean.App.ViewModels;

using System.Collections.ObjectModel;
using System.Windows.Input;
using HezbClean.App.Infrastructure;
using HezbClean.Booster.Platform.Startup;

public sealed class StartupRowViewModel : ObservableObject
{
    private readonly StartupViewModel _owner;
    private bool _isOn;
    private bool _suppress;

    public StartupRowViewModel(StartupViewModel owner, StartupEntry entry)
    {
        _owner = owner;
        Entry = entry;
        _isOn = entry.Enabled;
        LockText = entry.Locked
            ? LocalizationService.T("Startup.Lock." + entry.LockReason)
            : string.Empty;
        SourceText = entry.SourceLabel + (entry.NeedsAdmin ? "  ·  " + LocalizationService.T("Startup.NeedsAdmin") : string.Empty);
    }

    public StartupEntry Entry { get; }
    public string Name => Entry.Name;
    public string Command => Entry.Command;
    public bool CanToggle => !Entry.Locked;
    public bool IsLocked => Entry.Locked;
    public string LockText { get; }
    public string SourceText { get; }

    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (_suppress || !SetProperty(ref _isOn, value))
            {
                return;
            }

            _owner.Toggle(this);
        }
    }

    /// <summary>Puts the box back after Windows refused the change, without re-triggering it.</summary>
    public void Revert(bool value)
    {
        _suppress = true;
        IsOn = value;
        _suppress = false;
    }
}

/// <summary>Apps that start with Windows: switch them on or off the way Task Manager does.</summary>
public sealed class StartupViewModel : ObservableObject
{
    private readonly StartupManager _manager;
    private bool _isLoading;
    private string _message = string.Empty;

    public StartupViewModel(StartupManager manager)
    {
        _manager = manager;
        Rows = new ObservableCollection<StartupRowViewModel>();
        ReloadCommand = new AsyncRelayCommand(LoadAsync, () => !IsLoading);
    }

    public ObservableCollection<StartupRowViewModel> Rows { get; }
    public ICommand ReloadCommand { get; }
    public bool HasRows => Rows.Count > 0;

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                (ReloadCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    public string Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
            }
        }
    }

    public bool HasMessage => !string.IsNullOrEmpty(_message);

    public string CountText => string.Format(LocalizationService.T("Startup.Count"),
        Rows.Count(r => r.IsOn), Rows.Count);

    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var entries = await Task.Run(() => _manager.List()).ConfigureAwait(true);
            Rows.Clear();
            foreach (var entry in entries)
            {
                Rows.Add(new StartupRowViewModel(this, entry));
            }

            Message = string.Empty;
            OnPropertyChanged(nameof(HasRows));
            OnPropertyChanged(nameof(CountText));
        }
        finally
        {
            IsLoading = false;
        }
    }

    public void Toggle(StartupRowViewModel row)
    {
        try
        {
            _manager.SetEnabled(row.Entry.Id, row.IsOn);
            Message = string.Empty;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            Message = string.Format(LocalizationService.T("Startup.AdminNeeded"), row.Name);
            row.Revert(!row.IsOn);
        }
        catch (Exception exception)
        {
            Message = exception.Message;
            row.Revert(!row.IsOn);
        }

        OnPropertyChanged(nameof(CountText));
    }
}
