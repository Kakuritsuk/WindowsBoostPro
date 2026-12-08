using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.ViewModels;

public sealed class ToolTile
{
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string Glyph { get; init; } = "";
    public ICommand Command { get; init; } = null!;
}

public sealed class AdvancedViewModel : PageViewModel
{
    public override string Title => "Ferramentas avançadas";
    public override string Subtitle => "Gerenciadores completos, informações de hardware e sistema, pontos de restauração e ferramentas nativas do Windows";

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private int _tab;
    private string _procFilter = "";
    private ProcessEntry? _selectedProc;
    private SystemSnapshot _s = new();
    private double[] _cpu = Array.Empty<double>(), _ram = Array.Empty<double>(), _gpu = Array.Empty<double>(), _disk = Array.Empty<double>();
    private string _restoreError = "";

    public ObservableCollection<ToolTile> Tools { get; } = new();
    public ConsoleLog Log { get; } = new();
    public int SelectedTab { get => _tab; set { Set(ref _tab, value); _ = OnTabAsync(); } }

    public ObservableCollection<ProcessEntry> Processes { get; } = new();
    public ICollectionView ProcessView { get; }
    public string ProcessFilter { get => _procFilter; set { Set(ref _procFilter, value); ProcessView.Refresh(); } }
    public ProcessEntry? SelectedProcess { get => _selectedProc; set => Set(ref _selectedProc, value); }

    public ServicesPanelViewModel ServicesPanel => ServicesPanelViewModel.Shared;
    public ProgramsPanelViewModel ProgramsPanel => ProgramsPanelViewModel.Shared;

    public ObservableCollection<HardwareItem> Hardware { get; } = new();
    public ICollectionView HardwareView { get; }
    public WindowsVersionInfo Windows => AppServices.WindowsVersion;
    public SystemSnapshot S { get => _s; private set => Set(ref _s, value); }
    public double[] CpuHistory { get => _cpu; private set => Set(ref _cpu, value); }
    public double[] RamHistory { get => _ram; private set => Set(ref _ram, value); }
    public double[] GpuHistory { get => _gpu; private set => Set(ref _gpu, value); }
    public double[] DiskHistory { get => _disk; private set => Set(ref _disk, value); }
    public string TempText => S.TemperatureC is null ? "Sensor indisponível" : $"{S.TemperatureC:0} °C ({S.TemperatureSource})";

    public ObservableCollection<RestorePointInfo> RestorePoints { get; } = new();
    public string RestoreError { get => _restoreError; private set => Set(ref _restoreError, value); }

    public ICommand KillProcessCommand { get; }
    public ICommand OpenProcessLocationCommand { get; }
    public AsyncRelayCommand RefreshProcessesCommand { get; }
    public AsyncRelayCommand RefreshHardwareCommand { get; }
    public AsyncRelayCommand CopyHardwareCommand { get; }
    public AsyncRelayCommand RefreshRestoreCommand { get; }
    public AsyncRelayCommand CreateRestoreCommand { get; }
    public ICommand OpenRestoreWizardCommand { get; }
    public ICommand OpenProtectionCommand { get; }

