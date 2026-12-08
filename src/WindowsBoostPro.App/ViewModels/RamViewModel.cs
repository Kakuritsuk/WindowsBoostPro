using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.ViewModels;

public sealed class RamViewModel : PageViewModel
{
    public override string Title => "RAM Boost";
    public override string Subtitle => "Limpe o cache de memória, encontre programas desnecessários em execução e libere RAM de verdade";

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private SystemSnapshot _s = new();
    private double[] _history = Array.Empty<double>();
    private double[] _longHistory = Array.Empty<double>();
    private int _leakSamples;
    private string _filter = "";

    public SystemSnapshot S { get => _s; private set { Set(ref _s, value); Raise(); } }
    public double[] History { get => _history; private set => Set(ref _history, value); }
    public double[] LongHistory { get => _longHistory; private set => Set(ref _longHistory, value); }
    public string UsedText => Fmt.Bytes(S.RamUsed);
    public string AvailableText => Fmt.Bytes(S.RamAvailable);
    public string TotalText => Fmt.Bytes(S.RamTotal);
    public string CacheText => Fmt.Bytes(S.SystemCache);
    public string CommitText => $"{Fmt.Bytes(S.CommitUsed)} / {Fmt.Bytes(S.CommitLimit)}";
    public double CommitPercent => S.CommitLimit == 0 ? 0 : 100.0 * S.CommitUsed / S.CommitLimit;
    public string LeakStatus => _leakSamples < 10 ? $"Coletando amostras ({_leakSamples}/10, uma a cada 5 s)..." : Leaks.Count == 0 ? "Nenhum crescimento contínuo de memória detectado." : $"{Leaks.Count} processo(s) com crescimento contínuo de memória.";
    public string Filter { get => _filter; set { Set(ref _filter, value); ApplyFilter(); } }

    private List<ProcessEntry> _all = new();
    public ObservableCollection<ProcessEntry> Processes { get; } = new();
    public ObservableCollection<ProcessEntry> BackgroundApps { get; } = new();
    public ObservableCollection<LeakSuspect> Leaks { get; } = new();
    public ObservableCollection<string> Suggestions { get; } = new();

    public ICommand KillSelectedCommand { get; }
    public ICommand KillOneCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand CleanCacheCommand { get; }
    public AsyncRelayCommand AnalyzeUselessCommand { get; }
    public AsyncRelayCommand CloseUselessCommand { get; }
    public AsyncRelayCommand DisableStartupCommand { get; }
    public AsyncRelayCommand FreeAllCommand { get; }
    public ICommand OpenPageCommand { get; }

    // ---- Cache de memória ----
    private MemoryLists _lists = new();
    private string _cleanResult = "";
    private bool _analyzing;
    private List<string>? _gameFolders;
    public MemoryLists Lists { get => _lists; private set { Set(ref _lists, value); OnPropertyChanged(nameof(StandbyText)); OnPropertyChanged(nameof(ModifiedText)); OnPropertyChanged(nameof(FreeText)); OnPropertyChanged(nameof(StandbyPercent)); } }
    public string StandbyText => Fmt.Bytes(Lists.Standby);
    public string ModifiedText => Fmt.Bytes(Lists.Modified);
    public string FreeText => Fmt.Bytes(Lists.Free);
    public double StandbyPercent => Lists.Total == 0 ? 0 : 100.0 * Lists.Standby / Lists.Total;
    public string CleanResult { get => _cleanResult; private set => Set(ref _cleanResult, value); }

    // ---- Programas inúteis ----
    public ObservableCollection<UselessApp> Useless { get; } = new();
    public bool IsAnalyzing { get => _analyzing; private set => Set(ref _analyzing, value); }
    public string UselessSummary => Useless.Count == 0
        ? (IsAnalyzing ? "Analisando..." : "Nenhum programa desnecessário encontrado em execução.")
        : $"{Useless.Count} programa(s) desnecessário(s) • {Fmt.Bytes(Useless.Sum(u => u.Process.WorkingSet))} de RAM • {Useless.Count(u => u.InStartup)} iniciam com o Windows";
    public string SelectedUselessText => $"{Useless.Count(u => u.IsSelected)} selecionado(s) • ~{Fmt.Bytes(Useless.Where(u => u.IsSelected).Sum(u => u.Process.WorkingSet))}";

