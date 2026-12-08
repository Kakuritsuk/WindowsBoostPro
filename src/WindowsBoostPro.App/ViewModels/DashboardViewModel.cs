using System.Collections.ObjectModel;
using System.Windows.Input;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.ViewModels;

public sealed class DashboardViewModel : PageViewModel
{
    public override string Title => "Dashboard";
    public override string Subtitle => "Visão geral do desempenho e da saúde do seu computador em tempo real";

    private SystemSnapshot _s = new();
    private int _health = 100;
    private string _healthLabel = "Analisando...";
    private string _issuesText = "";
    private double[] _cpuHist = Array.Empty<double>(), _ramHist = Array.Empty<double>(), _downHist = Array.Empty<double>(), _upHist = Array.Empty<double>(), _gpuHist = Array.Empty<double>(), _diskHist = Array.Empty<double>();
    private string _lastSpeed = "Nenhum teste realizado";
    private string _securityText = "Verificando...";
    private bool _securityOk = true;
    private DateTime _lastDriveRefresh = DateTime.MinValue;

    public ObservableCollection<DriveDetails> Drives { get; } = new();

    public SystemSnapshot S { get => _s; private set { Set(ref _s, value); RaiseAll(); } }
    public int HealthScore { get => _health; private set => Set(ref _health, value); }
    public string HealthLabel { get => _healthLabel; private set => Set(ref _healthLabel, value); }
    public string IssuesText { get => _issuesText; private set => Set(ref _issuesText, value); }
    public double[] CpuHistory { get => _cpuHist; private set => Set(ref _cpuHist, value); }
    public double[] RamHistory { get => _ramHist; private set => Set(ref _ramHist, value); }
    public double[] DownHistory { get => _downHist; private set => Set(ref _downHist, value); }
    public double[] UpHistory { get => _upHist; private set => Set(ref _upHist, value); }
    public double[] GpuHistory { get => _gpuHist; private set => Set(ref _gpuHist, value); }
    public double[] DiskHistory { get => _diskHist; private set => Set(ref _diskHist, value); }
    public string LastSpeedText { get => _lastSpeed; set => Set(ref _lastSpeed, value); }
    public string SecurityText { get => _securityText; private set => Set(ref _securityText, value); }
    public bool SecurityOk { get => _securityOk; private set => Set(ref _securityOk, value); }

    public string CpuText => $"{S.CpuPercent:0}%";
    public string RamText => $"{S.RamPercent:0}%";
    public string RamDetail => $"{Fmt.Bytes(S.RamUsed)} de {Fmt.Bytes(S.RamTotal)}";
    public string DiskText => S.DiskActivityPercent is null ? "—" : $"{S.DiskActivityPercent:0}%";
    public double DiskValue => S.DiskActivityPercent ?? 0;
    public string DiskDetail => $"{Fmt.Bytes(S.SystemDriveFree)} livres no sistema";
    public string GpuText => S.GpuPercent is null ? "N/D" : $"{S.GpuPercent:0}%";
    public double GpuValue => S.GpuPercent ?? 0;
    public string TempText => S.TemperatureC is null ? "Indisponível" : $"{S.TemperatureC:0} °C";
    public string TempDetail => S.TemperatureC is null ? "O firmware não expõe sensores ao Windows" : S.TemperatureSource ?? "";
    public string DownText => Fmt.BitRate(S.NetDownBytesPerSec);
    public string UpText => Fmt.BitRate(S.NetUpBytesPerSec);
    public string UptimeText => Fmt.Duration(S.Uptime);
    public string ProcessText => $"{S.ProcessCount}";
    public string ThreadText => $"{S.ThreadCount} threads";
    public string WindowsText => AppServices.WindowsVersion.FriendlyName;
    public string OptimizationStatus => AppServices.History.Data.LastOptimization is { } d
        ? $"Última otimização: {d:dd/MM/yyyy HH:mm}"
        : "Ainda não otimizado — execute a primeira análise";
    public bool NeverOptimized => AppServices.History.Data.LastOptimization is null;

