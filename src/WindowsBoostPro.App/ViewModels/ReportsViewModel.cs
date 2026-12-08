using System.Collections.ObjectModel;
using System.Windows.Input;
using Microsoft.Win32;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.ViewModels;

public sealed class CompareRow
{
    public string Metric { get; init; } = "";
    public string Before { get; init; } = "";
    public string After { get; init; } = "";
    public string Diff { get; init; } = "";
    public bool Improved { get; init; }
}

public sealed class ReportsViewModel : PageViewModel
{
    public override string Title => "Relatórios";
    public override string Subtitle => "Compare o computador antes e depois, acompanhe o histórico e desfaça qualquer alteração";

    private StateSnapshot? _before, _after;
    private string _totals = "";

    public ObservableCollection<CompareRow> Comparison { get; } = new();
    public ObservableCollection<OperationEntry> Operations { get; } = new();
    public ObservableCollection<ChangeRecord> Changes { get; } = new();
    public ObservableCollection<string> Issues { get; } = new();
    public ObservableCollection<string> Recommendations { get; } = new();
    public StateSnapshot? Before { get => _before; private set => Set(ref _before, value); }
    public StateSnapshot? After { get => _after; private set => Set(ref _after, value); }
    public bool HasComparison => Comparison.Count > 0;
    public string Totals { get => _totals; private set => Set(ref _totals, value); }

    public AsyncRelayCommand CaptureCommand { get; }
    public AsyncRelayCommand ExportHtmlCommand { get; }
    public AsyncRelayCommand ExportPdfCommand { get; }
    public AsyncRelayCommand UndoCommand { get; }
    public AsyncRelayCommand UndoAllCommand { get; }
    public ICommand OpenReportsFolderCommand { get; }

    public ReportsViewModel()
    {
        CaptureCommand = new AsyncRelayCommand(async () =>
        {
            var snap = await SnapshotHelper.CaptureAsync("Captura manual");
            AppServices.History.AddSnapshot(snap);
            Notify.Success("Estado capturado", "Use como referência para comparar após novas otimizações.");
            Reload();
        });
        ExportHtmlCommand = new AsyncRelayCommand(async () =>
        {
            var dlg = new SaveFileDialog { Filter = "Página HTML (*.html)|*.html", FileName = $"Relatorio_WindowsBoostPro_{DateTime.Now:yyyyMMdd_HHmm}.html", InitialDirectory = AppPaths.Reports };
            if (dlg.ShowDialog() != true) return;
            var html = await BuildHtmlAsync();
            var path = AppServices.Reports.SaveHtml(html, dlg.FileName);
            Notify.Success("Relatório exportado", path);
            ReportService.Open(path);
        });
        ExportPdfCommand = new AsyncRelayCommand(async () =>
        {
            var dlg = new SaveFileDialog { Filter = "Documento PDF (*.pdf)|*.pdf", FileName = $"Relatorio_WindowsBoostPro_{DateTime.Now:yyyyMMdd_HHmm}.pdf", InitialDirectory = AppPaths.Reports };
            if (dlg.ShowDialog() != true) return;
            await Busy("Gerando PDF...", async () =>
            {
                var html = await BuildHtmlAsync();
                var htmlPath = AppServices.Reports.SaveHtml(html, Path.Combine(AppPaths.Temp, "relatorio_pdf.html"));
                var (ok, result) = await AppServices.Reports.SavePdfAsync(htmlPath, dlg.FileName);
                if (ok) { Notify.Success("PDF exportado", result); ReportService.Open(result); }
                else Notify.Error("Falha ao gerar PDF", result);
            });
        });
        UndoCommand = new AsyncRelayCommand(async p =>
        {
            if (p is not ChangeRecord c) return;
            if (!Dialogs.Confirm("Desfazer alteração?", $"{c.Description}\n\nRegistrada em {c.Time:dd/MM/yyyy HH:mm}. O valor anterior será restaurado.", "Desfazer")) return;
            var (ok, msg) = await AppServices.Changes.UndoAsync(c);
            if (ok) Notify.Success("Alteração desfeita", c.Description); else Notify.Error("Não foi possível desfazer", msg);
            Reload();
        });
        UndoAllCommand = new AsyncRelayCommand(async () =>
        {
            var pending = AppServices.Changes.All.Count(c => c.CanUndo);
            if (pending == 0) { Notify.Info("Nada para desfazer", "Não há alterações ativas."); return; }
            if (!Dialogs.Confirm("Restaurar todas as configurações anteriores?", $"{pending} alteração(ões) ativas serão revertidas, da mais recente para a mais antiga (registro, serviços, DNS, energia, TCP).\n\nArquivos excluídos na limpeza não podem ser recuperados por aqui.", "Desfazer tudo", danger: true)) return;
            await Busy("Restaurando configurações anteriores...", async () =>
            {
                var (ok, fail) = await AppServices.Changes.UndoAllAsync();
                AppServices.History.AddOperation("Restauração de configurações", $"{ok} revertidas, {fail} falharam", 0, fail == 0);
                if (fail == 0) Notify.Success("Configurações restauradas", $"{ok} alterações revertidas.");
                else Notify.Warning("Restauração parcial", $"{ok} revertidas, {fail} falharam (veja os logs).");
            });
            Reload();
        });
        OpenReportsFolderCommand = new RelayCommand(() => ReportService.Open(AppPaths.Reports));
        AppServices.Changes.Changed += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(Reload);
        AppServices.History.Changed += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(Reload);
    }

