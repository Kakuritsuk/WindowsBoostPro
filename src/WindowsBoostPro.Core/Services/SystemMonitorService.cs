using System.Diagnostics;
using System.Net.NetworkInformation;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public sealed class SystemSnapshot
{
    public DateTime Time { get; init; } = DateTime.Now;
    public double CpuPercent { get; init; }
    public double RamPercent { get; init; }
    public ulong RamUsed { get; init; }
    public ulong RamTotal { get; init; }
    public ulong RamAvailable { get; init; }
    public ulong CommitUsed { get; init; }
    public ulong CommitLimit { get; init; }
    public ulong SystemCache { get; init; }
    public double? DiskActivityPercent { get; init; }
    public double? GpuPercent { get; init; }
    public double? TemperatureC { get; init; }
    public string? TemperatureSource { get; init; }
    public double NetDownBytesPerSec { get; init; }
    public double NetUpBytesPerSec { get; init; }
    public int ProcessCount { get; init; }
    public int ThreadCount { get; init; }
    public TimeSpan Uptime { get; init; }
    public long SystemDriveFree { get; init; }
    public long SystemDriveTotal { get; init; }
    public double SystemDriveUsedPercent => SystemDriveTotal == 0 ? 0 : 100.0 * (SystemDriveTotal - SystemDriveFree) / SystemDriveTotal;
}

/// <summary>Coleta métricas reais do sistema: CPU (GetSystemTimes), RAM (GlobalMemoryStatusEx),
/// disco/GPU/temperatura (contadores de desempenho via WMI) e tráfego de rede (estatísticas das interfaces).</summary>
public sealed class SystemMonitorService
{
    private ulong _prevIdle, _prevKernel, _prevUser;
    private double _lastCpu;
    private long _prevRx, _prevTx;
    private DateTime _prevNetTime = DateTime.MinValue;
    private DateTime _lastSlowSample = DateTime.MinValue;
    private double? _disk, _gpu, _temp;
    private string? _tempSource;
    private bool _gpuSupported = true, _tempSupported = true;
    private Task? _slowTask;

    public SystemSnapshot Sample()
    {
        var cpu = SampleCpu();
        var mem = new Native.MEMORYSTATUSEX();
        Native.GlobalMemoryStatusEx(mem);
        Native.GetPerformanceInfo(out var perf, (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.PERFORMANCE_INFORMATION>());
        var page = (ulong)perf.PageSize;

        var (down, up) = SampleNetwork();

        if ((DateTime.Now - _lastSlowSample).TotalSeconds >= 2 && (_slowTask is null || _slowTask.IsCompleted))
        {
            _lastSlowSample = DateTime.Now;
            _slowTask = Task.Run(SampleSlowCounters);
        }

        long free = 0, total = 0;
        try
        {
            var sys = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            free = sys.AvailableFreeSpace;
            total = sys.TotalSize;
        }
        catch { }

        return new SystemSnapshot
        {
            CpuPercent = cpu,
            RamTotal = mem.ullTotalPhys,
            RamAvailable = mem.ullAvailPhys,
            RamUsed = mem.ullTotalPhys - mem.ullAvailPhys,
            RamPercent = mem.ullTotalPhys == 0 ? 0 : 100.0 * (mem.ullTotalPhys - mem.ullAvailPhys) / mem.ullTotalPhys,
            CommitUsed = (ulong)perf.CommitTotal * page,
            CommitLimit = (ulong)perf.CommitLimit * page,
            SystemCache = (ulong)perf.SystemCache * page,
            DiskActivityPercent = _disk,
            GpuPercent = _gpu,
            TemperatureC = _temp,
            TemperatureSource = _tempSource,
            NetDownBytesPerSec = down,
            NetUpBytesPerSec = up,
            ProcessCount = (int)perf.ProcessCount,
            ThreadCount = (int)perf.ThreadCount,
            Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
            SystemDriveFree = free,
            SystemDriveTotal = total,
        };
    }

    private double SampleCpu()
    {
        if (!Native.GetSystemTimes(out var idle, out var kernel, out var user)) return _lastCpu;
        var i = idle.Value - _prevIdle;
        var k = kernel.Value - _prevKernel;
        var u = user.Value - _prevUser;
        bool first = _prevKernel == 0;
        _prevIdle = idle.Value; _prevKernel = kernel.Value; _prevUser = user.Value;
        var total = k + u;
        if (first || total == 0) return _lastCpu;
        _lastCpu = Math.Clamp((1.0 - (double)i / total) * 100.0, 0, 100);
        return _lastCpu;
    }

    private (double down, double up) SampleNetwork()
    {
        long rx = 0, tx = 0;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var s = ni.GetIPStatistics();
                rx += s.BytesReceived;
                tx += s.BytesSent;
            }
        }
        catch { }