    public RamViewModel()
    {
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        KillSelectedCommand = new RelayCommand(() => Kill(Processes.Concat(BackgroundApps).Where(p => p.IsSelected).DistinctBy(p => p.Name).ToList()));
        KillOneCommand = new RelayCommand(p => { if (p is ProcessEntry e) Kill(new List<ProcessEntry> { e }); });
        OpenPageCommand = new RelayCommand(p => MainViewModel.Instance.Navigate(p?.ToString() ?? "Startup"));
        CleanCacheCommand = new AsyncRelayCommand(CleanCacheAsync);
        AnalyzeUselessCommand = new AsyncRelayCommand(AnalyzeUselessAsync);
        CloseUselessCommand = new AsyncRelayCommand(CloseUselessAsync, () => Useless.Any(u => u.IsSelected));
        DisableStartupCommand = new AsyncRelayCommand(async p =>
        {
            if (p is not UselessApp u || u.Startup is null) return;
            if (!Dialogs.Confirm($"Tirar '{u.Startup.Name}' da inicialização?", "O programa continua instalado e abre normalmente quando você quiser; só deixa de iniciar sozinho com o Windows. Reversível em Inicialização.", "Desativar")) return;
            if (await AppServices.Startup.SetEnabledAsync(u.Startup, false))
            {
                AppServices.History.AddOperation("Removido da inicialização", u.Startup.Name);
                Notify.Success("Inicialização", $"{u.Startup.Name} não vai mais iniciar com o Windows.");
            }
            else Notify.Error("Falha", "Não foi possível alterar a inicialização.");
            await AnalyzeUselessAsync();
        });
        FreeAllCommand = new AsyncRelayCommand(async () =>
        {
            if (Useless.Any(u => u.IsSelected)) await CloseUselessAsync();
            await CleanCacheAsync();
        });
        _timer.Tick += async (_, _) => { if (MainViewModel.Instance?.CurrentPage == this) await RefreshAsync(); };
        AppServices.Hub.Sampled += s =>
        {
            if (MainViewModel.Instance?.CurrentPage != this) return;
            S = s;
            History = AppServices.Hub.RamHistory.ToArray();
            LongHistory = AppServices.Hub.LongRamHistory.Select(x => x.ram).ToArray();
        };
    }

    protected override async Task LoadAsync()
    {
        S = AppServices.Hub.Current;
        _timer.Start();
        await RefreshAsync();
        await AnalyzeUselessAsync();
    }

    private async Task CleanCacheAsync()
    {
        CleanResult = "Limpando cache de memória...";
        var r = await MemoryOptimizer.CleanAsync();
        CleanResult = r.Message;
        Lists = await Task.Run(MemoryOptimizer.Read);
        AppServices.History.AddOperation("Limpeza do cache de memória", r.Message, 0, r.Ok);
        if (r.Ok) Notify.Success("Memória liberada", $"Livre agora: {Fmt.Bytes(Lists.Free)} • Disponível: {Fmt.Bytes(r.AvailableAfter)}");
        else Notify.Warning("Limpeza de memória", r.Message);
    }

