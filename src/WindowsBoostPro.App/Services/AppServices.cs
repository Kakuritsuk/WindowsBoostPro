using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Views;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.Services;

/// <summary>Instâncias compartilhadas dos serviços do núcleo.</summary>
public static class AppServices
{
    public static SystemMonitorService Monitor { get; } = new();
    public static SystemInfoService SystemInfo { get; } = new();
    public static NetworkService Network { get; } = new();
    public static SpeedTestService SpeedTest { get; } = new();
    public static CleanupService Cleanup { get; } = new();
    public static StartupService Startup { get; } = new();
    public static WindowsServicesManager Services { get; } = new();
    public static ProcessService Processes { get; } = new();
    public static InstalledProgramsService Programs { get; } = new();
    public static DiskService Disks { get; } = new();
    public static IntegrityService Integrity { get; } = new();
    public static RestorePointService RestorePoints { get; } = new();
    public static PrivacySecurityService Privacy { get; } = new();
    public static GamerBoostService Gamer { get; } = new();
    public static ReportService Reports { get; } = new();
    public static UpdateService Updates { get; } = new();
    public static ChangeTracker Changes => ChangeTracker.Current;
    public static HistoryService History => HistoryService.Current;
    public static SettingsService Settings => SettingsService.Current;
    public static MonitorHub Hub { get; } = new();
    public static WindowsVersionInfo WindowsVersion { get; } = SystemInfo.GetWindowsVersion();

    /// <summary>Cria ponto de restauração antes de alterações relevantes, se habilitado nas configurações.</summary>
    public static async Task<bool> EnsureRestorePointAsync(string description)
    {
        if (!Settings.Settings.CreateRestorePoint) return true;
        Notify.Info("Ponto de restauração", "Criando ponto de restauração antes das alterações...");
        var (ok, msg) = await RestorePoints.CreateAsync("Windows Boost Pro: " + description);
        if (ok) { Notify.Success("Ponto de restauração criado", description); return true; }
        return Dialogs.Confirm("Ponto de restauração não criado",
            $"{msg}\n\nAs alterações continuam reversíveis pelo histórico do Windows Boost Pro (Relatórios › Alterações). Deseja continuar mesmo assim?",
            "Continuar sem ponto", danger: true);
    }
}

/// <summary>Amostragem contínua (1 s) das métricas do sistema, com histórico para gráficos.</summary>
public sealed class MonitorHub : ObservableObject
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _sampling;
    private SystemSnapshot _current = new();
    private SecurityOverview? _security;
    private HealthEvaluator.HealthResult _health = new(100, "Analisando...", Array.Empty<string>());
    private const int HistoryLength = 90;

    public Queue<double> CpuHistory { get; } = new();
    public Queue<double> RamHistory { get; } = new();
    public Queue<double> DownHistory { get; } = new();
    public Queue<double> UpHistory { get; } = new();
    public Queue<double> GpuHistory { get; } = new();
    public Queue<double> DiskHistory { get; } = new();
    public List<(DateTime t, double ram)> LongRamHistory { get; } = new();

    public SystemSnapshot Current { get => _current; private set => Set(ref _current, value); }
    public SecurityOverview? Security { get => _security; private set => Set(ref _security, value); }
    public HealthEvaluator.HealthResult Health { get => _health; private set => Set(ref _health, value); }

    public event Action<SystemSnapshot>? Sampled;

    public MonitorHub() => _timer.Tick += async (_, _) => await TickAsync();

    public void Start()
    {
        _timer.Start();
        _ = RefreshSecurityAsync();
    }

    public async Task RefreshSecurityAsync()
    {
        try { Security = await Task.Run(() => AppServices.Privacy.GetSecurityOverview()); }
        catch (Exception ex) { Logger.Warn("Monitor", "Segurança: " + ex.Message); }
    }

    private async Task TickAsync()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var snap = await Task.Run(() => AppServices.Monitor.Sample());
            Push(CpuHistory, snap.CpuPercent);
            Push(RamHistory, snap.RamPercent);
            Push(DownHistory, snap.NetDownBytesPerSec);
            Push(UpHistory, snap.NetUpBytesPerSec);
            Push(GpuHistory, snap.GpuPercent ?? 0);
            Push(DiskHistory, snap.DiskActivityPercent ?? 0);
            if (LongRamHistory.Count == 0 || (DateTime.Now - LongRamHistory[^1].t).TotalSeconds >= 10)
            {
                LongRamHistory.Add((DateTime.Now, snap.RamPercent));
                if (LongRamHistory.Count > 360) LongRamHistory.RemoveAt(0); // 1 hora
            }
            Current = snap;
            Health = HealthEvaluator.Evaluate(snap, Security);
            Sampled?.Invoke(snap);
        }
        catch (Exception ex) { Logger.Warn("Monitor", ex.Message); }
        finally { _sampling = false; }
    }

    private static void Push(Queue<double> q, double v)
    {
        q.Enqueue(v);
        while (q.Count > HistoryLength) q.Dequeue();
    }
}

public enum ToastKind { Info, Success, Warning, Error }

public sealed class ToastItem
{
    public string Title { get; init; } = "";
    public string Message { get; init; } = "";
    public ToastKind Kind { get; init; }
    public string Glyph => Kind switch { ToastKind.Success => "", ToastKind.Warning => "", ToastKind.Error => "", _ => "" };
}

/// <summary>Notificações visuais (toasts) no canto da janela.</summary>
public static class Notify
{
    public static ObservableCollection<ToastItem> Items { get; } = new();

    public static void Info(string title, string message) => Show(title, message, ToastKind.Info);
    public static void Success(string title, string message) => Show(title, message, ToastKind.Success);
    public static void Warning(string title, string message) => Show(title, message, ToastKind.Warning);
    public static void Error(string title, string message) => Show(title, message, ToastKind.Error);

    public static void Show(string title, string message, ToastKind kind)
    {
        var app = Application.Current;
        if (app is null) return;
        app.Dispatcher.BeginInvoke(() =>
        {
            if (!SettingsService.Current.Settings.Notifications && kind is ToastKind.Info or ToastKind.Success) return;
            var item = new ToastItem { Title = title, Message = message, Kind = kind };
            Items.Add(item);
            while (Items.Count > 4) Items.RemoveAt(0);
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(kind == ToastKind.Error ? 9 : 5) };
            t.Tick += (_, _) => { t.Stop(); Items.Remove(item); };
            t.Start();
        });
    }
}

/// <summary>Diálogos de confirmação no estilo do aplicativo.</summary>
public static class Dialogs
{
    public static bool Confirm(string title, string message, string confirmText = "Confirmar", bool danger = false, string cancelText = "Cancelar")
    {
        var dlg = new ConfirmDialog(title, message, confirmText, cancelText, danger) { Owner = Application.Current?.MainWindow };
        return dlg.ShowDialog() == true;
    }

    public static void Alert(string title, string message)
    {
        var dlg = new ConfirmDialog(title, message, "OK", null, false) { Owner = Application.Current?.MainWindow };
        dlg.ShowDialog();
    }
}

public static class ThemeService
{
    public static void Apply(string theme)
    {
        var dicts = Application.Current.Resources.MergedDictionaries;
        var existing = dicts.FirstOrDefault(d => d.Source?.OriginalString.Contains("Colors.") == true);
        var uri = new Uri($"Themes/Colors.{(theme == "Light" ? "Light" : "Dark")}.xaml", UriKind.Relative);
        var next = new ResourceDictionary { Source = uri };
        if (existing is not null) dicts[dicts.IndexOf(existing)] = next;
        else dicts.Insert(0, next);
    }
}
