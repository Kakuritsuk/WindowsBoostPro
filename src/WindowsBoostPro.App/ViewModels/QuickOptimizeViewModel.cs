using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.ViewModels;

public static class SnapshotHelper
{
    public static async Task<StateSnapshot> CaptureAsync(string label)
    {
        var s = AppServices.Hub.Current;
        if (s.RamTotal == 0) s = await Task.Run(() => AppServices.Monitor.Sample());
        var startup = await Task.Run(() => AppServices.Startup.GetEntries().Count(e => e.Enabled));
        var boot = AdminHelper.IsAdmin ? await Task.Run(() => AppServices.SystemInfo.GetBootInfo()) : null;
        var dns = await Task.Run(() => AppServices.Network.GetPrimaryAdapter());
        return AppServices.Reports.Capture(label, s, startup, boot?.LastBootMs, dns is null ? "—" : $"{dns.DnsProfileName} ({dns.DnsServers})", AppServices.Hub.Health.Score);
    }
}

public sealed class QuickOptimizeViewModel : PageViewModel
{
    public override string Title => "Otimização rápida";
    public override string Subtitle => "Varredura completa com recomendações classificadas por nível de segurança — você escolhe o que aplicar";

    private readonly OptimizationScanner _scanner = new();
    private bool _isScanning, _isApplying, _hasResults, _done;
    private double _progress;
    private string _step = "";
    private string _summary = "";
    private CancellationTokenSource? _cts;

    public ObservableCollection<Recommendation> Recommendations { get; } = new();
    public ICollectionView GroupedView { get; }
    public ConsoleLog Log { get; } = new();