    private async Task AnalyzeUselessAsync()
    {
        IsAnalyzing = true;
        OnPropertyChanged(nameof(UselessSummary));
        try
        {
            _gameFolders ??= await Task.Run(() => AppServices.Gamer.DetectGames().Select(g => g.InstallPath).ToList());
            var grouped = await Task.Run(() => ProcessService.Group(AppServices.Processes.GetProcesses()));
            var startup = await Task.Run(() => AppServices.Startup.GetEntries());
            var found = await Task.Run(() => UselessProcessDetector.Analyze(grouped, startup, _gameFolders));
            Useless.Clear();
            foreach (var u in found)
            {
                u.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(UselessApp.IsSelected)) { OnPropertyChanged(nameof(SelectedUselessText)); CommandManager.InvalidateRequerySuggested(); } };
                Useless.Add(u);
            }
        }
        finally
        {
            IsAnalyzing = false;
            OnPropertyChanged(nameof(UselessSummary));
            OnPropertyChanged(nameof(SelectedUselessText));
        }
    }

    private async Task CloseUselessAsync()
    {
        var sel = Useless.Where(u => u.IsSelected).ToList();
        if (sel.Count == 0) return;
        var total = sel.Sum(u => u.Process.WorkingSet);
        if (!Dialogs.Confirm("Fechar programas desnecessários?",
                $"{string.Join("\n", sel.Select(u => $"• {u.Name} — {u.CategoryText} ({u.MemoryText})"))}\n\nMemória estimada a liberar: {Fmt.Bytes(total)}.\nOs programas recebem um pedido para fechar normalmente antes de serem encerrados. Dados não salvos podem ser perdidos.",
                "Fechar selecionados", danger: true)) return;
        var errors = new List<string>();
        int closed = 0;
        foreach (var u in sel)
        {
            var (k, e) = ProcessService.Kill(u.Process.Pids);
            if (k > 0) closed++;
            errors.AddRange(e);
        }
        AppServices.History.AddOperation("Programas desnecessários fechados", $"{closed} programa(s), ~{Fmt.Bytes(total)}", 0, errors.Count == 0);
        if (errors.Count == 0) Notify.Success("Programas fechados", $"{closed} programa(s) • ~{Fmt.Bytes(total)} de RAM liberados.");
        else Notify.Warning("Fechamento parcial", string.Join("\n", errors.Take(3)));
        var startupOnes = sel.Where(u => u.InStartup).Select(u => u.Startup!.Name).ToList();
        if (startupOnes.Count > 0)
            Notify.Info("Eles voltam ao reiniciar", $"{string.Join(", ", startupOnes)} iniciam com o Windows. Use 'Tirar da inicialização' para evitar.");
        await Task.Delay(1000);
        await AnalyzeUselessAsync();
        await RefreshAsync();
    }

    protected override Task RefreshOnReturnAsync() => RefreshAsync();

    private async Task RefreshAsync()
    {
        Lists = await Task.Run(MemoryOptimizer.Read);
        var raw = await Task.Run(() => AppServices.Processes.GetProcesses());
        var (leaks, samples) = AppServices.Processes.TrackLeaks(raw);
        _leakSamples = samples;
        var selected = Processes.Concat(BackgroundApps).Where(p => p.IsSelected).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var grouped = ProcessService.Group(raw).OrderByDescending(p => p.WorkingSet).ToList();
        foreach (var g in grouped) g.IsSelected = selected.Contains(g.Name);
        _all = grouped;
        ApplyFilter();

        BackgroundApps.Clear();
        foreach (var b in ProcessService.BackgroundUserApps(grouped).Take(15)) BackgroundApps.Add(b);
        Leaks.Clear();
        foreach (var l in leaks.Where(l => !ProcessService.Critical.Contains(l.Name))) Leaks.Add(l);
        OnPropertyChanged(nameof(LeakStatus));
        BuildSuggestions(grouped);
    }

    private void ApplyFilter()
    {
        Processes.Clear();
        foreach (var p in _all.Where(p => string.IsNullOrWhiteSpace(Filter) || p.DisplayName.Contains(Filter, StringComparison.OrdinalIgnoreCase)).Take(60))
            Processes.Add(p);
    }

    private void BuildSuggestions(List<ProcessEntry> grouped)
    {
        Suggestions.Clear();
        var s = S;
        if (s.RamPercent > 85) Suggestions.Add($"A memória está em {s.RamPercent:0}%. Feche programas que não está usando — os maiores consumidores estão no topo da lista.");
        foreach (var browser in grouped.Where(p => p.Name is "chrome" or "msedge" or "firefox" or "brave" or "opera").Where(p => p.WorkingSet > 1.5 * 1024 * 1024 * 1024))
            Suggestions.Add($"{browser.DisplayName} usa {browser.WorkingSetText} em {browser.Count} processos. Feche abas não usadas ou ative a 'economia de memória' do navegador.");
        if (s.CommitLimit > 0 && (double)s.CommitUsed / s.CommitLimit > 0.9)
            Suggestions.Add("A memória comprometida está acima de 90% do limite. Deixe o arquivo de paginação gerenciado pelo sistema para evitar erros de 'memória insuficiente'.");
        if (BackgroundApps.Count > 5)
            Suggestions.Add($"{BackgroundApps.Count} aplicativos rodam em segundo plano. Desative os desnecessários na Inicialização para que não abram sozinhos.");
        if (Leaks.Count > 0)
            Suggestions.Add($"{Leaks[0].Name} aumenta de memória continuamente ({Leaks[0].MbPerMinute:0.0} MB/min). Reiniciar esse programa costuma resolver; se persistir, atualize-o.");
        if (s.RamTotal > 0 && s.RamTotal < 8UL * 1024 * 1024 * 1024 && s.RamPercent > 75)
            Suggestions.Add($"Este PC tem {TotalText} de RAM. Para uso atual (navegador + apps), 16 GB oferecem folga significativa.");
        if (Suggestions.Count == 0) Suggestions.Add("O uso de memória está saudável. O Windows usa RAM livre como cache para acelerar o sistema — isso é normal e desejável.");
    }

    private void Kill(List<ProcessEntry> items)
    {
        items = items.Where(i => !i.IsCritical).ToList();
        if (items.Count == 0) { Notify.Info("Nada selecionado", "Marque os aplicativos que deseja encerrar."); return; }
        var total = items.Sum(i => i.WorkingSet);
        if (!Dialogs.Confirm("Encerrar aplicativos selecionados?",
                $"{string.Join("\n", items.Select(i => $"• {i.DisplayName} ({i.WorkingSetText})"))}\n\nMemória estimada a liberar: {Fmt.Bytes(total)}.\nDados não salvos nesses programas podem ser perdidos. Os programas tentam fechar normalmente antes de serem forçados.",
                "Encerrar", danger: true)) return;
        int killed = 0;
        var errors = new List<string>();
        foreach (var i in items)
        {
            var (k, e) = ProcessService.Kill(i.Pids);
            killed += k;
            errors.AddRange(e);
        }
        AppServices.History.AddOperation("Encerramento de aplicativos (RAM)", $"{items.Count} app(s), ~{Fmt.Bytes(total)} liberados", 0, errors.Count == 0);
        if (errors.Count == 0) Notify.Success("Aplicativos encerrados", $"~{Fmt.Bytes(total)} de RAM liberados.");
        else Notify.Warning("Encerramento parcial", string.Join("\n", errors.Take(3)));
        _ = RefreshAsync();
    }

    private void Raise()
    {
        foreach (var p in new[] { nameof(UsedText), nameof(AvailableText), nameof(TotalText), nameof(CacheText), nameof(CommitText), nameof(CommitPercent) })
            OnPropertyChanged(p);
    }
}
