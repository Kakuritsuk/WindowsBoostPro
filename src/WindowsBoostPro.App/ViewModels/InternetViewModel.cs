using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.ViewModels;

public sealed class InternetViewModel : PageViewModel
{
    public override string Title => "Internet Boost";
    public override string Subtitle => "Diagnóstico e estabilidade da conexão. Não aumenta a velocidade contratada — corrige configuração, DNS e problemas de rede.";

    private readonly ConnectionMonitor _connections = new();
    private readonly DispatcherTimer _trafficTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private CancellationTokenSource? _cts;

    // Velocidade
    private bool _isTesting;
    private string _phase = "Pronto para testar";
    private double _liveMbps, _testPercent;
    private SpeedTestResult? _result;
    public bool IsTesting { get => _isTesting; private set => Set(ref _isTesting, value); }
    public string Phase { get => _phase; private set => Set(ref _phase, value); }
    public double LiveMbps { get => _liveMbps; private set { Set(ref _liveMbps, value); OnPropertyChanged(nameof(LiveGauge)); } }
    public double LiveGauge => Math.Min(100, LiveMbps <= 0 ? 0 : Math.Log10(LiveMbps + 1) / 3 * 100); // escala log até 1 Gbps
    public double TestPercent { get => _testPercent; private set => Set(ref _testPercent, value); }
    public SpeedTestResult? Result { get => _result; private set => Set(ref _result, value); }
    public ObservableCollection<SpeedTestResult> SpeedHistory { get; } = new();

    // Perda de pacotes
    private string _pingTarget = "1.1.1.1";
    private PingStats? _pingStats;
    public string[] PingTargets { get; } = { "1.1.1.1", "8.8.8.8", "Gateway (roteador)" };
    public string PingTarget { get => _pingTarget; set => Set(ref _pingTarget, value); }
    public PingStats? PingResult { get => _pingStats; private set => Set(ref _pingStats, value); }
    public ConsoleLog PingLog { get; } = new();

    // Diagnóstico
    public ObservableCollection<DiagnosticItem> Diagnostics { get; } = new();
    private TcpSettings? _tcp;
    public TcpSettings? Tcp { get => _tcp; private set => Set(ref _tcp, value); }
    public ConsoleLog NetLog { get; } = new();

    // DNS / adaptadores
    public ObservableCollection<AdapterInfo> Adapters { get; } = new();
    private AdapterInfo? _adapter;
    public AdapterInfo? SelectedAdapter { get => _adapter; set => Set(ref _adapter, value); }
    public DnsProfile[] Profiles => DnsProfile.All;
    public ObservableCollection<DnsBenchmarkResult> DnsBench { get; } = new();

    // Tráfego
    private int _tab;
    private double[] _down = Array.Empty<double>(), _up = Array.Empty<double>();
    private string _downText = "", _upText = "";
    public int SelectedTab { get => _tab; set => Set(ref _tab, value); }
    public ObservableCollection<ProcessNetUsage> ProcessUsage { get; } = new();
    public double[] DownHistory { get => _down; private set => Set(ref _down, value); }
    public double[] UpHistory { get => _up; private set => Set(ref _up, value); }
    public string DownText { get => _downText; private set => Set(ref _downText, value); }
    public string UpText { get => _upText; private set => Set(ref _upText, value); }
    public string BandwidthNote => AdminHelper.IsAdmin
        ? "Banda por processo medida via estatísticas TCP estendidas do Windows (conexões IPv4)."
        : "Execute como administrador para medir a banda real por processo. Sem admin, mostramos as conexões ativas por processo.";

    public AsyncRelayCommand RunSpeedTestCommand { get; }
    public ICommand CancelCommand { get; }
    public AsyncRelayCommand RunPingCommand { get; }
    public AsyncRelayCommand DiagnoseCommand { get; }
    public AsyncRelayCommand ApplyTcpCommand { get; }
    public AsyncRelayCommand ResetWinsockCommand { get; }
    public AsyncRelayCommand FlushDnsCommand { get; }
    public AsyncRelayCommand RenewIpCommand { get; }
    public AsyncRelayCommand ApplyDnsCommand { get; }
    public AsyncRelayCommand BenchmarkDnsCommand { get; }
    public AsyncRelayCommand RestartAdapterCommand { get; }
    public AsyncRelayCommand RefreshAdaptersCommand { get; }

