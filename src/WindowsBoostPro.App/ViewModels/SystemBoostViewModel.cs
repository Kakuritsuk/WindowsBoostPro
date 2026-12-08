using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.ViewModels;

public sealed class CategorySummary
{
    public CleanupCategory Category { get; init; }
    public string Name => CleanupService.CategoryName(Category);
    public long Size { get; init; }
    public int Count { get; init; }
    public string SizeText => Fmt.Bytes(Size);
}

public sealed class SystemBoostViewModel : PageViewModel
{
    public override string Title => "System Boost";
    public override string Subtitle => "Deixe o Windows mais leve: arquivos desnecessários, processos pesados, serviços, discos e integridade do sistema";

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private int _tab;
    private long _junkTotal;
    private int _startupEnabled, _backgroundApps;
    private bool _junkScanned;

    public ServicesPanelViewModel ServicesPanel => ServicesPanelViewModel.Shared;
    public ProgramsPanelViewModel ProgramsPanel => ProgramsPanelViewModel.Shared;
    public IntegrityPanelViewModel IntegrityPanel => IntegrityPanelViewModel.Shared;
    public DisksPanelViewModel DisksPanel => DisksPanelViewModel.Shared;

    public int SelectedTab { get => _tab; set { Set(ref _tab, value); _ = OnTabAsync(); } }
    public ObservableCollection<ProcessEntry> TopCpu { get; } = new();
    public ObservableCollection<ProcessEntry> TopRam { get; } = new();
    public ObservableCollection<CategorySummary> Junk { get; } = new();
    public long JunkTotal { get => _junkTotal; private set { Set(ref _junkTotal, value); OnPropertyChanged(nameof(JunkText)); } }
    public string JunkText => _junkScanned ? Fmt.Bytes(JunkTotal) : "—";
    public int StartupEnabled { get => _startupEnabled; private set => Set(ref _startupEnabled, value); }
    public int BackgroundApps { get => _backgroundApps; private set => Set(ref _backgroundApps, value); }

    public AsyncRelayCommand ScanJunkCommand { get; }
    public ICommand OpenPageCommand { get; }
    public ICommand KillCommand { get; }

    public SystemBoostViewModel()
    {
        ScanJunkCommand = new AsyncRelayCommand(ScanJunkAsync);
        OpenPageCommand = new RelayCommand(p => MainViewModel.Instance.Navigate(p?.ToString() ?? "Cleanup"));
        KillCommand = new RelayCommand(p =>
        {
            if (p is not ProcessEntry e) return;
            if (e.IsCritical) { Dialogs.Alert("Processo protegido", $"{e.Name} é um processo crítico do Windows e não pode ser encerrado."); return; }
            if (!Dialogs.Confirm($"Encerrar {e.DisplayName}?", $"{e.Count} processo(s) • {e.WorkingSetText} de RAM • CPU {e.CpuText}\n\nDados não salvos nesse programa podem ser perdidos.", "Encerrar", danger: true)) return;
            var (killed, errors) = ProcessService.Kill(e.Pids);
            if (errors.Count > 0) Notify.Warning("Encerramento parcial", string.Join("\n", errors.Take(3)));
            else Notify.Success("Processo encerrado", e.DisplayName);
            AppServices.History.AddOperation("Processo encerrado", e.DisplayName);
            _ = RefreshProcessesAsync();
        });
        _timer.Tick += async (_, _) => { if (MainViewModel.Instance?.CurrentPage == this && SelectedTab == 0) await RefreshProcessesAsync(); };
    }

    protected override async Task LoadAsync()
    {
        _timer.Start();
        await RefreshProcessesAsync();
        StartupEnabled = await Task.Run(() => AppServices.Startup.GetEntries().Count(e => e.Enabled));
        await ScanJunkAsync();
    }

    private async Task OnTabAsync()
    {
        try
        {
            switch (SelectedTab)
            {
                case 1: await DisksPanel.EnsureLoadedAsync(); break;
                case 3: ServicesPanel.OnlyRecommended = true; await ServicesPanel.EnsureLoadedAsync(); break;
                case 4: await ProgramsPanel.EnsureLoadedAsync(); break;
            }
        }
        catch (Exception ex) { Logger.Error("System Boost", "Falha ao carregar aba", ex); }
    }

    private async Task RefreshProcessesAsync()
    {
        var list = await Task.Run(() => ProcessService.Group(AppServices.Processes.GetProcesses()));
        Replace(TopCpu, list.OrderByDescending(p => p.CpuPercent).Take(8));
        Replace(TopRam, list.OrderByDescending(p => p.WorkingSet).Take(8));
        BackgroundApps = ProcessService.BackgroundUserApps(list).Count;
    }

    private async Task ScanJunkAsync()
    {
        var cats = Enum.GetValues<CleanupCategory>().ToList();
        var items = await AppServices.Cleanup.ScanAsync(cats);
        Junk.Clear();
        foreach (var g in items.GroupBy(i => i.Category).OrderByDescending(g => g.Sum(x => x.Size)))
            Junk.Add(new CategorySummary { Category = g.Key, Size = g.Sum(x => x.Size), Count = g.Count() });
        _junkScanned = true;
        JunkTotal = items.Sum(i => i.Size);
    }

    private static void Replace<T>(ObservableCollection<T> col, IEnumerable<T> items)
    {
        col.Clear();
        foreach (var i in items) col.Add(i);
    }
}
