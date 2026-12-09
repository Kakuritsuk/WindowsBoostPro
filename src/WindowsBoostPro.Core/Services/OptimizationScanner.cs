using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Win32;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public enum RecStatus { Pending, Applying, Done, Failed, Skipped }

public sealed class Recommendation : INotifyPropertyChanged
{
    private bool _selected;
    private RecStatus _status;
    private string _result = "";

    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string Category { get; init; } = "";
    public SafetyLevel Safety { get; init; }
    public string Impact { get; init; } = "";
    public bool RequiresAdmin { get; init; }
    public bool ModifiesSystem { get; init; }
    public bool IsActionable => Apply is not null;
    // Página para revisão manual (para itens informativos).
    public string? NavigateTo { get; init; }
    internal Func<IProgress<string>, CancellationToken, Task<(bool ok, string message, long freed)>>? Apply { get; init; }

    public string SafetyText => Safety switch
    {
        SafetyLevel.Seguro => "Seguro",
        SafetyLevel.Moderado => "Moderado",
        SafetyLevel.Avancado => "Avançado",
        _ => "Informativo",
    };

    public bool IsSelected { get => _selected; set { if (_selected != value && IsActionable) { _selected = value; OnChanged(); } } }
    public RecStatus Status { get => _status; set { _status = value; OnChanged(); OnChanged(nameof(StatusText)); } }
    public string Result { get => _result; set { _result = value; OnChanged(); } }
    public string StatusText => Status switch
    {
        RecStatus.Applying => "Aplicando...",
        RecStatus.Done => "Concluído",
        RecStatus.Failed => "Falhou",
        RecStatus.Skipped => "Ignorado",
        _ => "",
    };

    public Task<(bool ok, string message, long freed)> ExecuteAsync(IProgress<string> p, CancellationToken ct) =>
        Apply?.Invoke(p, ct) ?? Task.FromResult((true, "Somente informativo.", 0L));

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

// Varredura do botão OTIMIZAR AGORA: analisa o sistema e gera recomendações classificadas por nível de
// segurança. Nada é aplicado sem a escolha do usuário. Itens "Seguro" vêm pré-selecionados; os demais exigem
// marcação manual.
public sealed class OptimizationScanner
{
    private readonly CleanupService _cleanup = new();
    private readonly StartupService _startup = new();
    private readonly NetworkService _network = new();
    private readonly WindowsServicesManager _services = new();
    private readonly PrivacySecurityService _privacy = new();
    private readonly GamerBoostService _gamer = new();

    // Apps comuns que não precisam iniciar com o Windows (abrem normalmente quando você precisar).
    private static readonly string[] NonEssentialStartup =
    {
        "spotify", "discord", "steam", "epicgameslauncher", "skype", "teams", "zoom", "ccleaner", "utorrent", "qbittorrent", "bittorrent",
        "origin", "eadesktop", "ea app", "battle.net", "ubisoftconnect", "upc", "gog galaxy", "goggalaxy", "riotclient", "opera browser assistant",
        "adobe creative cloud", "acrotray", "itunes", "ituneshelper", "dropbox", "megasync", "whatsapp", "telegram", "slack", "wallpaper",
    };

