using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public sealed class MemoryLists
{
    public ulong Total { get; init; }
    public ulong Available { get; init; }
    public ulong Standby { get; init; }
    public ulong Modified { get; init; }
    public ulong Free { get; init; }
    public ulong InUse => Total - Available;
}

public sealed record MemoryCleanResult(bool Ok, string Message, long FreedBytes, ulong AvailableBefore, ulong AvailableAfter);

/// <summary>
/// Limpeza real do cache de memória: grava a lista "modificada" no disco e esvazia a lista "standby"
/// (mesma operação do RAMMap da Microsoft). Não move dados de programas para o arquivo de paginação.
/// </summary>
public static class MemoryOptimizer
{
    private const int SystemMemoryListInformation = 80;
    private const int MemoryFlushModifiedList = 3;
    private const int MemoryPurgeStandbyList = 4;
    public const string ElevatedArgument = "--purge-memory";

    public static MemoryLists Read()
    {
        var mem = new Native.MEMORYSTATUSEX();
        Native.GlobalMemoryStatusEx(mem);
        ulong standby = 0, modified = 0, free = 0;
        var perf = Wmi.Query("SELECT StandbyCacheCoreBytes, StandbyCacheNormalPriorityBytes, StandbyCacheReserveBytes, ModifiedPageListBytes, FreeAndZeroPageListBytes FROM Win32_PerfFormattedData_PerfOS_Memory");
        if (perf.Count > 0)
        {
            var p = perf[0];
            standby = p.Get<ulong>("StandbyCacheCoreBytes") + p.Get<ulong>("StandbyCacheNormalPriorityBytes") + p.Get<ulong>("StandbyCacheReserveBytes");
            modified = p.Get<ulong>("ModifiedPageListBytes");
            free = p.Get<ulong>("FreeAndZeroPageListBytes");
        }
        return new MemoryLists { Total = mem.ullTotalPhys, Available = mem.ullAvailPhys, Standby = standby, Modified = modified, Free = free };
    }

    /// <summary>Executa a limpeza no próprio processo (requer administrador). Retorna 0 em caso de sucesso.</summary>
    public static int PurgeInProcess()
    {
        if (!AdminHelper.IsAdmin) return 5;
        if (!Native.EnablePrivilege("SeProfileSingleProcessPrivilege")) return 1314;
        int cmd = MemoryFlushModifiedList;
        var s1 = Native.NtSetSystemInformation(SystemMemoryListInformation, ref cmd, sizeof(int));
        cmd = MemoryPurgeStandbyList;
        var s2 = Native.NtSetSystemInformation(SystemMemoryListInformation, ref cmd, sizeof(int));
        Logger.Change("RAM", $"Cache de memória limpo (flush modificada: 0x{s1:X8}, purge standby: 0x{s2:X8}).");
        return s2 == 0 ? 0 : 2;
    }

    /// <summary>Limpa o cache de memória. Sem administrador, reabre o app elevado só para esta operação (UAC).</summary>
    public static async Task<MemoryCleanResult> CleanAsync()
    {
        var before = Read();
        int code;
        if (AdminHelper.IsAdmin) code = await Task.Run(PurgeInProcess);
        else
        {
            var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName;
            var r = await CommandRunner.RunElevatedAsync(exe, ElevatedArgument, TimeSpan.FromMinutes(2));
            if (r.Cancelled) return new MemoryCleanResult(false, r.Output, 0, before.Available, before.Available);
            code = r.ExitCode;
        }
        await Task.Delay(800);
        var after = Read();
        var freed = (long)after.Available - (long)before.Available;
        if (code != 0)
            return new MemoryCleanResult(false, $"O Windows recusou a limpeza (código {code}).", 0, before.Available, after.Available);
        var msg = $"Cache de memória limpo: {Fmt.Bytes(Math.Max(0, (long)before.Standby - (long)after.Standby))} de cache standby liberados. " +
                  $"Memória livre: {Fmt.Bytes(before.Free)} → {Fmt.Bytes(after.Free)}.";
        return new MemoryCleanResult(true, msg, Math.Max(0, (long)after.Free - (long)before.Free), before.Available, after.Available);
    }
}

public enum UselessCategory { Atualizador, Launcher, Comunicacao, Nuvem, Midia, Utilitario, Ocioso }