    public AdvancedViewModel()
    {
        ProcessView = CollectionViewSource.GetDefaultView(Processes);
        ProcessView.Filter = o => o is ProcessEntry p && (string.IsNullOrWhiteSpace(ProcessFilter) || p.DisplayName.Contains(ProcessFilter, StringComparison.OrdinalIgnoreCase) || p.Pid.ToString() == ProcessFilter);
        HardwareView = CollectionViewSource.GetDefaultView(Hardware);
        HardwareView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(HardwareItem.Category)));

        KillProcessCommand = new RelayCommand(() =>
        {
            var p = SelectedProcess;
            if (p is null) return;
            if (p.IsCritical) { Dialogs.Alert("Processo protegido", $"{p.Name} é crítico para o Windows e não pode ser encerrado."); return; }
            if (!Dialogs.Confirm($"Encerrar {p.DisplayName} (PID {p.Pid})?", "Dados não salvos podem ser perdidos.", "Encerrar", danger: true)) return;
            var (_, errors) = ProcessService.Kill(new[] { p.Pid });
            if (errors.Count > 0) Notify.Error("Falha ao encerrar", errors[0]); else Notify.Success("Processo encerrado", p.DisplayName);
            _ = RefreshProcessesAsync();
        }, () => SelectedProcess is not null);
        OpenProcessLocationCommand = new RelayCommand(() => { if (SelectedProcess is { Path.Length: > 0 } p) StartupService.OpenFileLocation(p.Path); }, () => SelectedProcess is { Path.Length: > 0 });
        RefreshProcessesCommand = new AsyncRelayCommand(RefreshProcessesAsync);
        RefreshHardwareCommand = new AsyncRelayCommand(LoadHardwareAsync);
        CopyHardwareCommand = new AsyncRelayCommand(async () =>
        {
            if (Hardware.Count == 0) await LoadHardwareAsync();
            var text = $"{Windows.FriendlyName}\n" + string.Join("\n", Hardware.Select(h => $"[{h.Category}] {h.Name}: {h.Value}"));
            System.Windows.Clipboard.SetText(text);
            Notify.Success("Copiado", "Informações de hardware copiadas para a área de transferência.");
        });
        RefreshRestoreCommand = new AsyncRelayCommand(LoadRestorePointsAsync);
        CreateRestoreCommand = new AsyncRelayCommand(async () =>
        {
            var (ok, msg) = await AppServices.RestorePoints.CreateAsync("Windows Boost Pro: ponto manual");
            if (ok) Notify.Success("Ponto de restauração criado", msg); else Notify.Warning("Ponto de restauração", msg);
            AppServices.History.AddOperation("Ponto de restauração", msg, 0, ok);
            await LoadRestorePointsAsync();
        });
        OpenRestoreWizardCommand = new RelayCommand(() =>
        {
            if (Dialogs.Confirm("Abrir a Restauração do Sistema?", "O assistente oficial do Windows será aberto. Restaurar um ponto desfaz instalações de programas, drivers e alterações de configuração feitas após aquele ponto (seus documentos não são afetados) e exige reiniciar o PC.", "Abrir assistente"))
                RestorePointService.OpenRestoreWizard();
        });
        OpenProtectionCommand = new RelayCommand(RestorePointService.OpenProtectionSettings);

        BuildTools();
        _timer.Tick += async (_, _) => { if (MainViewModel.Instance?.CurrentPage == this && SelectedTab == 1) await RefreshProcessesAsync(); };
        AppServices.Hub.Sampled += s =>
        {
            if (MainViewModel.Instance?.CurrentPage != this || SelectedTab != 5) return;
            S = s;
            OnPropertyChanged(nameof(TempText));
            CpuHistory = AppServices.Hub.CpuHistory.ToArray();
            RamHistory = AppServices.Hub.RamHistory.ToArray();
            GpuHistory = AppServices.Hub.GpuHistory.ToArray();
            DiskHistory = AppServices.Hub.DiskHistory.ToArray();
        };
    }

    private void BuildTools()
    {
        ICommand Nav(string page, Action<MainViewModel>? after = null) => new RelayCommand(() => { MainViewModel.Instance.Navigate(page); after?.Invoke(MainViewModel.Instance); });
        ICommand Run(string exe, string args = "") => new RelayCommand(() =>
        {
            try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true }); }
            catch (Exception ex) { Notify.Error("Não foi possível abrir", ex.Message); }
        });

        Tools.Add(new ToolTile { Title = "Limpar cache DNS", Description = "ipconfig /flushdns", Glyph = "", Command = new AsyncRelayCommand(async () =>
        {
            var r = await AppServices.Network.FlushDnsAsync();
            Log.Append(r.Output.Trim());
            if (r.Success) Notify.Success("Cache DNS limpo", "Concluído."); else Notify.Error("Falha", r.Output.Trim());
        }) });
        Tools.Add(new ToolTile { Title = "Reiniciar adaptador de rede", Description = "Desativa e reativa o adaptador", Glyph = "", Command = Nav("Internet", m => m.Page<InternetViewModel>().SelectedTab = 3) });
        Tools.Add(new ToolTile { Title = "Diagnóstico de rede", Description = "Gateway, DNS, internet, Winsock, TCP", Glyph = "", Command = Nav("Internet", m => { var i = m.Page<InternetViewModel>(); i.SelectedTab = 1; i.DiagnoseCommand.Execute(null); }) });
        Tools.Add(new ToolTile { Title = "Integridade do sistema", Description = "SFC e DISM", Glyph = "", Command = Nav("System", m => m.Page<SystemBoostViewModel>().SelectedTab = 2) });
        Tools.Add(new ToolTile { Title = "Análise de disco", Description = "Otimizar, CHKDSK, espaço", Glyph = "", Command = Nav("System", m => m.Page<SystemBoostViewModel>().SelectedTab = 1) });
        Tools.Add(new ToolTile { Title = "Gerenciador de processos", Description = "Todos os processos em execução", Glyph = "", Command = new RelayCommand(() => SelectedTab = 1) });
        Tools.Add(new ToolTile { Title = "Gerenciador de serviços", Description = "Iniciar, parar, tipo de inicialização", Glyph = "", Command = new RelayCommand(() => SelectedTab = 2) });
        Tools.Add(new ToolTile { Title = "Gerenciador de inicialização", Description = "Apps que iniciam com o Windows", Glyph = "", Command = Nav("Startup") });
        Tools.Add(new ToolTile { Title = "Programas instalados", Description = "Uso, tamanho e desinstalação", Glyph = "", Command = new RelayCommand(() => SelectedTab = 3) });
        Tools.Add(new ToolTile { Title = "Informações de hardware", Description = "CPU, RAM, GPU, discos, placa-mãe", Glyph = "", Command = new RelayCommand(() => SelectedTab = 4) });
        Tools.Add(new ToolTile { Title = "Versão do Windows e monitor", Description = "Build, edição, CPU/GPU/RAM/disco/temperatura", Glyph = "", Command = new RelayCommand(() => SelectedTab = 5) });
        Tools.Add(new ToolTile { Title = "Pontos de restauração", Description = "Criar, listar e restaurar", Glyph = "", Command = new RelayCommand(() => SelectedTab = 6) });
        Tools.Add(new ToolTile { Title = "Exportar relatório do sistema", Description = "HTML ou PDF", Glyph = "", Command = Nav("Reports") });
        Tools.Add(new ToolTile { Title = "Gerenciador de Dispositivos", Description = "Ferramenta do Windows (drivers)", Glyph = "", Command = Run("devmgmt.msc") });
        Tools.Add(new ToolTile { Title = "Monitor de Recursos", Description = "Ferramenta do Windows (resmon)", Glyph = "", Command = Run("resmon.exe") });
        Tools.Add(new ToolTile { Title = "Visualizador de Eventos", Description = "Logs do Windows", Glyph = "", Command = Run("eventvwr.msc") });
    }

    private async Task OnTabAsync()
    {
        try
        {
            switch (SelectedTab)
            {
                case 1: await RefreshProcessesAsync(); break;
                case 2: ServicesPanel.OnlyRecommended = false; await ServicesPanel.EnsureLoadedAsync(); break;
                case 3: ProgramsPanel.OnlyRarelyUsed = false; await ProgramsPanel.EnsureLoadedAsync(); break;
                case 4: if (Hardware.Count == 0) await LoadHardwareAsync(); break;
                case 5: S = AppServices.Hub.Current; OnPropertyChanged(nameof(TempText)); break;
                case 6: await LoadRestorePointsAsync(); break;
            }
        }
        catch (Exception ex) { Logger.Error("Avançado", "Falha ao carregar aba", ex); }
    }

    protected override Task LoadAsync()
    {
        _timer.Start();
        return Task.CompletedTask;
    }

    private async Task RefreshProcessesAsync()
    {
        var list = await Task.Run(() => AppServices.Processes.GetProcesses().OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.WorkingSet).ToList());
        var sel = SelectedProcess?.Pid;
        Processes.Clear();
        foreach (var p in list) Processes.Add(p);
        SelectedProcess = Processes.FirstOrDefault(p => p.Pid == sel);
    }

    private async Task LoadHardwareAsync()
    {
        await Busy("Lendo informações de hardware...", async () =>
        {
            var list = await Task.Run(() => AppServices.SystemInfo.GetHardware());
            Hardware.Clear();
            foreach (var h in list) Hardware.Add(h);
        });
    }

    private async Task LoadRestorePointsAsync()
    {
        var (points, error) = await AppServices.RestorePoints.ListAsync();
        RestoreError = error ?? (points.Count == 0 ? "Nenhum ponto de restauração encontrado. Verifique se a Proteção do Sistema está ativada." : "");
        RestorePoints.Clear();
        foreach (var p in points) RestorePoints.Add(p);
    }
}
