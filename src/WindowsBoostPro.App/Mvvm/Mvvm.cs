using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.App.Mvvm;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter)
    {
        try { _execute(parameter); }
        catch (Exception ex)
        {
            Logger.Error("UI", "Erro ao executar comando", ex);
            Notify.Error("Erro inesperado", ex.Message);
        }
    }
}

/// <summary>Comando assíncrono: executa em segundo plano sem travar a interface e impede cliques repetidos.</summary>
public sealed class AsyncRelayCommand : ICommand, INotifyPropertyChanged
{
    private readonly Func<object?, Task> _execute;
    private readonly Func<object?, bool>? _canExecute;
    private bool _isRunning;

    public AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public AsyncRelayCommand(Func<object?, Task> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            _isRunning = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRunning)));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => !IsRunning && (_canExecute?.Invoke(parameter) ?? true);

    public async void Execute(object? parameter)
    {
        if (IsRunning) return;
        IsRunning = true;
        try { await _execute(parameter); }
        catch (OperationCanceledException) { Notify.Info("Operação cancelada", "A operação foi interrompida."); }
        catch (Exception ex)
        {
            Logger.Error("UI", "Erro em operação assíncrona", ex);
            Notify.Error("Erro", ex.Message);
        }
        finally { IsRunning = false; }
    }
}

/// <summary>Base das páginas: título, estado de carregamento e carregamento inicial sob demanda.</summary>
public abstract class PageViewModel : ObservableObject
{
    private bool _isBusy;
    private string _busyText = "";
    private bool _loaded;

    public abstract string Title { get; }
    public abstract string Subtitle { get; }

    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }
    public string BusyText { get => _busyText; set => Set(ref _busyText, value); }
    public bool IsAdmin => AdminHelper.IsAdmin;

    public async void OnNavigatedTo()
    {
        try
        {
            if (!_loaded)
            {
                _loaded = true;
                await LoadAsync();
            }
            else await RefreshOnReturnAsync();
        }
        catch (Exception ex)
        {
            Logger.Error(Title, "Falha ao carregar a página", ex);
            Notify.Error(Title, "Falha ao carregar: " + ex.Message);
        }
    }

    protected virtual Task LoadAsync() => Task.CompletedTask;
    protected virtual Task RefreshOnReturnAsync() => Task.CompletedTask;

    protected async Task Busy(string text, Func<Task> work)
    {
        IsBusy = true;
        BusyText = text;
        try { await work(); }
        finally { IsBusy = false; BusyText = ""; }
    }
}

/// <summary>Console de saída para comandos nativos (sfc, dism, chkdsk, netsh...).</summary>
public sealed class ConsoleLog : ObservableObject
{
    private readonly System.Text.StringBuilder _sb = new();
    public string Text => _sb.ToString();

    public void Append(string line)
    {
        _sb.AppendLine(line);
        if (_sb.Length > 200_000) _sb.Remove(0, _sb.Length - 150_000);
        OnPropertyChanged(nameof(Text));
    }

    public void Clear() { _sb.Clear(); OnPropertyChanged(nameof(Text)); }
    public IProgress<string> Progress => new Progress<string>(Append);
}
