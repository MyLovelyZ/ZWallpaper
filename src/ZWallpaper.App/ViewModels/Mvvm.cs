using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using ZWallpaper.Core;

namespace ZWallpaper.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

/// <summary>
/// ICommand for sync or async actions. While an async action runs, the command is disabled,
/// so double-clicking "Start" can't start two wallpapers.
/// </summary>
public sealed class RelayCommand : ICommand
{
    private readonly Func<Task> _execute;
    private readonly Func<bool>? _canExecute;
    private bool _running;

    /// <summary>Receives exceptions thrown by any command, to show them to the user.</summary>
    public static Action<Exception>? ErrorHandler { get; set; }

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(() => { execute(); return Task.CompletedTask; }, canExecute) { }

    public RelayCommand(Func<Task> execute, Func<bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => !_running && (_canExecute?.Invoke() ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
            return;
        _running = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await _execute();
        }
        catch (Exception ex)
        {
            Log.Error("Command failed", ex);
            ErrorHandler?.Invoke(ex);
        }
        finally
        {
            _running = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }
}

/// <summary>ICommand that acts on its parameter, like a list row's own ✕ button.</summary>
public sealed class ParameterCommand<T>(Action<T> execute, Func<T, bool>? canExecute = null) : ICommand where T : class
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => parameter is T item && (canExecute?.Invoke(item) ?? true);

    public void Execute(object? parameter)
    {
        if (parameter is not T item || !CanExecute(item))
            return;
        try { execute(item); }
        catch (Exception ex)
        {
            Log.Error("Command failed", ex);
            RelayCommand.ErrorHandler?.Invoke(ex);
        }
    }
}