        var now = DateTime.Now;
        double down = 0, up = 0;
        if (_prevNetTime != DateTime.MinValue)
        {
            var secs = (now - _prevNetTime).TotalSeconds;
            if (secs > 0)
            {
                down = Math.Max(0, (rx - _prevRx) / secs);
                up = Math.Max(0, (tx - _prevTx) / secs);
            }
        }
        _prevRx = rx; _prevTx = tx; _prevNetTime = now;
        return (down, up);
    }

    private void SampleSlowCounters()
    {
        // Atividade de disco
        var disk = Wmi.Query("SELECT PercentIdleTime FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk WHERE Name='_Total'");
        if (disk.Count > 0)
        {
            var idle = disk[0].Get<ulong>("PercentIdleTime");
            _disk = Math.Clamp(100.0 - idle, 0, 100);
        }

        // GPU (soma dos motores 3D)
        if (_gpuSupported)
        {
            var eng = Wmi.Query("SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine");
            if (eng.Count == 0) { _gpuSupported = false; _gpu = null; }
            else
            {
                var byType = eng
                    .Select(e => (name: e.Str("Name"), v: (double)e.Get<ulong>("UtilizationPercentage")))
                    .GroupBy(e => e.name.Contains("engtype_", StringComparison.OrdinalIgnoreCase)
                        ? e.name[e.name.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase)..] : "outro")
                    .Select(g => g.Sum(x => x.v));
                _gpu = Math.Clamp(byType.DefaultIfEmpty(0).Max(), 0, 100);
            }
        }

        // Temperatura (zonas térmicas ACPI, quando expostas pelo firmware)
        if (_tempSupported)
        {
            var tz = Wmi.Query("SELECT Name, HighPrecisionTemperature, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            var temps = tz.Select(t =>
            {
                var hp = t.Get<uint>("HighPrecisionTemperature");
                var k = hp > 0 ? hp / 10.0 : t.Get<uint>("Temperature");
                return k > 0 ? k - 273.15 : double.NaN;
            }).Where(c => !double.IsNaN(c) && c > 5 && c < 125).ToList();
            if (temps.Count == 0) { _tempSupported = false; _temp = null; }
            else { _temp = temps.Max(); _tempSource = "Zona térmica ACPI"; }
        }
    }
}

public static class HealthEvaluator
{
    public sealed record HealthResult(int Score, string Label, IReadOnlyList<string> Issues);

    public static HealthResult Evaluate(SystemSnapshot s, SecurityOverview? sec)
    {
        int score = 100;
        var issues = new List<string>();
        if (s.CpuPercent > 90) { score -= 12; issues.Add("CPU acima de 90%"); }
        else if (s.CpuPercent > 75) { score -= 5; }
        if (s.RamPercent > 90) { score -= 20; issues.Add("Memória RAM acima de 90%"); }
        else if (s.RamPercent > 80) { score -= 10; issues.Add("Memória RAM acima de 80%"); }
        var freePct = s.SystemDriveTotal == 0 ? 100 : 100.0 * s.SystemDriveFree / s.SystemDriveTotal;
        if (freePct < 10) { score -= 20; issues.Add("Menos de 10% livre na unidade do sistema"); }
        else if (freePct < 20) { score -= 8; issues.Add("Menos de 20% livre na unidade do sistema"); }
        if (s.TemperatureC is > 90) { score -= 10; issues.Add("Temperatura elevada"); }
        if (s.Uptime.TotalDays > 14) { score -= 5; issues.Add("Sistema ligado há mais de 14 dias sem reiniciar"); }
        if (sec is not null)
        {
            if (!sec.AntivirusActive) { score -= 25; issues.Add("Proteção antivírus desativada"); }
            if (!sec.FirewallActive) { score -= 15; issues.Add("Firewall desativado"); }
        }
        score = Math.Clamp(score, 0, 100);
        var label = score >= 85 ? "Excelente" : score >= 70 ? "Bom" : score >= 50 ? "Atenção" : "Crítico";
        return new HealthResult(score, label, issues);
    }
}
