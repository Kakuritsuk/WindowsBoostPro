using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public sealed class WindowsVersionInfo
{
    public string ProductName { get; init; } = "";
    public string DisplayVersion { get; init; } = "";
    public string Edition { get; init; } = "";
    public int Build { get; init; }
    public int Ubr { get; init; }
    public bool IsWindows11 => Build >= 22000;
    public bool IsSupported => Build >= 10240;
    public string Architecture { get; init; } = "";
    public DateTime? InstallDate { get; init; }
    public DateTime? LastBoot { get; init; }
    public string FullBuild => $"{Build}.{Ubr}";
    public string FriendlyName => $"{ProductName} {DisplayVersion} (build {FullBuild})";
    public string Limitations => !IsSupported
        ? "Versão do Windows não suportada: algumas funções podem falhar."
        : IsWindows11
            ? "Windows 11: todas as funções disponíveis."
            : "Windows 10: aplicativos em segundo plano são controlados globalmente; algumas opções de privacidade por app podem variar.";
}

public sealed class HardwareItem
{
    public string Category { get; init; } = "";
    public string Name { get; init; } = "";
    public string Value { get; init; } = "";
}

public sealed class BootInfo
{
    public double? LastBootMs { get; init; }
    public double? MainPathMs { get; init; }
    public double? PostBootMs { get; init; }
    public DateTime? When { get; init; }
    public List<(DateTime when, double ms)> History { get; init; } = new();
    public Dictionary<string, double> AppDegradationMs { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string? Unavailable { get; init; }
}

public sealed class SystemInfoService
{
    private const string NtKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    public WindowsVersionInfo GetWindowsVersion()
    {
        int build = int.TryParse(RegistryHelper.ReadString("HKLM", NtKey, "CurrentBuildNumber"), out var b) ? b : Environment.OSVersion.Version.Build;
        var product = RegistryHelper.ReadString("HKLM", NtKey, "ProductName") ?? "Windows";
        if (build >= 22000) product = product.Replace("Windows 10", "Windows 11");
        DateTime? install = null;
        var installSec = RegistryHelper.Read("HKLM", NtKey, "InstallDate");
        if (installSec is int s && s > 0) install = DateTimeOffset.FromUnixTimeSeconds((uint)s).LocalDateTime;
        return new WindowsVersionInfo
        {
            ProductName = product,
            DisplayVersion = RegistryHelper.ReadString("HKLM", NtKey, "DisplayVersion") ?? RegistryHelper.ReadString("HKLM", NtKey, "ReleaseId") ?? "",
            Edition = RegistryHelper.ReadString("HKLM", NtKey, "EditionID") ?? "",
            Build = build,
            Ubr = RegistryHelper.ReadInt("HKLM", NtKey, "UBR") ?? 0,
            Architecture = RuntimeInformation.OSArchitecture.ToString(),
            InstallDate = install,
            LastBoot = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64),
        };
    }

