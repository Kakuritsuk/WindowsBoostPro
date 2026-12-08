using System.Diagnostics;
using System.Net;
using System.Text;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public sealed class StateSnapshot
{
    public DateTime Time { get; set; } = DateTime.Now;
    public string Label { get; set; } = "";
    public double RamPercent { get; set; }
    public ulong RamUsed { get; set; }
    public long SystemDriveFree { get; set; }
    public int StartupEnabled { get; set; }
    public int ProcessCount { get; set; }
    public double? BootMs { get; set; }
    public string Dns { get; set; } = "";
    public int HealthScore { get; set; }
}

public sealed class OperationEntry
{
    public DateTime Time { get; set; } = DateTime.Now;
    public string Title { get; set; } = "";
    public string Result { get; set; } = "";
    public long BytesFreed { get; set; }
    public bool Success { get; set; } = true;
    public string FreedText => BytesFreed > 0 ? Fmt.Bytes(BytesFreed) : "—";
}

public sealed class HistoryData
{
    public List<StateSnapshot> Snapshots { get; set; } = new();
    public List<OperationEntry> Operations { get; set; } = new();
    public List<string> LastIssues { get; set; } = new();
    public List<string> LastRecommendations { get; set; } = new();
    public DateTime? LastOptimization { get; set; }
}

/// <summary>Histórico de otimizações, comparação antes/depois e exportação de relatórios HTML/PDF.</summary>
public sealed class HistoryService
{
    public static HistoryService Current { get; } = new();
    private const string FileName = "history.json";
    private readonly object _sync = new();
    public HistoryData Data { get; }
    public event Action? Changed;

    private HistoryService() => Data = JsonStore.Load<HistoryData>(FileName);

    public void AddOperation(string title, string result, long bytesFreed = 0, bool success = true)
    {
        lock (_sync)
        {
            Data.Operations.Add(new OperationEntry { Title = title, Result = result, BytesFreed = bytesFreed, Success = success });
            if (Data.Operations.Count > 500) Data.Operations.RemoveAt(0);
            Save();
        }
        Logger.Info("Histórico", $"{title}: {result}");
        Changed?.Invoke();
    }

    public void AddSnapshot(StateSnapshot s)
    {
        lock (_sync)
        {
            Data.Snapshots.Add(s);
            if (Data.Snapshots.Count > 100) Data.Snapshots.RemoveAt(0);
            Save();
        }
        Changed?.Invoke();
    }

    public void SetScanResult(IEnumerable<string> issues, IEnumerable<string> recs)
    {
        lock (_sync)
        {
            Data.LastIssues = issues.ToList();
            Data.LastRecommendations = recs.ToList();
            Save();
        }
        Changed?.Invoke();
    }

    public void MarkOptimized()
    {
        lock (_sync) { Data.LastOptimization = DateTime.Now; Save(); }
        Changed?.Invoke();
    }

    public void Clear()
    {
        lock (_sync) { Data.Operations.Clear(); Data.Snapshots.Clear(); Save(); }
        Changed?.Invoke();
    }

    private void Save() => JsonStore.Save(FileName, Data);
}

public sealed class ReportService
{
    public StateSnapshot Capture(string label, SystemSnapshot s, int startupEnabled, double? bootMs, string dns, int health) => new()
    {
        Label = label, RamPercent = s.RamPercent, RamUsed = s.RamUsed, SystemDriveFree = s.SystemDriveFree,
        StartupEnabled = startupEnabled, ProcessCount = s.ProcessCount, BootMs = bootMs, Dns = dns, HealthScore = health,
    };

