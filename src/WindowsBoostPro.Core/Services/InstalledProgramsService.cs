using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public sealed class InstalledProgram
{
    public string Name { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public DateTime? InstallDate { get; init; }
    public long SizeBytes { get; init; }
    public string InstallLocation { get; init; } = "";
    public string UninstallString { get; init; } = "";
    public string Scope { get; init; } = "";
    public DateTime? LastUsed { get; set; }
    public int RunCount { get; set; }
    public string SizeText => SizeBytes > 0 ? Fmt.Bytes(SizeBytes) : "—";
    public string InstallDateText => InstallDate?.ToString("dd/MM/yyyy") ?? "—";
    public string UsageText => LastUsed is null
        ? (string.IsNullOrEmpty(InstallLocation) ? "Sem dados" : "Sem registro de uso")
        : $"{LastUsed:dd/MM/yyyy} ({(int)(DateTime.Now - LastUsed.Value).TotalDays} dias)";
    public bool IsRarelyUsed => !string.IsNullOrEmpty(InstallLocation) && (LastUsed is null || (DateTime.Now - LastUsed.Value).TotalDays > 90)
                                && (InstallDate is null || (DateTime.Now - InstallDate.Value).TotalDays > 30);
}

/// <summary>Programas instalados (chaves Uninstall) com dados reais de uso (UserAssist do Explorer).</summary>
public sealed class InstalledProgramsService
{
    private static readonly (RegistryHive hive, RegistryView view, string scope)[] Sources =
    {
        (RegistryHive.LocalMachine, RegistryView.Registry64, "Todos (64 bits)"),
        (RegistryHive.LocalMachine, RegistryView.Registry32, "Todos (32 bits)"),
        (RegistryHive.CurrentUser, RegistryView.Registry64, "Usuário atual"),
    };

    public List<InstalledProgram> GetPrograms()
    {
        var list = new List<InstalledProgram>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view, scope) in Sources)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var un = baseKey.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                if (un is null) continue;
                foreach (var sub in un.GetSubKeyNames())
                {
                    using var k = un.OpenSubKey(sub);
                    if (k is null) continue;
                    var name = k.GetValue("DisplayName")?.ToString();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    if (k.GetValue("ParentKeyName") is not null) continue;
                    if (!names.Add(name + "|" + k.GetValue("DisplayVersion"))) continue;
                    DateTime? date = null;
                    var d = k.GetValue("InstallDate")?.ToString();
                    if (d is { Length: 8 } && DateTime.TryParseExact(d, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var dt)) date = dt;
                    long size = k.GetValue("EstimatedSize") is int kb ? kb * 1024L : 0;
                    list.Add(new InstalledProgram
                    {
                        Name = name.Trim(),
                        Publisher = k.GetValue("Publisher")?.ToString()?.Trim() ?? "",
                        Version = k.GetValue("DisplayVersion")?.ToString() ?? "",
                        InstallDate = date,
                        SizeBytes = size,
                        InstallLocation = (k.GetValue("InstallLocation")?.ToString() ?? "").Trim().Trim('"'),
                        UninstallString = k.GetValue("UninstallString")?.ToString() ?? "",
                        Scope = scope,
                    });
                }
            }
            catch (Exception ex) { Logger.Warn("Programas", ex.Message); }
        }

        var usage = ReadUserAssist();
        foreach (var p in list.Where(p => p.InstallLocation.Length > 3))
        {
            var loc = p.InstallLocation.TrimEnd('\\') + "\\";
            var hits = usage.Where(u => u.Key.StartsWith(loc, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) continue;
            p.LastUsed = hits.Max(h => h.Value.last);
            p.RunCount = hits.Sum(h => h.Value.count);
        }
        return list.OrderBy(p => p.Name).ToList();
    }

    /// <summary>Lê o histórico de execução de programas que o próprio Explorer mantém (UserAssist, codificado em ROT13).</summary>
    public static Dictionary<string, (int count, DateTime last)> ReadUserAssist()
    {
        var result = new Dictionary<string, (int, DateTime)>(StringComparer.OrdinalIgnoreCase);
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            ["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = Environment.GetFolderPath(Environment.SpecialFolder.System),
            ["{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}"] = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
        };
        try
        {
            using var ua = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist");
            if (ua is null) return result;
            foreach (var guid in ua.GetSubKeyNames())
            {
                using var count = ua.OpenSubKey(guid + @"\Count");
                if (count is null) continue;
                foreach (var enc in count.GetValueNames())
                {
                    if (count.GetValue(enc) is not byte[] data || data.Length < 68) continue;
                    var path = Rot13(enc);
                    foreach (var (g, real) in folders)
                        if (path.StartsWith(g, StringComparison.OrdinalIgnoreCase)) { path = real + path[g.Length..]; break; }
                    var runs = BitConverter.ToInt32(data, 4);
                    var ft = BitConverter.ToInt64(data, 60);
                    if (ft <= 0) continue;
                    DateTime last;
                    try { last = DateTime.FromFileTime(ft); } catch { continue; }
                    if (result.TryGetValue(path, out var prev)) result[path] = (prev.Item1 + runs, last > prev.Item2 ? last : prev.Item2);
                    else result[path] = (runs, last);
                }
            }
        }
        catch (Exception ex) { Logger.Warn("Programas", "UserAssist: " + ex.Message); }
        return result;
    }

    private static string Rot13(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            sb.Append(c switch
            {
                >= 'a' and <= 'z' => (char)('a' + (c - 'a' + 13) % 26),
                >= 'A' and <= 'Z' => (char)('A' + (c - 'A' + 13) % 26),
                _ => c,
            });
        return sb.ToString();
    }

    /// <summary>Abre o desinstalador oficial do programa (o próprio desinstalador conduz o processo).</summary>
    public static bool LaunchUninstaller(InstalledProgram p, out string error)
    {
        error = "";
        var cmd = p.UninstallString.Trim();
        if (string.IsNullOrEmpty(cmd)) { error = "Programa sem desinstalador registrado."; return false; }
        try
        {
            string file, args;
            if (cmd.StartsWith('"'))
            {
                var end = cmd.IndexOf('"', 1);
                file = cmd[1..end];
                args = cmd[(end + 1)..].Trim();
            }
            else if (cmd.StartsWith("MsiExec", StringComparison.OrdinalIgnoreCase))
            {
                file = "msiexec.exe";
                args = cmd[(cmd.IndexOf(' ') + 1)..].Replace("/I{", "/X{", StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                var idx = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                file = idx > 0 ? cmd[..(idx + 4)] : cmd;
                args = idx > 0 ? cmd[(idx + 4)..].Trim() : "";
            }
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
            Logger.Change("Programas", $"Desinstalador iniciado pelo usuário: {p.Name}");
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }
}