    protected override Task LoadAsync() { Reload(); return Task.CompletedTask; }
    protected override Task RefreshOnReturnAsync() { Reload(); return Task.CompletedTask; }

    private void Reload()
    {
        var data = AppServices.History.Data;
        var snaps = data.Snapshots;
        After = snaps.LastOrDefault(s => s.Label.StartsWith("Depois"));
        Before = After is null ? snaps.LastOrDefault(s => s.Label.StartsWith("Antes")) : snaps.LastOrDefault(s => s.Label.StartsWith("Antes") && s.Time <= After.Time);
        if (After is null && snaps.Count >= 2) { Before = snaps[^2]; After = snaps[^1]; }

        Comparison.Clear();
        if (Before is not null && After is not null)
        {
            var b = Before; var a = After;
            Comparison.Add(new CompareRow { Metric = "Uso de memória RAM", Before = $"{b.RamPercent:0}% ({Fmt.Bytes(b.RamUsed)})", After = $"{a.RamPercent:0}% ({Fmt.Bytes(a.RamUsed)})", Diff = $"{a.RamPercent - b.RamPercent:+0;-0;0} p.p.", Improved = a.RamPercent < b.RamPercent });
            Comparison.Add(new CompareRow { Metric = "Espaço livre no sistema", Before = Fmt.Bytes(b.SystemDriveFree), After = Fmt.Bytes(a.SystemDriveFree), Diff = Fmt.Bytes(a.SystemDriveFree - b.SystemDriveFree), Improved = a.SystemDriveFree > b.SystemDriveFree });
            Comparison.Add(new CompareRow { Metric = "Apps na inicialização", Before = b.StartupEnabled.ToString(), After = a.StartupEnabled.ToString(), Diff = (a.StartupEnabled - b.StartupEnabled).ToString("+0;-0;0"), Improved = a.StartupEnabled < b.StartupEnabled });
            Comparison.Add(new CompareRow { Metric = "Processos em execução", Before = b.ProcessCount.ToString(), After = a.ProcessCount.ToString(), Diff = (a.ProcessCount - b.ProcessCount).ToString("+0;-0;0"), Improved = a.ProcessCount < b.ProcessCount });
            Comparison.Add(new CompareRow { Metric = "Tempo de inicialização", Before = b.BootMs is null ? "não medido" : $"{b.BootMs / 1000:0.0} s", After = a.BootMs is null ? "não medido" : $"{a.BootMs / 1000:0.0} s", Diff = "reflete no próximo boot" });
            Comparison.Add(new CompareRow { Metric = "DNS", Before = b.Dns, After = a.Dns, Diff = b.Dns == a.Dns ? "sem alteração" : "alterado" });
            Comparison.Add(new CompareRow { Metric = "Pontuação de saúde", Before = b.HealthScore.ToString(), After = a.HealthScore.ToString(), Diff = (a.HealthScore - b.HealthScore).ToString("+0;-0;0"), Improved = a.HealthScore > b.HealthScore });
        }
        OnPropertyChanged(nameof(HasComparison));

        Operations.Clear();
        foreach (var o in data.Operations.OrderByDescending(o => o.Time).Take(200)) Operations.Add(o);
        Changes.Clear();
        foreach (var c in AppServices.Changes.All.Take(300)) Changes.Add(c);
        Issues.Clear();
        foreach (var i in data.LastIssues) Issues.Add(i);
        Recommendations.Clear();
        foreach (var r in data.LastRecommendations) Recommendations.Add(r);

        var freed = data.Operations.Sum(o => o.BytesFreed);
        var startupOff = AppServices.Changes.All.Count(c => c.Category == "Inicialização" && !c.Undone && c.Description.StartsWith("Desativado"));
        var net = AppServices.Changes.All.Count(c => c.Category == "Internet" && !c.Undone);
        Totals = $"{Fmt.Bytes(freed)} liberados no total • {startupOff} apps removidos da inicialização • {net} alterações de rede ativas • {data.Operations.Count} operações registradas";
    }

    private async Task<string> BuildHtmlAsync()
    {
        var hw = await Task.Run(() => AppServices.SystemInfo.GetHardware());
        var sec = AppServices.Hub.Security ?? await Task.Run(() => AppServices.Privacy.GetSecurityOverview());
        var data = AppServices.History.Data;
        return AppServices.Reports.BuildHtml(AppServices.WindowsVersion, hw, Before, After, AppServices.Changes.All, data.Operations, data.LastIssues, data.LastRecommendations, sec);
    }
}