    public InternetViewModel()
    {
        RunSpeedTestCommand = new AsyncRelayCommand(SpeedTestAsync, () => !IsTesting);
        CancelCommand = new RelayCommand(() => _cts?.Cancel());
        RunPingCommand = new AsyncRelayCommand(PingAsync);
        DiagnoseCommand = new AsyncRelayCommand(DiagnoseAsync);
        ApplyTcpCommand = new AsyncRelayCommand(ApplyTcpAsync);
        ResetWinsockCommand = new AsyncRelayCommand(ResetWinsockAsync);
        FlushDnsCommand = new AsyncRelayCommand(async () =>
        {
            var r = await AppServices.Network.FlushDnsAsync();
            NetLog.Append(r.Output.Trim());
            AppServices.History.AddOperation("Limpeza do cache DNS", r.Success ? "Concluída" : r.Output.Trim(), 0, r.Success);
            if (r.Success) Notify.Success("Cache DNS limpo", "As respostas DNS antigas foram descartadas.");
            else Notify.Error("Falha ao limpar DNS", r.Output.Trim());
        });
        RenewIpCommand = new AsyncRelayCommand(RenewIpAsync);
        ApplyDnsCommand = new AsyncRelayCommand(ApplyDnsAsync);
        BenchmarkDnsCommand = new AsyncRelayCommand(BenchmarkAsync);
        RestartAdapterCommand = new AsyncRelayCommand(RestartAdapterAsync, () => SelectedAdapter is not null);
        RefreshAdaptersCommand = new AsyncRelayCommand(LoadAdaptersAsync);

        var hist = JsonStore.Load<SpeedTestHistory>("speedtest.json");
        Result = hist.Last;
        foreach (var r in hist.Results.OrderByDescending(r => r.Time).Take(10)) SpeedHistory.Add(r);

        _trafficTimer.Tick += async (_, _) => await TrafficTickAsync();
        AppServices.Hub.Sampled += s =>
        {
            if (MainViewModel.Instance?.CurrentPage != this) return;
            DownHistory = AppServices.Hub.DownHistory.ToArray();
            UpHistory = AppServices.Hub.UpHistory.ToArray();
            DownText = Fmt.BitRate(s.NetDownBytesPerSec);
            UpText = Fmt.BitRate(s.NetUpBytesPerSec);
        };
    }

    protected override async Task LoadAsync()
    {
        await LoadAdaptersAsync();
        Tcp = await AppServices.Network.GetTcpSettingsAsync();
        _trafficTimer.Start();
    }

    protected override Task RefreshOnReturnAsync() => LoadAdaptersAsync();

    private async Task LoadAdaptersAsync()
    {
        // VPNs e adaptadores virtuais (Radmin, Hamachi...) só aparecem com a opção ligada nas Configurações.
        var list = await Task.Run(() => AppServices.Network.GetAdapters().Where(a => !a.IsVirtual || NetworkService.VirtualDnsAllowed).ToList());
        var prevId = SelectedAdapter?.Id;
        Adapters.Clear();
        foreach (var a in list) Adapters.Add(a);
        SelectedAdapter = Adapters.FirstOrDefault(a => a.Id == prevId) ?? Adapters.FirstOrDefault(a => a.IsUp && !a.IsVirtual && a.Gateway.Length > 0) ?? Adapters.FirstOrDefault();
    }

    private async Task TrafficTickAsync()
    {
        if (MainViewModel.Instance?.CurrentPage != this || SelectedTab != 4) return;
        var usage = await Task.Run(() => _connections.Sample());
        ProcessUsage.Clear();
        foreach (var u in usage.Take(40)) ProcessUsage.Add(u);
    }

