using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.ViewModels;

public sealed class SettingsViewModel : PageViewModel
{
    public override string Title => "Configurações";
    public override string Subtitle => "Preferências do Windows Boost Pro, segurança das alterações, histórico e logs";

    private string _updateText = "";
    private string _logText = "";
    private AppSettings S => AppServices.Settings.Settings;

    public bool RunAtStartup { get => S.RunAtStartup; set { S.RunAtStartup = value; Save(); } }
    public bool StartMinimized { get => S.StartMinimized; set { S.StartMinimized = value; Save(); } }
    public bool CheckUpdates { get => S.CheckUpdates; set { S.CheckUpdates = value; Save(); } }
    public bool Notifications { get => S.Notifications; set { S.Notifications = value; Save(); } }
    public bool CreateRestorePoint
    {
        get => S.CreateRestorePoint;
        set
        {
            if (!value && !Dialogs.Confirm("Desativar pontos de restauração automáticos?", "Sem o ponto de restauração, as alterações continuam registradas e reversíveis pelo histórico do app, mas você perde a camada extra de segurança do Windows.", "Desativar", danger: true))
            { OnPropertyChanged(); return; }
            S.CreateRestorePoint = value; Save();
        }
    }
    public bool AllowVirtualAdapterDns
    {
        get => S.AllowVirtualAdapterDns;
        set
        {
            if (value && !Dialogs.Confirm("Permitir DNS em VPN?", "Com esta opção, adaptadores virtuais/VPN (Radmin, Hamachi, ZeroTier...) aparecem na aba DNS e podem ter o DNS trocado.\n\nDNS fixo nesses adaptadores costuma deixar jogos e launchers (ex.: Valorant, LoL) sem conectar. Só ligue se souber o que está fazendo.", "Permitir", danger: true))
            { OnPropertyChanged(); return; }
            S.AllowVirtualAdapterDns = value; Save();
        }
    }
    public bool IsDark { get => S.Theme != "Light"; set { if (value) SetTheme("Dark"); } }
    public bool IsLight { get => S.Theme == "Light"; set { if (value) SetTheme("Light"); } }
    public string[] Languages { get; } = { "Português (Brasil)" };
    public string Language { get => "Português (Brasil)"; set { } }
    public string UpdateUrl { get => S.UpdateManifestUrl; set { S.UpdateManifestUrl = value.Trim(); Save(); } }
    public string UpdateText { get => _updateText; private set => Set(ref _updateText, value); }
    public string LogText { get => _logText; private set => Set(ref _logText, value); }
    public string VersionText => $"Windows Boost Pro {SettingsService.CurrentVersion.ToString(3)} • .NET {Environment.Version} • {AppServices.WindowsVersion.FriendlyName}";
    public string DataFolder => AppPaths.Root;
    public ObservableCollection<OperationEntry> History { get; } = new();

    public AsyncRelayCommand CheckUpdatesCommand { get; }
    public ICommand OpenLogsCommand { get; }
    public ICommand OpenDataCommand { get; }
    public ICommand OpenBackupsCommand { get; }
    public ICommand RefreshLogCommand { get; }
    public ICommand ClearHistoryCommand { get; }
    public ICommand GoToChangesCommand { get; }

    public SettingsViewModel()
    {
        CheckUpdatesCommand = new AsyncRelayCommand(async () =>
        {
            UpdateText = "Verificando...";
            var info = await AppServices.Updates.CheckAsync(S.UpdateManifestUrl);
            UpdateText = info.Message + (string.IsNullOrEmpty(info.Notes) ? "" : $"\n{info.Notes}");
            if (info.Available && Dialogs.Confirm("Atualização disponível", $"Versão {info.Version} disponível.\n\n{info.Notes}\n\nAbrir a página de download?", "Abrir download"))
                try { Process.Start(new ProcessStartInfo(info.Url) { UseShellExecute = true }); } catch { }
        });
        OpenLogsCommand = new RelayCommand(() => Open(AppPaths.Logs));
        OpenDataCommand = new RelayCommand(() => Open(AppPaths.Root));
        OpenBackupsCommand = new RelayCommand(() => Open(AppPaths.Backups));
        RefreshLogCommand = new RelayCommand(LoadLog);
        ClearHistoryCommand = new RelayCommand(() =>
        {
            if (!Dialogs.Confirm("Limpar histórico de otimizações?", "Remove a lista de operações e as capturas antes/depois. As alterações do sistema continuam registradas e reversíveis em Relatórios.", "Limpar histórico")) return;
            AppServices.History.Clear();
            LoadHistory();
        });
        GoToChangesCommand = new RelayCommand(() => MainViewModel.Instance.Navigate("Reports"));
        Logger.EntryWritten += e => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (MainViewModel.Instance?.CurrentPage == this) LogText += e + Environment.NewLine;
        });
    }

    protected override Task LoadAsync()
    {
        LoadLog();
        LoadHistory();
        if (S.CheckUpdates && !string.IsNullOrWhiteSpace(S.UpdateManifestUrl)) CheckUpdatesCommand.Execute(null);
        return Task.CompletedTask;
    }

    protected override Task RefreshOnReturnAsync() { LoadLog(); LoadHistory(); return Task.CompletedTask; }

    private void LoadLog() => LogText = string.Join(Environment.NewLine, Logger.ReadRecent(400)) + Environment.NewLine;

    private void LoadHistory()
    {
        History.Clear();
        foreach (var o in AppServices.History.Data.Operations.OrderByDescending(o => o.Time).Take(100)) History.Add(o);
    }

    private void SetTheme(string theme)
    {
        S.Theme = theme;
        Save();
        ThemeService.Apply(theme);
        OnPropertyChanged(nameof(IsDark));
        OnPropertyChanged(nameof(IsLight));
    }

    private void Save()
    {
        AppServices.Settings.Save();
        OnPropertyChanged(string.Empty);
    }

    private static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception ex) { Notify.Error("Falha", ex.Message); }
    }
}