public sealed class UselessApp : INotifyPropertyChanged
{
    private bool _selected;
    public ProcessEntry Process { get; init; } = null!;
    public UselessCategory Category { get; init; }
    public string Reason { get; init; } = "";
    public string Advice { get; init; } = "";
    public bool SafeToClose { get; init; }
    public StartupEntry? Startup { get; init; }
    public bool InStartup => Startup is { Enabled: true };
    public string Name => Process.DisplayName;
    public string MemoryText => Process.WorkingSetText;
    public string CpuText => Process.CpuText;
    public string RunningForText { get; init; } = "";
    public string CategoryText => Category switch
    {
        UselessCategory.Atualizador => "Atualizador",
        UselessCategory.Launcher => "Launcher de jogos",
        UselessCategory.Comunicacao => "Comunicação",
        UselessCategory.Nuvem => "Nuvem / sincronização",
        UselessCategory.Midia => "Mídia",
        UselessCategory.Utilitario => "Utilitário",
        _ => "Ocioso em segundo plano",
    };
    public string StartupText => InStartup ? "Sim" : "Não";
    public bool IsSelected { get => _selected; set { if (_selected != value) { _selected = value; OnChanged(); } } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>
/// Identifica programas em execução que normalmente não são necessários no momento:
/// atualizadores, launchers sem jogo aberto, apps de comunicação/nuvem em segundo plano e programas ociosos.
/// Antivírus, drivers, componentes de hardware e processos do Windows nunca são sugeridos.
/// </summary>
public static class UselessProcessDetector
{
    private static readonly (string pattern, UselessCategory cat, string reason, bool safe)[] Known =
    {
        ("update", UselessCategory.Atualizador, "Serviço de atualização: só precisa rodar ao procurar atualizações.", true),
        ("adobearm", UselessCategory.Atualizador, "Atualizador do Adobe Reader.", true),
        ("googleupdate", UselessCategory.Atualizador, "Atualizador do Google.", true),
        ("jusched", UselessCategory.Atualizador, "Agendador de atualizações do Java.", true),
        ("steam", UselessCategory.Launcher, "Launcher da Steam aberto sem jogo em execução.", true),
        ("epicgameslauncher", UselessCategory.Launcher, "Launcher da Epic aberto sem jogo em execução.", true),
        ("eadesktop", UselessCategory.Launcher, "EA app em segundo plano.", true),
        ("origin", UselessCategory.Launcher, "Origin em segundo plano.", true),
        ("battle.net", UselessCategory.Launcher, "Battle.net em segundo plano.", true),
        ("upc", UselessCategory.Launcher, "Ubisoft Connect em segundo plano.", true),
        ("ubisoftconnect", UselessCategory.Launcher, "Ubisoft Connect em segundo plano.", true),
        ("galaxyclient", UselessCategory.Launcher, "GOG Galaxy em segundo plano.", true),
        ("riotclient", UselessCategory.Launcher, "Cliente Riot em segundo plano (feche se não for jogar).", true),
        ("rockstar", UselessCategory.Launcher, "Rockstar Games Launcher em segundo plano.", true),
        ("hoyoplay", UselessCategory.Launcher, "HoYoPlay em segundo plano.", true),
        ("discord", UselessCategory.Comunicacao, "Discord minimizado consumindo memória.", true),
        ("teams", UselessCategory.Comunicacao, "Microsoft Teams em segundo plano.", true),
        ("ms-teams", UselessCategory.Comunicacao, "Microsoft Teams em segundo plano.", true),
        ("skype", UselessCategory.Comunicacao, "Skype em segundo plano.", true),
        ("slack", UselessCategory.Comunicacao, "Slack em segundo plano.", true),
        ("telegram", UselessCategory.Comunicacao, "Telegram em segundo plano.", true),
        ("whatsapp", UselessCategory.Comunicacao, "WhatsApp em segundo plano.", true),
        ("zoom", UselessCategory.Comunicacao, "Zoom em segundo plano.", true),
        ("spotify", UselessCategory.Midia, "Spotify em segundo plano.", true),
        ("wallpaper", UselessCategory.Midia, "Papel de parede animado (usa CPU/GPU constantemente).", true),
        ("rainmeter", UselessCategory.Utilitario, "Widgets do Rainmeter.", true),
        ("phoneexperiencehost", UselessCategory.Comunicacao, "Vincular ao Celular em segundo plano.", true),
        ("widgets", UselessCategory.Utilitario, "Painel de Widgets do Windows em segundo plano.", true),
        ("dropbox", UselessCategory.Nuvem, "Sincronização do Dropbox (pare só se não precisar sincronizar agora).", false),
        ("onedrive", UselessCategory.Nuvem, "Sincronização do OneDrive (pare só se não precisar sincronizar agora).", false),
        ("googledrivefs", UselessCategory.Nuvem, "Google Drive (pare só se não precisar sincronizar agora).", false),
        ("icloud", UselessCategory.Nuvem, "iCloud em segundo plano.", false),
        ("ccxprocess", UselessCategory.Utilitario, "Processo do Adobe Creative Cloud.", true),
        ("creative cloud", UselessCategory.Utilitario, "Adobe Creative Cloud em segundo plano.", true),
        ("coresync", UselessCategory.Nuvem, "Sincronização do Adobe Creative Cloud.", true),
        ("acrotray", UselessCategory.Utilitario, "Ícone de bandeja do Adobe Acrobat.", true),
        ("ccleaner", UselessCategory.Utilitario, "Monitor em segundo plano do CCleaner.", true),
        ("utorrent", UselessCategory.Utilitario, "Cliente torrent (consome rede e disco).", true),
        ("qbittorrent", UselessCategory.Utilitario, "Cliente torrent (consome rede e disco).", true),
    };

    /// <summary>Nunca sugeridos: segurança, drivers, hardware, VPN e o próprio sistema.</summary>
    private static readonly string[] Never =
    {
        "msmpeng", "defender", "securityhealth", "avast", "avg", "kaspersky", "avp", "bdagent", "bitdefender", "eset", "ekrn", "egui", "norton",
        "mcafee", "malwarebytes", "mbam", "sophos", "trend", "webroot", "nvcontainer", "nvidia", "nvdisplay", "amd", "radeon", "igfx", "intel",
        "realtek", "rtkaud", "nahimic", "dts", "waves", "synaptics", "elan", "lghub", "logi", "razer", "corsair", "steelseries", "killer", "acer",
        "nitrosense", "dualsensex", "hidhide", "vpn", "radmin", "exitlag", "parsec", "obs", "explorer", "windowsboostpro", "searchhost", "startmenu",
        "textinputhost", "shellexperiencehost", "runtimebroker", "applicationframehost", "dllhost", "taskhostw", "ctfmon", "sihost", "code", "devenv",
        "docker", "wsl", "vmmem", "java", "node", "python", "git",
    };

    public static List<UselessApp> Analyze(IEnumerable<ProcessEntry> grouped, IReadOnlyList<StartupEntry> startup, IEnumerable<string>? gameFolders = null)
    {
        var list = new List<UselessApp>();
        var folders = (gameFolders ?? Enumerable.Empty<string>()).Where(f => f.Length > 3).Select(f => f.TrimEnd('\\') + "\\").ToList();
        // Um launcher só é "inútil" se nenhum jogo instalado estiver aberto
        bool gameRunning = grouped.Any(g => g.Path.Length > 0 && folders.Any(f => g.Path.StartsWith(f, StringComparison.OrdinalIgnoreCase)));
        var session = System.Diagnostics.Process.GetCurrentProcess().SessionId;

        foreach (var p in grouped)
        {
            if (p.IsCritical || p.IsSystem || p.SessionId != session || p.Path.Length == 0) continue;
            var key = (p.Name + " " + p.Description).ToLowerInvariant();
            if (Never.Any(n => key.Contains(n))) continue;

            var start = startup.FirstOrDefault(s => s.Enabled && !string.IsNullOrEmpty(s.ExecutablePath) &&
                string.Equals(Path.GetFileName(s.ExecutablePath), Path.GetFileName(p.Path), StringComparison.OrdinalIgnoreCase));
            var age = RunningFor(p.Pids);
            var ageText = age is null ? "" : Fmt.Duration(age.Value);

            var known = Known.FirstOrDefault(k => key.Contains(k.pattern));
            if (known.pattern is not null)
            {
                // Apps de comunicação/mídia com janela aberta estão em uso: não sugerir
                if (p.HasWindow && known.cat is UselessCategory.Comunicacao or UselessCategory.Midia or UselessCategory.Launcher) continue;
                if (known.cat == UselessCategory.Launcher && gameRunning) continue;
                list.Add(new UselessApp
                {
                    Process = p, Category = known.cat, Reason = known.reason, SafeToClose = known.safe, Startup = start, RunningForText = ageText,
                    Advice = start is not null ? "Inicia com o Windows: desative na inicialização para não voltar." : "Feche quando não estiver usando.",
                    IsSelected = known.safe && !p.HasWindow,
                });
                continue;
            }

            // Programa genérico ocioso: sem janela, quase sem CPU, aberto há mais de 30 min e usando memória relevante
            if (!p.HasWindow && p.CpuPercent < 0.3 && p.WorkingSet > 60L * 1024 * 1024 && age is { TotalMinutes: > 30 })
            {
                list.Add(new UselessApp
                {
                    Process = p, Category = UselessCategory.Ocioso, SafeToClose = false, Startup = start, RunningForText = ageText,
                    Reason = $"Sem janela e sem uso de CPU há {ageText}, ocupando {p.WorkingSetText}.",
                    Advice = "Verifique se você reconhece o programa antes de fechar.",
                });
            }
        }
        return list.OrderByDescending(u => u.SafeToClose).ThenByDescending(u => u.Process.WorkingSet).ToList();
    }

    private static TimeSpan? RunningFor(IEnumerable<int> pids)
    {
        DateTime? oldest = null;
        foreach (var pid in pids)
        {
            try
            {
                using var pr = System.Diagnostics.Process.GetProcessById(pid);
                var st = pr.StartTime;
                if (oldest is null || st < oldest) oldest = st;
            }
            catch { }
        }
        return oldest is null ? null : DateTime.Now - oldest.Value;
    }
}