    public string BuildHtml(WindowsVersionInfo win, IEnumerable<HardwareItem> hardware, StateSnapshot? before, StateSnapshot? after,
        IEnumerable<ChangeRecord> changes, IEnumerable<OperationEntry> ops, IEnumerable<string> issues, IEnumerable<string> recs, SecurityOverview? sec)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang='pt-BR'><head><meta charset='utf-8'><title>Relatório — Windows Boost Pro</title><style>");
        sb.Append("body{font-family:'Segoe UI',sans-serif;background:#0b1020;color:#e6ebff;margin:0;padding:32px}h1{margin:0;font-size:26px;background:linear-gradient(90deg,#22d3ee,#8b5cf6);-webkit-background-clip:text;color:transparent}");
        sb.Append("h2{font-size:16px;color:#22d3ee;margin:28px 0 10px;text-transform:uppercase;letter-spacing:1px}.muted{color:#8a96b8}.card{background:#121a2e;border:1px solid #1f2a44;border-radius:12px;padding:16px;margin-bottom:12px}");
        sb.Append("table{width:100%;border-collapse:collapse}td,th{padding:8px 10px;border-bottom:1px solid #1f2a44;text-align:left;font-size:13px}th{color:#8a96b8;font-weight:600}.good{color:#22c55e}.bad{color:#ef4444}.warn{color:#f59e0b}");
        sb.Append("@media print{body{background:#fff;color:#111}.card{background:#fff;border-color:#ddd}td,th{border-color:#ddd}h1{color:#4c1d95;-webkit-text-fill-color:#4c1d95}}</style></head><body>");
        sb.Append($"<h1>Windows Boost Pro — Relatório de Desempenho</h1><p class='muted'>Gerado em {DateTime.Now:dd/MM/yyyy HH:mm} • {E(Environment.MachineName)} • {E(win.FriendlyName)}</p>");

        sb.Append("<h2>Antes × Depois</h2><div class='card'><table><tr><th>Métrica</th><th>Antes</th><th>Depois</th><th>Diferença</th></tr>");
        if (before is not null && after is not null)
        {
            void Row(string name, string b, string a, string diff, bool good) =>
                sb.Append($"<tr><td>{name}</td><td>{b}</td><td>{a}</td><td class='{(good ? "good" : "muted")}'>{diff}</td></tr>");
            Row("Uso de RAM", $"{before.RamPercent:0}% ({Fmt.Bytes(before.RamUsed)})", $"{after.RamPercent:0}% ({Fmt.Bytes(after.RamUsed)})", $"{after.RamPercent - before.RamPercent:+0;-0;0} p.p.", after.RamPercent < before.RamPercent);
            Row("Espaço livre (sistema)", Fmt.Bytes(before.SystemDriveFree), Fmt.Bytes(after.SystemDriveFree), Fmt.Bytes(after.SystemDriveFree - before.SystemDriveFree), after.SystemDriveFree > before.SystemDriveFree);
            Row("Apps na inicialização", before.StartupEnabled.ToString(), after.StartupEnabled.ToString(), (after.StartupEnabled - before.StartupEnabled).ToString("+0;-0;0"), after.StartupEnabled < before.StartupEnabled);
            Row("Processos em execução", before.ProcessCount.ToString(), after.ProcessCount.ToString(), (after.ProcessCount - before.ProcessCount).ToString("+0;-0;0"), after.ProcessCount < before.ProcessCount);
            Row("Tempo de inicialização", before.BootMs is null ? "não medido" : $"{before.BootMs / 1000:0.0}s", after.BootMs is null ? "não medido" : $"{after.BootMs / 1000:0.0}s", "medido no próximo boot", false);
            Row("DNS", E(before.Dns), E(after.Dns), "", false);
            Row("Pontuação de saúde", before.HealthScore.ToString(), after.HealthScore.ToString(), (after.HealthScore - before.HealthScore).ToString("+0;-0;0"), after.HealthScore > before.HealthScore);
        }
        else sb.Append("<tr><td colspan='4' class='muted'>Execute 'Otimizar agora' para gerar a comparação antes/depois.</td></tr>");
        sb.Append("</table></div>");

        var opsList = ops.ToList();
        sb.Append($"<h2>Otimizações realizadas</h2><div class='card'><p>Espaço total liberado: <b class='good'>{Fmt.Bytes(opsList.Sum(o => o.BytesFreed))}</b></p><table><tr><th>Data</th><th>Operação</th><th>Resultado</th><th>Liberado</th></tr>");
        foreach (var o in opsList.OrderByDescending(o => o.Time).Take(60))
            sb.Append($"<tr><td>{o.Time:dd/MM HH:mm}</td><td>{E(o.Title)}</td><td class='{(o.Success ? "" : "bad")}'>{E(o.Result)}</td><td>{o.FreedText}</td></tr>");
        sb.Append("</table></div>");