    public bool IsScanning { get => _isScanning; private set { Set(ref _isScanning, value); OnPropertyChanged(nameof(IsIdle)); OnPropertyChanged(nameof(IsWorking)); } }
    public bool IsApplying { get => _isApplying; private set { Set(ref _isApplying, value); OnPropertyChanged(nameof(IsIdle)); OnPropertyChanged(nameof(IsWorking)); } }
    public bool IsWorking => IsScanning || IsApplying;
    public bool HasResults { get => _hasResults; private set { Set(ref _hasResults, value); OnPropertyChanged(nameof(IsIdle)); } }
    public bool IsDone { get => _done; private set => Set(ref _done, value); }
    public bool IsIdle => !IsScanning && !IsApplying && !HasResults;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }
    public string Step { get => _step; private set => Set(ref _step, value); }
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    public int SafeCount => Recommendations.Count(r => r.Safety == SafetyLevel.Seguro);
    public int ModerateCount => Recommendations.Count(r => r.Safety == SafetyLevel.Moderado);
    public int AdvancedCount => Recommendations.Count(r => r.Safety == SafetyLevel.Avancado);
    public int InfoCount => Recommendations.Count(r => r.Safety == SafetyLevel.Informativo);
    public int SelectedCount => Recommendations.Count(r => r.IsSelected);

    public AsyncRelayCommand StartScanCommand { get; }
    public AsyncRelayCommand ApplyCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand SelectSafeCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand SelectNoneCommand { get; }
    public ICommand OpenPageCommand { get; }

    public QuickOptimizeViewModel()
    {
        GroupedView = CollectionViewSource.GetDefaultView(Recommendations);
        GroupedView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Recommendation.SafetyText)));
        StartScanCommand = new AsyncRelayCommand(ScanAsync, () => !IsScanning && !IsApplying);
        ApplyCommand = new AsyncRelayCommand(ApplyAsync, () => SelectedCount > 0 && !IsApplying && !IsScanning);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => _cts is not null);
        SelectSafeCommand = new RelayCommand(() => { foreach (var r in Recommendations) r.IsSelected = r.Safety == SafetyLevel.Seguro; });
        SelectAllCommand = new RelayCommand(() => { foreach (var r in Recommendations) r.IsSelected = r.Safety != SafetyLevel.Avancado; });
        SelectNoneCommand = new RelayCommand(() => { foreach (var r in Recommendations) r.IsSelected = false; });
        OpenPageCommand = new RelayCommand(p => { if (p is string key) MainViewModel.Instance.Navigate(key); });
    }

    private async Task ScanAsync()
    {
        IsScanning = true; IsDone = false; HasResults = false;
        Recommendations.Clear();
        Log.Clear();
        _cts = new CancellationTokenSource();
        try
        {
            Step = "Capturando estado atual do sistema...";
            Progress = 2;
            var before = await SnapshotHelper.CaptureAsync("Antes da otimização");
            AppServices.History.AddSnapshot(before);
            var progress = new Progress<(string step, double percent)>(p => { Step = p.step; Progress = p.percent; Log.Append(p.step); });
            var recs = await Task.Run(() => _scanner.ScanAsync(AppServices.Hub.Current, progress, _cts.Token));
            foreach (var r in recs)
            {
                r.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Recommendation.IsSelected)) RaiseCounts(); };
                Recommendations.Add(r);
            }
            HasResults = true;
            RaiseCounts();
            Summary = recs.Count == 0
                ? "Seu sistema já está bem otimizado. Nenhuma recomendação encontrada."
                : $"{recs.Count(r => r.IsActionable)} otimizações disponíveis e {InfoCount} observações. Itens seguros já vêm marcados.";
            Notify.Success("Análise concluída", Summary);
        }
        finally
        {
            IsScanning = false;
            _cts = null;
        }
    }

    private async Task ApplyAsync()
    {
        var selected = Recommendations.Where(r => r.IsSelected && r.IsActionable).ToList();
        if (selected.Count == 0) return;

        var list = string.Join("\n", selected.Select(r => $"• [{r.SafetyText}] {r.Title}"));
        var adminNote = selected.Any(r => r.RequiresAdmin) && !AdminHelper.IsAdmin
            ? "\n\nAlguns itens exigem administrador: o Windows pedirá confirmação (UAC) para cada um. Dica: use 'Executar como administrador' na barra lateral."
            : "";
        if (!Dialogs.Confirm("Aplicar otimizações selecionadas?", $"As seguintes alterações serão aplicadas:\n\n{list}{adminNote}\n\nTodas as alterações de configuração são registradas e podem ser desfeitas em Relatórios.", $"Aplicar {selected.Count} itens"))
            return;

        if (selected.Any(r => r.ModifiesSystem) && !await AppServices.EnsureRestorePointAsync("Otimização rápida")) return;

        IsApplying = true;
        _cts = new CancellationTokenSource();
        long freed = 0;
        int ok = 0, fail = 0;
        try
        {
            for (int i = 0; i < selected.Count; i++)
            {
                var r = selected[i];
                if (_cts.IsCancellationRequested) { r.Status = RecStatus.Skipped; continue; }
                Step = $"({i + 1}/{selected.Count}) {r.Title}";
                Progress = 100.0 * i / selected.Count;
                r.Status = RecStatus.Applying;
                Log.Append("▶ " + r.Title);
                try
                {
                    var (success, message, bytes) = await r.ExecuteAsync(Log.Progress, _cts.Token);
                    r.Status = success ? RecStatus.Done : RecStatus.Failed;
                    r.Result = message;
                    freed += bytes;
                    if (success) ok++; else fail++;
                    Log.Append((success ? "  ✔ " : "  ✖ ") + message);
                    AppServices.History.AddOperation(r.Title, message, bytes, success);
                }
                catch (Exception ex)
                {
                    r.Status = RecStatus.Failed;
                    r.Result = ex.Message;
                    fail++;
                    Log.Append("  ✖ " + ex.Message);
                    Logger.Error("Otimização", r.Title, ex);
                }
                r.IsSelected = false;
            }
            Progress = 100;
            Step = "Capturando estado após a otimização...";
            await Task.Delay(1500); // deixa a memória/estatísticas estabilizarem
            var after = await SnapshotHelper.CaptureAsync("Depois da otimização");
            AppServices.History.AddSnapshot(after);
            AppServices.History.MarkOptimized();
            Summary = $"{ok} otimizações aplicadas{(fail > 0 ? $", {fail} falharam" : "")}. Espaço liberado: {Fmt.Bytes(freed)}.";
            Step = "Concluído";
            IsDone = true;
            if (fail == 0) Notify.Success("Otimização concluída", Summary);
            else Notify.Warning("Otimização concluída com avisos", Summary);
        }
        finally
        {
            IsApplying = false;
            _cts = null;
            RaiseCounts();
        }
    }

    private void RaiseCounts()
    {
        foreach (var p in new[] { nameof(SafeCount), nameof(ModerateCount), nameof(AdvancedCount), nameof(InfoCount), nameof(SelectedCount) }) OnPropertyChanged(p);
        CommandManager.InvalidateRequerySuggested();
    }
}
