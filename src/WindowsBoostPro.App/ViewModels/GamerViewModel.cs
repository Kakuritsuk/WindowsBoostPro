using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.ViewModels;

public sealed class GamerViewModel : PageViewModel
{
    public override string Title => "Gamer Boost";
    public override string Subtitle => "Modo de Jogo, energia de alto desempenho e menos apps disputando recursos. Antivírus, firewall e atualizações continuam intactos.";

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly FpsMonitor _fps = new();
    private bool _active;
    private string _powerName = "";
    private bool _gameMode;
    private SystemSnapshot _s = new();
    private string _fpsText = "—";
    private string _fpsNote = "";
    private GameInfo? _selectedGame;
    private string _fpsProcess = "";
    private int _startupCandidates;

    public GamerProfile Profile => AppServices.Settings.Settings.Gamer;
    public bool IsActive { get => _active; private set { Set(ref _active, value); OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(ButtonText)); } }
    public string StatusText => IsActive ? $"ATIVO desde {AppServices.Gamer.State.ActivatedAt:HH:mm}" : "Inativo";
    public string ButtonText => IsActive ? "DESATIVAR GAMER BOOST" : "ATIVAR GAMER BOOST";
    public string PowerName { get => _powerName; private set => Set(ref _powerName, value); }
    public bool GameModeOn { get => _gameMode; private set { Set(ref _gameMode, value); OnPropertyChanged(nameof(GameModeText)); } }
    public string GameModeText => GameModeOn ? "Ativado" : "Desativado";
    public SystemSnapshot S { get => _s; private set => Set(ref _s, value); }
    public string FpsText { get => _fpsText; private set => Set(ref _fpsText, value); }
    public string FpsNote { get => _fpsNote; private set => Set(ref _fpsNote, value); }
    public string FpsProcess { get => _fpsProcess; set => Set(ref _fpsProcess, value); }
    public string GpuText => S.GpuPercent is null ? "N/D" : $"{S.GpuPercent:0}%";
    public int StartupCandidates { get => _startupCandidates; private set => Set(ref _startupCandidates, value); }
    public bool HasPresentMon => FpsMonitor.FindPresentMon() is not null;

    public ObservableCollection<GameInfo> Games { get; } = new();
    public GameInfo? SelectedGame { get => _selectedGame; set { Set(ref _selectedGame, value); if (value?.ExecutablePath is { Length: > 0 } exe) FpsProcess = Path.GetFileNameWithoutExtension(exe); } }
    public ObservableCollection<ProcessEntry> RunningApps { get; } = new();
    public ObservableCollection<ProcessEntry> TopConsumers { get; } = new();

    public AsyncRelayCommand ToggleCommand { get; }
    public AsyncRelayCommand RefreshAppsCommand { get; }
    public ICommand LaunchGameCommand { get; }
    public ICommand AddGameCommand { get; }
    public ICommand StartFpsCommand { get; }
    public ICommand StopFpsCommand { get; }
    public ICommand OpenPageCommand { get; }
    public ICommand SaveProfileCommand { get; }

    public GamerViewModel()
    {
        ToggleCommand = new AsyncRelayCommand(ToggleAsync);
        RefreshAppsCommand = new AsyncRelayCommand(RefreshAppsAsync);
        LaunchGameCommand = new RelayCommand(p =>
        {
            if (p is not GameInfo g) return;
            if (!GamerBoostService.Launch(g, out var err)) Notify.Error("Não foi possível iniciar", err);
            else Notify.Info("Iniciando jogo", g.Name);
        });
        AddGameCommand = new RelayCommand(AddGame);
        StartFpsCommand = new RelayCommand(() =>
        {
            if (string.IsNullOrWhiteSpace(FpsProcess)) { Notify.Warning("Informe o processo", "Digite o nome do executável do jogo (ex.: cs2)."); return; }
            var err = _fps.Start(FpsProcess.Trim());
            FpsNote = err ?? $"Medindo FPS de {FpsProcess}.exe via PresentMon...";
        });
        StopFpsCommand = new RelayCommand(() => { _fps.Stop(); FpsText = "—"; FpsNote = "Medição de FPS parada."; });
        OpenPageCommand = new RelayCommand(p => MainViewModel.Instance.Navigate(p?.ToString() ?? "Startup"));
        SaveProfileCommand = new RelayCommand(() => { SaveProfile(); Notify.Success("Perfil salvo", "Perfil de desempenho para jogos atualizado."); });
        _timer.Tick += async (_, _) => await TickAsync();
        AppServices.Hub.Sampled += s => { S = s; OnPropertyChanged(nameof(GpuText)); };
        IsActive = AppServices.Gamer.State.Active;
        FpsNote = HasPresentMon ? "PresentMon encontrado. Informe o executável do jogo e inicie a medição (requer admin)." : "Para medir FPS, coloque o PresentMon.exe (gratuito, Intel) na pasta Tools do aplicativo. Veja Tools\\LEIA-ME.txt.";
    }

    protected override async Task LoadAsync()
    {
        _timer.Start();
        await RefreshStateAsync();
        var games = await Task.Run(() => AppServices.Gamer.DetectGames(Profile.CustomGames));
        Games.Clear();
        foreach (var g in games) Games.Add(g);
        await RefreshAppsAsync();
        StartupCandidates = await Task.Run(() => AppServices.Startup.GetEntries().Count(e => e.Enabled && !e.IsMicrosoft));
        if (IsActive && (DateTime.Now - AppServices.Gamer.State.ActivatedAt).TotalHours > 12)
            Notify.Warning("Gamer Boost ainda ativo", "O Gamer Boost está ativo há mais de 12 horas. Desative para restaurar o plano de energia anterior.");
    }

    protected override Task RefreshOnReturnAsync() => RefreshStateAsync();

    private async Task RefreshStateAsync()
    {
        var (_, name) = await AppServices.Gamer.GetActivePowerSchemeAsync();
        PowerName = name;
        GameModeOn = GamerBoostService.IsGameModeEnabled();
        IsActive = AppServices.Gamer.State.Active;
    }

    private async Task RefreshAppsAsync()
    {
        var list = await Task.Run(() => ProcessService.Group(AppServices.Processes.GetProcesses()));
        var keep = Profile.AppsToClose.ToHashSet(StringComparer.OrdinalIgnoreCase);
        RunningApps.Clear();
        var session = System.Diagnostics.Process.GetCurrentProcess().SessionId;
        foreach (var p in list.Where(p => !p.IsSystem && !p.IsCritical && p.SessionId == session && p.Name != "WindowsBoostPro")
                     .OrderByDescending(p => p.WorkingSet).Take(30))
        {
            p.IsSelected = keep.Contains(p.Name);
            RunningApps.Add(p);
        }
    }

    private async Task TickAsync()
    {
        if (_fps.IsRunning) FpsText = _fps.CurrentFps is { } f ? $"{f:0}" : "…";
        if (MainViewModel.Instance?.CurrentPage != this) return;
        var list = await Task.Run(() => ProcessService.Group(AppServices.Processes.GetProcesses()));
        TopConsumers.Clear();
        foreach (var p in list.Where(p => !p.IsCritical).OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.WorkingSet).Take(6)) TopConsumers.Add(p);
    }

    private void SaveProfile()
    {
        Profile.AppsToClose = RunningApps.Where(a => a.IsSelected).Select(a => a.Name).Union(Profile.AppsToClose.Where(n => RunningApps.All(r => !r.Name.Equals(n, StringComparison.OrdinalIgnoreCase))), StringComparer.OrdinalIgnoreCase).ToList();
        AppServices.Settings.Save();
    }

    private async Task ToggleAsync()
    {
        if (!IsActive)
        {
            SaveProfile();
            var toClose = RunningApps.Where(a => a.IsSelected).ToList();
            var steps = new List<string>();
            if (Profile.EnableGameMode) steps.Add("• Ativar o Modo de Jogo do Windows");
            if (Profile.HighPerformancePower) steps.Add("• Ativar plano de energia de Alto desempenho (não aplicado na bateria)");
            if (Profile.CloseSelectedApps && toClose.Count > 0) steps.Add($"• Fechar: {string.Join(", ", toClose.Select(a => a.DisplayName))}");
            if (steps.Count == 0) { Notify.Info("Nada a fazer", "Ative ao menos uma opção do perfil."); return; }
            if (!Dialogs.Confirm("Ativar Gamer Boost?", string.Join("\n", steps) + "\n\nAo desativar, o plano de energia e o Modo de Jogo voltam ao estado anterior e você pode reabrir os apps fechados.\n\nAntivírus, firewall, Windows Update e serviços essenciais NÃO são alterados.", "Ativar")) return;
            var log = await AppServices.Gamer.ActivateAsync(Profile, Profile.CloseSelectedApps ? toClose : Enumerable.Empty<ProcessEntry>());
            AppServices.History.AddOperation("Gamer Boost ativado", string.Join(" | ", log));
            Notify.Success("Gamer Boost ativado", string.Join("\n", log.Take(4)));
        }
        else
        {
            var closed = AppServices.Gamer.State.ClosedApps.Count;
            var relaunch = closed > 0 && Dialogs.Confirm("Reabrir aplicativos?", $"{closed} aplicativo(s) foram fechados ao ativar o Gamer Boost. Deseja reabri-los agora?", "Reabrir", cancelText: "Não reabrir");
            var log = await AppServices.Gamer.DeactivateAsync(relaunch);
            _fps.Stop();
            AppServices.History.AddOperation("Gamer Boost desativado", string.Join(" | ", log));
            Notify.Success("Gamer Boost desativado", "Configurações anteriores restauradas.");
        }
        await RefreshStateAsync();
        await RefreshAppsAsync();
    }

    private void AddGame()
    {
        var dlg = new OpenFileDialog { Filter = "Executáveis (*.exe)|*.exe", Title = "Selecione o executável do jogo" };
        if (dlg.ShowDialog() != true) return;
        var g = new GameInfo { Name = Path.GetFileNameWithoutExtension(dlg.FileName), Platform = "Personalizado", InstallPath = Path.GetDirectoryName(dlg.FileName) ?? "", ExecutablePath = dlg.FileName, IsCustom = true };
        Profile.CustomGames.Add(g);
        AppServices.Settings.Save();
        Games.Add(g);
        Notify.Success("Jogo adicionado", g.Name);
    }
}