    public List<HardwareItem> GetHardware()
    {
        var list = new List<HardwareItem>();
        void Add(string cat, string name, string value) { if (!string.IsNullOrWhiteSpace(value)) list.Add(new HardwareItem { Category = cat, Name = name, Value = value }); }

        foreach (var cpu in Wmi.Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, L2CacheSize, L3CacheSize, SocketDesignation FROM Win32_Processor"))
        {
            Add("Processador", "Modelo", cpu.Str("Name"));
            Add("Processador", "Núcleos / Threads", $"{cpu.Str("NumberOfCores")} / {cpu.Str("NumberOfLogicalProcessors")}");
            Add("Processador", "Clock máximo", $"{cpu.Str("MaxClockSpeed")} MHz");
            Add("Processador", "Cache L2 / L3", $"{cpu.Get<uint>("L2CacheSize") / 1024.0:0.#} MB / {cpu.Get<uint>("L3CacheSize") / 1024.0:0.#} MB");
            Add("Processador", "Soquete", cpu.Str("SocketDesignation"));
        }

        var mem = new Native.MEMORYSTATUSEX();
        Native.GlobalMemoryStatusEx(mem);
        Add("Memória", "Total utilizável", Fmt.Bytes(mem.ullTotalPhys));
        int slot = 0;
        foreach (var m in Wmi.Query("SELECT Capacity, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber, DeviceLocator, SMBIOSMemoryType FROM Win32_PhysicalMemory"))
        {
            slot++;
            var speed = m.Get<uint>("ConfiguredClockSpeed") > 0 ? m.Get<uint>("ConfiguredClockSpeed") : m.Get<uint>("Speed");
            var type = m.Get<uint>("SMBIOSMemoryType") switch { 24 => "DDR3", 26 => "DDR4", 34 => "DDR5", 30 => "LPDDR4", 35 => "LPDDR5", _ => "" };
            Add("Memória", $"Módulo {slot} ({m.Str("DeviceLocator")})",
                $"{Fmt.Bytes(m.Get<ulong>("Capacity"))} {type} {speed} MHz — {m.Str("Manufacturer")} {m.Str("PartNumber")}".Trim());
        }

        foreach (var g in Wmi.Query("SELECT Name, DriverVersion, AdapterRAM, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController"))
        {
            Add("Vídeo", "GPU", g.Str("Name"));
            Add("Vídeo", "Driver", g.Str("DriverVersion"));
            if (g.Get<uint>("CurrentHorizontalResolution") > 0)
                Add("Vídeo", "Resolução", $"{g.Str("CurrentHorizontalResolution")} x {g.Str("CurrentVerticalResolution")} @ {g.Str("CurrentRefreshRate")} Hz");
        }

        foreach (var bb in Wmi.Query("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
            Add("Placa-mãe", "Modelo", $"{bb.Str("Manufacturer")} {bb.Str("Product")}");
        foreach (var bios in Wmi.Query("SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS"))
            Add("Placa-mãe", "BIOS/UEFI", $"{bios.Str("Manufacturer")} {bios.Str("SMBIOSBIOSVersion")}");
        foreach (var cs in Wmi.Query("SELECT Manufacturer, Model, SystemType FROM Win32_ComputerSystem"))
            Add("Sistema", "Fabricante / Modelo", $"{cs.Str("Manufacturer")} {cs.Str("Model")}");

        foreach (var d in Wmi.Query("SELECT FriendlyName, MediaType, BusType, Size, HealthStatus FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage"))
        {
            var media = d.Get<ushort>("MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "Desconhecido" };
            var bus = d.Get<ushort>("BusType") switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 8 => "RAID", 10 => "SAS", _ => "" };
            var health = d.Get<ushort>("HealthStatus") switch { 0 => "Saudável", 1 => "Aviso", 2 => "Não saudável", _ => "Desconhecido" };
            Add("Armazenamento", d.Str("FriendlyName"), $"{Fmt.Bytes(d.Get<ulong>("Size"))} • {media} {bus} • {health}");
        }

        foreach (var n in Wmi.Query("SELECT Name, Speed, NetConnectionStatus FROM Win32_NetworkAdapter WHERE PhysicalAdapter=True"))
            Add("Rede", n.Str("Name"), n.Get<ulong>("Speed") > 0 ? $"{n.Get<ulong>("Speed") / 1_000_000} Mbps" : "Desconectado");

        foreach (var a in Wmi.Query("SELECT Name FROM Win32_SoundDevice"))
            Add("Áudio", "Dispositivo", a.Str("Name"));

        foreach (var bat in Wmi.Query("SELECT Name, EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery"))
            Add("Bateria", bat.Str("Name"), $"{bat.Str("EstimatedChargeRemaining")}%");

        return list;
    }

    /// <summary>Lê o tempo de inicialização registrado pelo Windows (Diagnostics-Performance, evento 100)
    /// e o atraso causado por aplicativos (evento 101). Requer administrador.</summary>
    public BootInfo GetBootInfo()
    {
        const string logName = "Microsoft-Windows-Diagnostics-Performance/Operational";
        try
        {
            var history = new List<(DateTime, double)>();
            double? boot = null, main = null, post = null;
            DateTime? when = null;
            var q = new EventLogQuery(logName, PathType.LogName, "*[System[(EventID=100)]]") { ReverseDirection = true };
            using (var reader = new EventLogReader(q))
            {
                for (int i = 0; i < 10 && reader.ReadEvent() is { } ev; i++)
                {
                    using (ev)
                    {
                        var data = ParseData(ev.ToXml());
                        if (!data.TryGetValue("BootTime", out var bt)) continue;
                        history.Add((ev.TimeCreated ?? DateTime.MinValue, bt));
                        if (boot is null)
                        {
                            boot = bt;
                            main = data.GetValueOrDefault("MainPathBootTime");
                            post = data.GetValueOrDefault("BootPostBootTime");
                            when = ev.TimeCreated;
                        }
                    }
                }
            }

            var apps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var q2 = new EventLogQuery(logName, PathType.LogName, "*[System[(EventID=101)]]") { ReverseDirection = true };
            using (var reader = new EventLogReader(q2))
            {
                for (int i = 0; i < 200 && reader.ReadEvent() is { } ev; i++)
                {
                    using (ev)
                    {
                        var x = XDocument.Parse(ev.ToXml());
                        var d = x.Descendants().Where(e => e.Name.LocalName == "Data")
                            .ToDictionary(e => (string?)e.Attribute("Name") ?? "", e => e.Value);
                        if (d.TryGetValue("Name", out var name) && double.TryParse(d.GetValueOrDefault("DegradationTime"), out var deg))
                        {
                            var key = Path.GetFileName(name);
                            if (!apps.ContainsKey(key)) apps[key] = deg;
                        }
                    }
                }
            }

            return new BootInfo { LastBootMs = boot, MainPathMs = main, PostBootMs = post, When = when, History = history, AppDegradationMs = apps };
        }
        catch (UnauthorizedAccessException)
        {
            return new BootInfo { Unavailable = "Requer administrador para ler o log de desempenho de inicialização." };
        }
        catch (Exception ex)
        {
            return new BootInfo { Unavailable = "Indisponível: " + ex.Message };
        }
    }

    private static Dictionary<string, double> ParseData(string xml)
    {
        var x = XDocument.Parse(xml);
        var dict = new Dictionary<string, double>();
        foreach (var e in x.Descendants().Where(e => e.Name.LocalName == "Data"))
        {
            var n = (string?)e.Attribute("Name");
            if (n is not null && double.TryParse(e.Value, out var v)) dict[n] = v;
        }
        return dict;
    }

    public static bool IsOnBattery(out bool hasBattery)
    {
        hasBattery = false;
        if (!Native.GetSystemPowerStatus(out var s)) return false;
        hasBattery = s.BatteryFlag != 128 && s.BatteryFlag != 255;
        return s.ACLineStatus == 0;
    }
}
