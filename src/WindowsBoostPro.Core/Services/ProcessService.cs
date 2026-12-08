using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public sealed class ProcessEntry : INotifyPropertyChanged
{
    private bool _selected;
    public int Pid { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Path { get; init; } = "";
    public int Count { get; init; } = 1;
    public long WorkingSet { get; init; }
    public long PrivateBytes { get; init; }
    public double CpuPercent { get; init; }
    public bool HasWindow { get; init; }
    public bool IsCritical { get; init; }
    public bool IsSystem { get; init; }
    public int SessionId { get; init; }
    public List<int> Pids { get; init; } = new();
    public string WorkingSetText => Fmt.Bytes(WorkingSet);
    public string PrivateText => Fmt.Bytes(PrivateBytes);
    public string CpuText => $"{CpuPercent:0.0}%";
    public string DisplayName => string.IsNullOrWhiteSpace(Description) ? Name : $"{Description} ({Name})";
    public string Kind => IsCritical ? "Crítico do sistema" : IsSystem ? "Windows" : HasWindow ? "Aplicativo" : "Segundo plano";

    public bool IsSelected { get => _selected; set { if (_selected != value) { _selected = value; OnChanged(); } } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public sealed class LeakSuspect
{
    public string Name { get; init; } = "";
    public int Pid { get; init; }
    public long StartBytes { get; init; }
    public long CurrentBytes { get; init; }
    public double MbPerMinute { get; init; }
    public string GrowthText => $"+{Fmt.Bytes(CurrentBytes - StartBytes)} ({MbPerMinute:0.0} MB/min)";
}

/// <summary>Processos, CPU por processo, detecção de possíveis vazamentos de memória e encerramento seguro.</summary>
public sealed class ProcessService
{
    /// <summary>Processos que nunca podem ser encerrados pelo app (derrubariam o Windows ou a proteção).</summary>
    public static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "dwm",
        "fontdrvhost", "Memory Compression", "MsMpEng", "NisSrv", "SecurityHealthService", "SecurityHealthSystray", "MpDefenderCoreService",
        "audiodg", "spoolsv", "sihost", "ctfmon", "conhost", "WmiPrvSE", "LsaIso", "smartscreen", "WindowsBoostPro", "MsSense",
    };

    private readonly Dictionary<int, TimeSpan> _prevCpu = new();
    private DateTime _prevCpuTime = DateTime.MinValue;
    private readonly Dictionary<int, List<(DateTime t, long bytes)>> _memHistory = new();
    private static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>Lista processos com uso de CPU calculado desde a amostra anterior.</summary>
    public List<ProcessEntry> GetProcesses()
    {
        var now = DateTime.Now;
        var secs = _prevCpuTime == DateTime.MinValue ? 0 : (now - _prevCpuTime).TotalSeconds;
        _prevCpuTime = now;
        var cores = Environment.ProcessorCount;
        var list = new List<ProcessEntry>();
        var seen = new HashSet<int>();

        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id is 0 or 4) continue;
                    seen.Add(p.Id);
                    double cpu = 0;
                    try
                    {
                        var t = p.TotalProcessorTime;
                        if (_prevCpu.TryGetValue(p.Id, out var prev) && secs > 0)
                            cpu = Math.Clamp((t - prev).TotalSeconds / secs / cores * 100, 0, 100);
                        _prevCpu[p.Id] = t;
                    }
                    catch { }
                    var path = Native.GetProcessPath(p.Id) ?? "";
                    string desc = "";
                    try { if (path.Length > 0) desc = FileVersionInfo.GetVersionInfo(path).FileDescription ?? ""; } catch { }
                    bool hasWindow = false;
                    try { hasWindow = p.MainWindowHandle != IntPtr.Zero; } catch { }
                    list.Add(new ProcessEntry
                    {
                        Pid = p.Id, Name = p.ProcessName, Path = path, Description = desc.Trim(),
                        WorkingSet = SafeLong(() => p.WorkingSet64), PrivateBytes = SafeLong(() => p.PrivateMemorySize64),
                        CpuPercent = cpu, HasWindow = hasWindow, SessionId = SafeInt(() => p.SessionId),
                        IsCritical = Critical.Contains(p.ProcessName),
                        IsSystem = path.Length == 0 || path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase),
                        Pids = new List<int> { p.Id },
                    });
                }
                catch { }
            }
        }
        foreach (var pid in _prevCpu.Keys.Where(k => !seen.Contains(k)).ToList()) _prevCpu.Remove(pid);
        return list;
    }

    /// <summary>Agrupa por nome do executável (ex.: todos os processos do Chrome juntos).</summary>
    public static List<ProcessEntry> Group(IEnumerable<ProcessEntry> processes) =>
        processes.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var first = g.OrderByDescending(x => x.HasWindow).First();
            return new ProcessEntry
            {
                Pid = first.Pid, Name = first.Name, Description = first.Description, Path = first.Path, Count = g.Count(),
                WorkingSet = g.Sum(x => x.WorkingSet), PrivateBytes = g.Sum(x => x.PrivateBytes), CpuPercent = g.Sum(x => x.CpuPercent),
                HasWindow = g.Any(x => x.HasWindow), IsCritical = first.IsCritical, IsSystem = first.IsSystem, SessionId = first.SessionId,
                Pids = g.Select(x => x.Pid).ToList(),
            };
        }).ToList();

    /// <summary>Aplicativos do usuário rodando sem janela, fora da pasta do Windows (candidatos a encerrar ou remover da inicialização).</summary>
    public static List<ProcessEntry> BackgroundUserApps(IEnumerable<ProcessEntry> grouped)
    {
        var session = Process.GetCurrentProcess().SessionId;
        return grouped.Where(p => !p.HasWindow && !p.IsSystem && !p.IsCritical && p.SessionId == session && p.Path.Length > 0)
            .OrderByDescending(p => p.WorkingSet).ToList();
    }

    /// <summary>Registra amostras de memória privada e aponta processos com crescimento contínuo.</summary>
    public (List<LeakSuspect> suspects, int samples) TrackLeaks(IEnumerable<ProcessEntry> processes, int windowSamples = 30)
    {
        var now = DateTime.Now;
        var alive = new HashSet<int>();
        foreach (var p in processes)
        {
            alive.Add(p.Pid);
            if (!_memHistory.TryGetValue(p.Pid, out var h)) _memHistory[p.Pid] = h = new();
            h.Add((now, p.PrivateBytes));
            if (h.Count > windowSamples) h.RemoveAt(0);
        }
        foreach (var dead in _memHistory.Keys.Where(k => !alive.Contains(k)).ToList()) _memHistory.Remove(dead);

        var names = processes.ToDictionary(p => p.Pid, p => p.Name);
        var suspects = new List<LeakSuspect>();
        foreach (var (pid, h) in _memHistory)
        {
            if (h.Count < 10) continue;
            var growth = h[^1].bytes - h[0].bytes;
            if (growth < 150L * 1024 * 1024) continue;
            int increases = 0;
            for (int i = 1; i < h.Count; i++) if (h[i].bytes >= h[i - 1].bytes) increases++;
            if (increases < (h.Count - 1) * 0.8) continue;
            var minutes = (h[^1].t - h[0].t).TotalMinutes;
            suspects.Add(new LeakSuspect
            {
                Pid = pid, Name = names.GetValueOrDefault(pid, pid.ToString()), StartBytes = h[0].bytes, CurrentBytes = h[^1].bytes,
                MbPerMinute = minutes > 0 ? growth / 1024.0 / 1024 / minutes : 0,
            });
        }
        var samples = _memHistory.Values.Select(v => v.Count).DefaultIfEmpty(0).Max();
        return (suspects.OrderByDescending(s => s.MbPerMinute).ToList(), samples);
    }

    /// <summary>Encerra processos escolhidos pelo usuário. Processos críticos são recusados.</summary>
    public static (int killed, List<string> errors) Kill(IEnumerable<int> pids, bool graceful = true)
    {
        int killed = 0;
        var errors = new List<string>();
        foreach (var pid in pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (Critical.Contains(p.ProcessName)) { errors.Add($"{p.ProcessName}: processo crítico protegido."); continue; }
                if (graceful && p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow() && p.WaitForExit(3000)) { killed++; continue; }
                p.Kill();
                p.WaitForExit(3000);
                killed++;
                Logger.Change("Processos", $"Processo encerrado pelo usuário: {p.ProcessName} (PID {pid})");
            }
            catch (ArgumentException) { killed++; } // já finalizado
            catch (Exception ex) { errors.Add($"PID {pid}: {ex.Message}"); }
        }
        return (killed, errors);
    }

    /// <summary>
    /// Esvazia a lista de memória "standby" (cache). AVANÇADO: o Windows já libera esse cache automaticamente;
    /// útil apenas em casos específicos (ex.: travadas em jogos com pouca RAM). Requer administrador.
    /// </summary>
    public static (bool ok, string message) PurgeStandbyList()
    {
        if (!AdminHelper.IsAdmin) return (false, "Requer executar o Windows Boost Pro como administrador.");
        if (!Native.EnablePrivilege("SeProfileSingleProcessPrivilege")) return (false, "Não foi possível habilitar o privilégio necessário.");
        int command = 4; // MemoryPurgeStandbyList
        var status = Native.NtSetSystemInformation(80, ref command, sizeof(int));
        var ok = status == 0;
        Logger.Change("RAM", ok ? "Lista standby esvaziada a pedido do usuário." : $"Falha ao esvaziar lista standby (NTSTATUS 0x{status:X8}).");
        return (ok, ok ? "Cache standby liberado." : $"Falha (NTSTATUS 0x{status:X8}).");
    }

    private static long SafeLong(Func<long> f) { try { return f(); } catch { return 0; } }
    private static int SafeInt(Func<int> f) { try { return f(); } catch { return -1; } }
}