        var ch = changes.ToList();
        sb.Append("<h2>Alterações no sistema (reversíveis)</h2><div class='card'><table><tr><th>Data</th><th>Categoria</th><th>Alteração</th><th>Status</th></tr>");
        foreach (var c in ch.Take(100)) sb.Append($"<tr><td>{c.Time:dd/MM HH:mm}</td><td>{E(c.Category)}</td><td>{E(c.Description)}</td><td>{c.StatusText}</td></tr>");
        if (ch.Count == 0) sb.Append("<tr><td colspan='4' class='muted'>Nenhuma alteração registrada.</td></tr>");
        sb.Append("</table></div>");

        var startupChanges = ch.Where(c => c.Category == "Inicialização" && !c.Undone && c.Description.StartsWith("Desativado")).ToList();
        sb.Append($"<h2>Aplicativos removidos da inicialização</h2><div class='card'>{(startupChanges.Count == 0 ? "<span class='muted'>Nenhum.</span>" : string.Join("<br>", startupChanges.Select(c => E(c.Description))))}</div>");
        var net = ch.Where(c => c.Category == "Internet").ToList();
        sb.Append($"<h2>Alterações de rede</h2><div class='card'>{(net.Count == 0 ? "<span class='muted'>Nenhuma.</span>" : string.Join("<br>", net.Select(c => $"{c.Time:dd/MM HH:mm} — {E(c.Description)} ({c.StatusText})")))}</div>");

        sb.Append("<h2>Problemas encontrados</h2><div class='card'>");
        var iss = issues.ToList();
        if (sec is not null) iss.AddRange(sec.Findings.Where(f => f.Status is DiagStatus.Fail or DiagStatus.Warning).Select(f => $"{f.Title}: {f.Detail}"));
        sb.Append(iss.Count == 0 ? "<span class='good'>Nenhum problema relevante.</span>" : "<ul>" + string.Concat(iss.Distinct().Select(i => $"<li class='warn'>{E(i)}</li>")) + "</ul>");
        sb.Append("</div><h2>Recomendações</h2><div class='card'>");
        var rl = recs.ToList();
        sb.Append(rl.Count == 0 ? "<span class='muted'>Sem recomendações pendentes.</span>" : "<ul>" + string.Concat(rl.Select(r => $"<li>{E(r)}</li>")) + "</ul>");
        sb.Append("</div><h2>Hardware</h2><div class='card'><table>");
        foreach (var h in hardware) sb.Append($"<tr><td class='muted'>{E(h.Category)}</td><td>{E(h.Name)}</td><td>{E(h.Value)}</td></tr>");
        sb.Append("</table></div><p class='muted'>Windows Boost Pro — otimizações transparentes e reversíveis. Nenhuma proteção de segurança foi desativada.</p></body></html>");
        return sb.ToString();
    }

    public string SaveHtml(string html, string? path = null)
    {
        path ??= Path.Combine(AppPaths.Reports, $"Relatorio_{DateTime.Now:yyyyMMdd_HHmmss}.html");
        File.WriteAllText(path, html, Encoding.UTF8);
        Logger.Info("Relatórios", "Relatório HTML salvo: " + path);
        return path;
    }

    /// <summary>Converte o HTML em PDF usando o Microsoft Edge (presente no Windows 10/11) em modo headless.</summary>
    public async Task<(bool ok, string pathOrError)> SavePdfAsync(string htmlPath, string pdfPath)
    {
        var edge = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
        }.FirstOrDefault(File.Exists);
        if (edge is null) return (false, "Microsoft Edge não encontrado para gerar PDF. Use o relatório HTML e 'Imprimir > Salvar como PDF'.");
        var uri = new Uri(htmlPath).AbsoluteUri;
        var tmpProfile = Path.Combine(AppPaths.Temp, "edge_pdf_profile");
        var r = await CommandRunner.RunAsync(edge, $"--headless --disable-gpu --no-first-run --user-data-dir=\"{tmpProfile}\" --no-pdf-header-footer --print-to-pdf=\"{pdfPath}\" \"{uri}\"", TimeSpan.FromMinutes(2));
        return File.Exists(pdfPath) ? (true, pdfPath) : (false, "Falha ao gerar PDF: " + r.Output.Trim());
    }

    public static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception ex) { Logger.Warn("Relatórios", ex.Message); }
    }
}