    public ICommand OptimizeNowCommand { get; }
    public ICommand GamerBoostCommand { get; }
    public ICommand SpeedTestCommand { get; }
    public ICommand OpenPageCommand { get; }

    public DashboardViewModel()
    {
        OptimizeNowCommand = new RelayCommand(() =>
        {
            MainViewModel.Instance.Navigate("Quick");
            MainViewModel.Instance.Page<QuickOptimizeViewModel>().StartScanCommand.Execute(null);
        });
        GamerBoostCommand = new RelayCommand(() => MainViewModel.Instance.Navigate("Gamer"));
        SpeedTestCommand = new RelayCommand(() =>
        {
            MainViewModel.Instance.Navigate("Internet");
            MainViewModel.Instance.Page<InternetViewModel>().RunSpeedTestCommand.Execute(null);
        });
        OpenPageCommand = new RelayCommand(p => MainViewModel.Instance.Navigate(p?.ToString() ?? "Dashboard"));
        AppServices.Hub.Sampled += OnSampled;
        AppServices.Hub.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MonitorHub.Security)) UpdateSecurity(); };
        AppServices.History.Changed += () => { OnPropertyChanged(nameof(OptimizationStatus)); OnPropertyChanged(nameof(NeverOptimized)); };
        var last = JsonStore.Load<SpeedTestHistory>("speedtest.json").Last;
        if (last is not null) LastSpeedText = $"↓ {last.DownloadMbps:0.0} Mbps  ↑ {last.UploadMbps:0.0} Mbps  •  {last.PingMs:0} ms";
    }

    protected override Task LoadAsync() => RefreshDrivesAsync();

    private async Task RefreshDrivesAsync()
    {
        _lastDriveRefresh = DateTime.Now;
        var drives = await Task.Run(() => AppServices.Disks.GetDrives());
        Drives.Clear();
        foreach (var d in drives) Drives.Add(d);
    }

    private void OnSampled(SystemSnapshot s)
    {
        var hub = AppServices.Hub;
        S = s;
        HealthScore = hub.Health.Score;
        HealthLabel = hub.Health.Label;
        IssuesText = hub.Health.Issues.Count == 0 ? "Nenhum problema crítico detectado." : string.Join(" • ", hub.Health.Issues);
        CpuHistory = hub.CpuHistory.ToArray();
        RamHistory = hub.RamHistory.ToArray();
        DownHistory = hub.DownHistory.ToArray();
        UpHistory = hub.UpHistory.ToArray();
        GpuHistory = hub.GpuHistory.ToArray();
        DiskHistory = hub.DiskHistory.ToArray();
        if ((DateTime.Now - _lastDriveRefresh).TotalSeconds > 30 && _lastDriveRefresh != DateTime.MinValue) _ = RefreshDrivesAsync();
    }

    private void UpdateSecurity()
    {
        var sec = AppServices.Hub.Security;
        if (sec is null) return;
        SecurityOk = sec.AntivirusActive && sec.FirewallActive;
        SecurityText = SecurityOk ? $"{sec.AntivirusName} e Firewall ativos" : "Proteção desativada — verifique em Privacidade";
    }

    private void RaiseAll()
    {
        foreach (var p in new[] { nameof(CpuText), nameof(RamText), nameof(RamDetail), nameof(DiskText), nameof(DiskValue), nameof(DiskDetail), nameof(GpuText), nameof(GpuValue),
                     nameof(TempText), nameof(TempDetail), nameof(DownText), nameof(UpText), nameof(UptimeText), nameof(ProcessText), nameof(ThreadText) })
            OnPropertyChanged(p);
    }
}

public sealed class SpeedTestHistory
{
    public SpeedTestResult? Last { get; set; }
    public List<SpeedTestResult> Results { get; set; } = new();
}