    public async Task<List<Recommendation>> ScanAsync(SystemSnapshot snapshot, IProgress<(string step, double percent)> progress, CancellationToken ct)
    {
        var recs = new List<Recommendation>();

        // 1) Arquivos desnecessários
        progress.Report(("Procurando arquivos temporários e caches...", 5));
        var safeCats = new[] { CleanupCategory.UserTemp, CleanupCategory.WindowsTemp, CleanupCategory.InstallerTemp, CleanupCategory.ErrorReports, CleanupCategory.AppCache, CleanupCategory.Thumbnails, CleanupCategory.OldLogs };
        var junk = await _cleanup.ScanAsync(safeCats, null, ct);
        var junkSize = junk.Sum(j => j.Size);
        if (junkSize > 20 * 1024 * 1024)
        {
            recs.Add(new Recommendation
            {
                Title = $"Remover {Fmt.Bytes(junkSize)} de arquivos temporários",
                Description = $"{junk.Count} arquivos em temporários, relatórios de erro, caches de shaders e logs antigos. Arquivos em uso são ignorados automaticamente. Para revisar arquivo por arquivo use Limpeza inteligente.",
                Category = "Limpeza", Safety = SafetyLevel.Seguro, Impact = $"+{Fmt.Bytes(junkSize)} livres",
                Apply = async (p, c) =>
                {
                    var r = await _cleanup.CleanAsync(junk, new Progress<(int, int, string)>(x => p.Report($"Limpando {x.Item1}/{x.Item2}")), c);
                    return (true, $"{r.Deleted} arquivos removidos, {r.Skipped} em uso ignorados.", r.BytesFreed);
                },
            });
        }

        progress.Report(("Verificando a Lixeira...", 15));
        var bin = await _cleanup.ScanAsync(new[] { CleanupCategory.RecycleBin }, null, ct);
        if (bin.Sum(b => b.Size) > 100 * 1024 * 1024)
        {
            recs.Add(new Recommendation
            {
                Title = $"Esvaziar a Lixeira ({Fmt.Bytes(bin.Sum(b => b.Size))})",
                Description = "Remove definitivamente os itens que você já excluiu. Revise a Lixeira antes: não há como recuperar depois.",
                Category = "Limpeza", Safety = SafetyLevel.Moderado, Impact = $"+{Fmt.Bytes(bin.Sum(b => b.Size))} livres",
                Apply = async (p, c) => { var r = await _cleanup.CleanAsync(bin, null, c); return (true, "Lixeira esvaziada.", r.BytesFreed); },
            });
        }

        // 2) Inicialização
        progress.Report(("Analisando programas de inicialização...", 30));
        var startup = _startup.GetEntries();
        foreach (var e in startup.Where(e => e.Enabled && NonEssentialStartup.Any(n => e.Name.Contains(n, StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(e.ExecutablePath).Contains(n, StringComparison.OrdinalIgnoreCase))))
        {
            var entry = e;
            recs.Add(new Recommendation
            {
                Title = $"Não iniciar '{entry.Name}' com o Windows",
                Description = $"{entry.Publisher}. O programa continua instalado e abre normalmente quando você quiser. Reversível em Inicialização.",
                Category = "Inicialização", Safety = SafetyLevel.Moderado, Impact = "Boot mais rápido e menos RAM em uso",
                RequiresAdmin = entry.RequiresAdmin, ModifiesSystem = true,
                Apply = async (p, c) => { var ok = await _startup.SetEnabledAsync(entry, false); return (ok, ok ? "Desativado na inicialização." : "Falha ao alterar.", 0L); },
            });
        }
        var enabledCount = startup.Count(s => s.Enabled);
        if (enabledCount > 8)
            recs.Add(new Recommendation { Title = $"{enabledCount} programas iniciam com o Windows", Description = "Revise a lista e desative o que você não usa logo ao ligar o PC.", Category = "Inicialização", Safety = SafetyLevel.Informativo, NavigateTo = "Startup" });

        // 3) Rede
        progress.Report(("Verificando rede e DNS...", 45));
        var tcp = await _network.GetTcpSettingsAsync(ct);
        if ((!tcp.AutoTuningOk && tcp.AutoTuning != "?") || (!tcp.RssOk && tcp.Rss != "?"))
            recs.Add(new Recommendation
            {
                Title = "Restaurar parâmetros TCP recomendados",
                Description = $"Auto-tuning: {tcp.AutoTuning}, RSS: {tcp.Rss}. O padrão da Microsoft (auto-tuning normal + RSS ativo) evita limitar a taxa de recepção. Reversível.",
                Category = "Internet", Safety = SafetyLevel.Seguro, Impact = "Estabilidade de transferência", RequiresAdmin = true, ModifiesSystem = true,
                Apply = async (p, c) => (true, await _network.ApplyRecommendedTcpAsync(p), 0L),
            });

        foreach (var v in _network.GetVirtualAdaptersWithPublicDns())
            recs.Add(new Recommendation
            {
                Title = $"Voltar o DNS do adaptador '{v.Name}' para automático",
                Description = $"Esse adaptador é virtual/VPN e está com DNS fixo ({v.DnsServers}). Isso pode deixar a resolução de nomes lenta e fazer jogos e launchers (ex.: Valorant) não carregarem. Reversível em Relatórios › Alterações.",
                Category = "Internet", Safety = SafetyLevel.Seguro, Impact = "Corrige falhas de conexão em jogos",
                RequiresAdmin = true, ModifiesSystem = true,
                Apply = async (p, c) => { var r = await _network.SetDnsAsync(v, DnsProfile.Automatic); return (r.Success, r.Success ? "DNS do adaptador voltou para automático." : r.Output.Trim(), 0L); },
            });

        var primary = _network.GetPrimaryAdapter();
        if (primary is not null)
        {
            progress.Report(("Comparando servidores DNS...", 55));
            var bench = await _network.BenchmarkDnsAsync(null, ct);
            var current = bench.Where(b => b.IsCurrent).ToList();
            var best = bench.Where(b => !b.IsCurrent && b.AvgMs is not null).OrderBy(b => b.AvgMs).FirstOrDefault();
            var curAvg = current.Where(c => c.AvgMs is not null).Select(c => c.AvgMs!.Value).DefaultIfEmpty(double.NaN).Min();
            if (best is not null && (double.IsNaN(curAvg) || curAvg > best.AvgMs + 25))
            {
                var profile = DnsProfile.All.First(p => p.Name == best.Name);
                recs.Add(new Recommendation
                {
                    Title = $"Usar DNS {profile.Name} ({best.AvgMs:0} ms)",
                    Description = $"Seu DNS atual respondeu em {(double.IsNaN(curAvg) ? "—" : $"{curAvg:0} ms")}. Um DNS mais rápido acelera a abertura de sites (não aumenta a velocidade contratada). Reversível na aba DNS.",
                    Category = "Internet", Safety = SafetyLevel.Moderado, Impact = $"−{(double.IsNaN(curAvg) ? 0 : curAvg - best.AvgMs!.Value):0} ms por consulta",
                    RequiresAdmin = true, ModifiesSystem = true,
                    Apply = async (p, c) => { var r = await _network.SetDnsAsync(primary, profile); return (r.Success, r.Success ? $"DNS alterado para {profile.Name}." : r.Output.Trim(), 0L); },
                });
            }
            recs.Add(new Recommendation
            {
                Title = "Limpar cache DNS",
                Description = "Remove respostas DNS antigas/inválidas que podem causar falhas ao abrir sites. Inofensivo; o cache é recriado automaticamente.",
                Category = "Internet", Safety = SafetyLevel.Seguro, Impact = "Corrige resolução desatualizada",
                Apply = async (p, c) => { var r = await _network.FlushDnsAsync(); return (r.Success, r.Success ? "Cache DNS limpo." : r.Output.Trim(), 0L); },
            });
        }

        // 4) Jogos / energia
        progress.Report(("Verificando energia e Modo de Jogo...", 65));
        if (!GamerBoostService.IsGameModeEnabled())
            recs.Add(new Recommendation
            {
                Title = "Ativar o Modo de Jogo do Windows",
                Description = "Recurso oficial do Windows que prioriza o jogo em execução e evita instalações de drivers durante partidas.",
                Category = "Jogos", Safety = SafetyLevel.Seguro, Impact = "Jogos mais estáveis", ModifiesSystem = true,
                Apply = async (p, c) =>
                {
                    var ok = await ChangeTracker.Current.SetRegistryValueAsync("HKCU", @"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1, RegistryValueKind.DWord, "Jogos", "Modo de Jogo ativado");
                    return (ok, ok ? "Modo de Jogo ativado." : "Falha.", 0L);
                },
            });
        var (scheme, schemeName) = await _gamer.GetActivePowerSchemeAsync();
        SystemInfoService.IsOnBattery(out var hasBattery);
        if (scheme.Equals("a1841308-3541-4fab-bc81-f71556f20b4a", StringComparison.OrdinalIgnoreCase) && !hasBattery)
            recs.Add(new Recommendation
            {
                Title = "Sair do plano 'Economia de energia'",
                Description = $"Plano atual: {schemeName}. Em desktops, o plano Equilibrado oferece desempenho total quando necessário. Reversível.",
                Category = "Energia", Safety = SafetyLevel.Moderado, Impact = "CPU sem limitação de clock", ModifiesSystem = true,
                Apply = async (p, c) =>
                {
                    var r = await CommandRunner.RunAsync("powercfg.exe", "/setactive 381b4222-f694-41f0-9685-ff5bb260df2e");
                    if (r.Success) ChangeTracker.Current.Record(new ChangeRecord { Category = "Energia", Description = "Plano de energia → Equilibrado", Kind = ChangeKind.PowerScheme, Data = new() { ["oldScheme"] = scheme } });
                    return (r.Success, r.Success ? "Plano Equilibrado ativado." : r.Output, 0L);
                },
            });

        // 5) Serviços opcionais
        progress.Report(("Analisando serviços...", 75));
        foreach (var s in _services.GetServices().Where(s => s.Recommendation is { Safety: SafetyLevel.Seguro }))
        {
            var svc = s;
            recs.Add(new Recommendation
            {
                Title = $"Serviço '{svc.DisplayName}' → {WindowsServicesManager.TargetText(svc.Recommendation!.TargetStart)}",
                Description = $"{svc.Recommendation.Reason} {svc.Recommendation.Condition} Reversível em Relatórios › Alterações.",
                Category = "Serviços", Safety = SafetyLevel.Seguro, Impact = "Menos processos em segundo plano", RequiresAdmin = true, ModifiesSystem = true,
                Apply = async (p, c) => { var r = await _services.SetStartTypeAsync(svc, svc.Recommendation.TargetStart, p); return (r.Success, r.Success ? "Tipo de inicialização alterado." : r.Output.Trim(), 0L); },
            });
        }

        // 6) Privacidade
        progress.Report(("Verificando privacidade e segurança...", 85));
        foreach (var setting in _privacy.GetPrivacySettings().Where(s => s.Key is "adid" or "tailored" && !s.IsPrivate))
        {
            var st = setting;
            recs.Add(new Recommendation
            {
                Title = $"Desativar: {st.Title}", Description = st.Description + " Opção oficial das Configurações do Windows.",
                Category = "Privacidade", Safety = SafetyLevel.Seguro, Impact = "Mais privacidade", ModifiesSystem = true,
                Apply = async (p, c) => { var ok = await st.ApplyAsync(st.PrivateValue); return (ok, ok ? "Aplicado." : "Falha.", 0L); },
            });
        }
        var sec = _privacy.GetSecurityOverview();
        foreach (var f in sec.Findings.Where(f => f.Status == DiagStatus.Fail))
            recs.Add(new Recommendation { Title = $"Segurança: {f.Title}", Description = f.Detail + " O Windows Boost Pro nunca altera proteções de segurança automaticamente — ative manualmente na Segurança do Windows.", Category = "Segurança", Safety = SafetyLevel.Informativo, NavigateTo = "Privacy" });

        // 7) Recursos
        progress.Report(("Verificando memória e disco...", 95));
        if (snapshot.RamPercent > 80)
            recs.Add(new Recommendation { Title = $"Memória RAM em {snapshot.RamPercent:0}%", Description = "Veja quais programas mais consomem memória e feche os que não estiver usando.", Category = "Memória", Safety = SafetyLevel.Informativo, NavigateTo = "Ram" });
        var freePct = snapshot.SystemDriveTotal == 0 ? 100 : 100.0 * snapshot.SystemDriveFree / snapshot.SystemDriveTotal;
        if (freePct < 15)
            recs.Add(new Recommendation { Title = $"Pouco espaço livre na unidade do sistema ({freePct:0}%)", Description = "O Windows precisa de espaço para atualizações e memória virtual. Use a Limpeza inteligente e a análise de espaço em disco.", Category = "Disco", Safety = SafetyLevel.Informativo, NavigateTo = "Cleanup" });
        if (snapshot.Uptime.TotalDays > 7)
            recs.Add(new Recommendation { Title = $"PC ligado há {snapshot.Uptime.TotalDays:0} dias", Description = "Reiniciar libera memória fragmentada e conclui atualizações pendentes. (O 'Desligar' com Inicialização Rápida não zera o sistema.)", Category = "Sistema", Safety = SafetyLevel.Informativo });

        foreach (var r in recs) r.IsSelected = r.Safety == SafetyLevel.Seguro && r.IsActionable;
        progress.Report(("Análise concluída.", 100));

        HistoryService.Current.SetScanResult(
            recs.Where(r => r.Safety == SafetyLevel.Informativo).Select(r => r.Title),
            recs.Where(r => r.IsActionable).Select(r => $"[{r.SafetyText}] {r.Title}"));
        return recs.OrderBy(r => r.Safety).ToList();
    }
}