    private async Task SpeedTestAsync()
    {
        IsTesting = true;
        _cts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<SpeedTestProgress>(p => { Phase = p.Phase; LiveMbps = p.CurrentMbps; TestPercent = p.Percent; });
            var r = await Task.Run(() => AppServices.SpeedTest.RunAsync(progress, _cts.Token));
            Result = r;
            Phase = "Teste concluído";
            LiveMbps = r.DownloadMbps;
            SpeedHistory.Insert(0, r);
            var hist = JsonStore.Load<SpeedTestHistory>("speedtest.json");
            hist.Last = r;
            hist.Results.Add(r);
            if (hist.Results.Count > 50) hist.Results.RemoveAt(0);
            JsonStore.Save("speedtest.json", hist);
            MainViewModel.Instance.Page<DashboardViewModel>().LastSpeedText = $"↓ {r.DownloadMbps:0.0} Mbps  ↑ {r.UploadMbps:0.0} Mbps  •  {r.PingMs:0} ms";
            AppServices.History.AddOperation("Teste de velocidade", $"↓ {r.DownloadMbps:0.0} Mbps, ↑ {r.UploadMbps:0.0} Mbps, ping {r.PingMs:0} ms");
            Notify.Success("Teste de velocidade concluído", $"Download {r.DownloadMbps:0.0} Mbps • Upload {r.UploadMbps:0.0} Mbps • Ping {r.PingMs:0} ms");
        }
        catch (OperationCanceledException) { Phase = "Teste cancelado"; }
        catch (Exception ex)
        {
            Phase = "Falha no teste";
            Notify.Error("Teste de velocidade", "Não foi possível concluir: " + ex.Message);
        }
        finally
        {
            IsTesting = false;
            _cts = null;
        }
    }

    private async Task PingAsync()
    {
        PingLog.Clear();
        var target = PingTarget;
        if (target.StartsWith("Gateway"))
        {
            target = AppServices.Network.GetPrimaryAdapter()?.Gateway ?? "";
            if (string.IsNullOrEmpty(target)) { Notify.Warning("Gateway não encontrado", "Nenhum adaptador conectado com gateway."); return; }
        }
        PingResult = await AppServices.Network.PingAsync(target, 50, 150, PingLog.Progress);
        var r = PingResult;
        PingLog.Append($"— {r.Received}/{r.Sent} respostas • perda {r.LossPercent:0.#}% • média {r.Avg:0} ms • jitter {r.Jitter:0.0} ms");
    }

    private async Task DiagnoseAsync()
    {
        Diagnostics.Clear();
        NetLog.Clear();
        await Busy("Diagnosticando a conexão...", async () =>
        {
            var items = await AppServices.Network.DiagnoseAsync(NetLog.Progress);
            foreach (var i in items) Diagnostics.Add(i);
            Tcp = await AppServices.Network.GetTcpSettingsAsync();
        });
        var problems = Diagnostics.Count(d => d.Status is DiagStatus.Fail or DiagStatus.Warning);
        AppServices.History.AddOperation("Diagnóstico de rede", problems == 0 ? "Nenhum problema encontrado" : $"{problems} problema(s) identificado(s)");
        if (problems == 0) Notify.Success("Diagnóstico concluído", "Nenhum problema de conexão encontrado.");
        else Notify.Warning("Diagnóstico concluído", $"{problems} ponto(s) de atenção encontrado(s).");
    }

    private async Task ApplyTcpAsync()
    {
        var t = Tcp ?? await AppServices.Network.GetTcpSettingsAsync();
        if (t.AutoTuningOk && t.RssOk)
        {
            Dialogs.Alert("Nenhum ajuste necessário", "Os parâmetros TCP já estão nos valores recomendados pela Microsoft (auto-tuning 'Normal' e RSS ativado).\n\nO Windows Boost Pro não aplica ajustes de rede sem justificativa técnica.");
            return;
        }
        if (!Dialogs.Confirm("Restaurar parâmetros TCP recomendados",
                $"Valores atuais: auto-tuning '{t.AutoTuning}', RSS '{t.Rss}'.\n\nSerão restaurados os padrões da Microsoft, que evitam limitar a janela de recepção TCP e distribuem o processamento de rede entre os núcleos. Requer administrador e é reversível.",
                "Aplicar")) return;
        var msg = await AppServices.Network.ApplyRecommendedTcpAsync(NetLog.Progress);
        NetLog.Append(msg);
        Tcp = await AppServices.Network.GetTcpSettingsAsync();
        AppServices.History.AddOperation("Parâmetros TCP", msg);
        Notify.Success("Parâmetros TCP", msg);
    }

    private async Task ResetWinsockAsync()
    {
        if (!Dialogs.Confirm("Redefinir Winsock?",
                "Restaura o catálogo Winsock ao padrão do Windows. Use somente se houver falhas de conexão persistentes (ex.: após remover VPNs/antivírus).\n\n• Programas que instalaram provedores de rede (algumas VPNs) podem precisar ser reinstalados.\n• É necessário REINICIAR o computador.\n• Esta ação não pode ser desfeita automaticamente.",
                "Redefinir Winsock", danger: true)) return;
        var r = await AppServices.Network.ResetWinsockAsync(NetLog.Progress);
        AppServices.History.AddOperation("Redefinição do Winsock", r.Success ? "Concluída — reinicie o PC" : r.Output.Trim(), 0, r.Success);
        if (r.Success) Notify.Warning("Winsock redefinido", "Reinicie o computador para concluir.");
        else Notify.Error("Falha ao redefinir Winsock", r.Output.Trim());
    }

    private async Task RenewIpAsync()
    {
        if (!Dialogs.Confirm("Renovar endereço IP?", "A conexão será interrompida por alguns segundos enquanto o IP é liberado e solicitado novamente ao roteador (DHCP). Downloads e chamadas em andamento podem cair.", "Renovar IP"))
            return;
        var r = await AppServices.Network.RenewIpAsync(NetLog.Progress);
        AppServices.History.AddOperation("Renovação do IP", r.Success ? "Concluída" : r.Output.Trim(), 0, r.Success);
        if (r.Success) Notify.Success("IP renovado", "Novo endereço obtido do roteador.");
        else Notify.Error("Falha ao renovar IP", r.Output.Trim());
        await LoadAdaptersAsync();
    }

    private async Task ApplyDnsAsync(object? param)
    {
        if (param is not DnsProfile profile || SelectedAdapter is null) return;
        var a = SelectedAdapter;
        if (profile != DnsProfile.Automatic && ((a.IsVirtual && !NetworkService.VirtualDnsAllowed) || a.Gateway.Length == 0))
        {
            Dialogs.Alert("Adaptador inadequado",
                a.IsVirtual
                    ? $"'{a.Name}' é um adaptador virtual/VPN. Colocar DNS público nele deixa toda a resolução de nomes lenta (jogos e launchers podem nem abrir).\n\nSelecione o adaptador Ethernet ou Wi-Fi que você usa para acessar a internet."
                    : $"'{a.Name}' não tem gateway, então não é a sua conexão com a internet.\n\nSelecione o adaptador Ethernet ou Wi-Fi que tem gateway.");
            return;
        }
        if (profile != DnsProfile.Automatic && a.IsVirtual && !Dialogs.Confirm("Adaptador virtual/VPN",
                $"'{a.Name}' é um adaptador virtual/VPN. DNS fixo nele pode deixar jogos e launchers sem conexão. Continuar mesmo assim?", "Continuar", danger: true)) return;
        var newServers = profile.Servers.Where(s => a.HasIPv6Gateway || !s.Contains(':')).ToArray();
        if (!Dialogs.Confirm($"Usar DNS {profile.Name}?",
                $"Adaptador: {a.Name}\nDNS atual: {a.DnsServers} ({a.DnsMode})\nNovo: {(newServers.Length == 0 ? "automático (DHCP)" : string.Join(", ", newServers))}{(newServers.Length < profile.Servers.Length ? "\n(servidores IPv6 omitidos: este adaptador não tem conectividade IPv6)" : "")}\n\n{profile.Description}\n\nRequer administrador. A configuração anterior fica salva e pode ser restaurada em Relatórios › Alterações.",
                "Aplicar DNS")) return;
        var r = await AppServices.Network.SetDnsAsync(a, profile);
        if (r.Success)
        {
            AppServices.History.AddOperation($"DNS → {profile.Name}", $"Adaptador {a.Name}");
            Notify.Success("DNS alterado", $"{a.Name} agora usa {profile.Name}.");
        }
        else if (!r.Cancelled) Notify.Error("Falha ao alterar DNS", r.Output.Trim());
        await LoadAdaptersAsync();
    }

    private async Task BenchmarkAsync()
    {
        DnsBench.Clear();
        await Busy("Medindo tempo de resposta dos servidores DNS...", async () =>
        {
            var res = await AppServices.Network.BenchmarkDnsAsync(NetLog.Progress);
            foreach (var r in res.OrderBy(r => r.AvgMs ?? double.MaxValue)) DnsBench.Add(r);
        });
    }

    private async Task RestartAdapterAsync()
    {
        if (SelectedAdapter is null) return;
        if (!Dialogs.Confirm("Reiniciar adaptador de rede?", $"O adaptador '{SelectedAdapter.Name}' será desativado e reativado. A conexão cairá por alguns segundos.", "Reiniciar adaptador"))
            return;
        var r = await AppServices.Network.RestartAdapterAsync(SelectedAdapter, NetLog.Progress);
        AppServices.History.AddOperation("Reinício do adaptador", SelectedAdapter.Name + (r.Success ? "" : ": " + r.Output.Trim()), 0, r.Success);
        if (r.Success) Notify.Success("Adaptador reiniciado", SelectedAdapter.Name);
        else if (!r.Cancelled) Notify.Error("Falha ao reiniciar adaptador", r.Output.Trim());
        await Task.Delay(3000);
        await LoadAdaptersAsync();
    }
}
