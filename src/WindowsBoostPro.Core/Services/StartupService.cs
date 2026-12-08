using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Win32;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public sealed class StartupEntry : INotifyPropertyChanged
{
    private bool _enabled;
    public string Name { get; init; } = "";
    public string Command { get; init; } = "";
    public string ExecutablePath { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Description { get; init; } = "";
    public string Location { get; init; } = "";
    public string Hive { get; init; } = "HKCU";
    public string ApprovedKey { get; init; } = "";
    public string ApprovedValueName { get; init; } = "";
    public bool RequiresAdmin => Hive == "HKLM";
    public bool FileExists => File.Exists(ExecutablePath);
    public string Impact { get; set; } = "Não medido";
    public double? ImpactMs { get; set; }
    public bool IsMicrosoft => Publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

    public bool Enabled
    {
        get => _enabled;
        set { if (_enabled != value) { _enabled = value; OnChanged(); OnChanged(nameof(StatusText)); } }
    }
    public string StatusText => Enabled ? "Ativado" : "Desativado";
    /// <summary>Reenvia o estado à interface (ex.: quando o usuário cancela a alteração).</summary>
    public void NotifyEnabled() => OnChanged(nameof(Enabled));

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>
/// Gerenciador de inicialização. Usa o mesmo mecanismo do Gerenciador de Tarefas (chaves StartupApproved),
/// portanto desativar NÃO exclui a entrada e é totalmente reversível.
/// </summary>
public sealed class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedBase = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    public List<StartupEntry> GetEntries()
    {
        var list = new List<StartupEntry>();
        ReadRun(list, "HKCU", RunKey, "Registro (usuário)", $@"{ApprovedBase}\Run");
        ReadRun(list, "HKLM", RunKey, "Registro (todos os usuários)", $@"{ApprovedBase}\Run");
        ReadRun(list, "HKLM", Run32Key, "Registro 32 bits (todos)", $@"{ApprovedBase}\Run32");
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "HKCU", "Pasta Inicializar (usuário)");
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "HKLM", "Pasta Inicializar (todos)");
        return list.OrderByDescending(e => e.Enabled).ThenBy(e => e.Name).ToList();
    }

    private static void ReadRun(List<StartupEntry> list, string hive, string key, string location, string approvedKey)
    {
        try
        {
            using var k = RegistryHelper.Base(RegistryHelper.ParseHive(hive)).OpenSubKey(key);
            if (k is null) return;
            foreach (var name in k.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var cmd = k.GetValue(name)?.ToString() ?? "";
                var exe = ExtractExecutable(cmd);
                list.Add(Build(name, cmd, exe, hive, location, approvedKey, name));
            }
        }
        catch (Exception ex) { Logger.Warn("Inicialização", $"{hive}\\{key}: {ex.Message}"); }
    }

    private static void ReadFolder(List<StartupEntry> list, string folder, string hive, string location)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        foreach (var file in Directory.GetFiles(folder))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            var target = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ResolveShortcut(file) ?? file : file;
            list.Add(Build(Path.GetFileNameWithoutExtension(file), file, target, hive, location, $@"{ApprovedBase}\StartupFolder", fileName));
        }
    }

    private static StartupEntry Build(string name, string cmd, string exe, string hive, string location, string approvedKey, string approvedValue)
    {
        string publisher = "", desc = "";
        try
        {
            if (File.Exists(exe))
            {
                var vi = FileVersionInfo.GetVersionInfo(exe);
                publisher = vi.CompanyName ?? "";
                desc = vi.FileDescription ?? "";
            }
        }
        catch { }
        return new StartupEntry
        {
            Name = string.IsNullOrWhiteSpace(desc) ? name : $"{name}",
            Command = cmd, ExecutablePath = exe, Publisher = string.IsNullOrWhiteSpace(publisher) ? "Desconhecido" : publisher.Trim(),
            Description = desc, Location = location, Hive = hive, ApprovedKey = approvedKey, ApprovedValueName = approvedValue,
            Enabled = IsApproved(hive, approvedKey, approvedValue),
        };
    }

    private static bool IsApproved(string hive, string key, string value)
    {
        var data = RegistryHelper.Read(hive, key, value) as byte[];
        return data is null || data.Length == 0 || (data[0] & 1) == 0;
    }

    public static string ExtractExecutable(string command)
    {
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.StartsWith('"'))
        {
            var end = c.IndexOf('"', 1);
            return end > 0 ? c[1..end] : c.Trim('"');
        }
        var idx = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (idx > 0) return c[..(idx + 4)];
        return c.Split(' ')[0];
    }

    private static string? ResolveShortcut(string lnk)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null) return null;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic sc = shell.CreateShortcut(lnk);
            string target = sc.TargetPath;
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        catch { return null; }
    }

    /// <summary>Ativa/desativa exatamente como o Gerenciador de Tarefas (byte 0x02 = ativado, 0x03 = desativado).</summary>
    public async Task<bool> SetEnabledAsync(StartupEntry entry, bool enabled)
    {
        var data = new byte[12];
        data[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled)
        {
            var ft = BitConverter.GetBytes(DateTime.Now.ToFileTimeUtc());
            Array.Copy(ft, 0, data, 4, 8);
        }
        var ok = await ChangeTracker.Current.SetRegistryValueAsync(entry.Hive, entry.ApprovedKey, entry.ApprovedValueName, data,
            RegistryValueKind.Binary, "Inicialização", $"{(enabled ? "Reativado" : "Desativado")} na inicialização: {entry.Name}");
        if (ok) entry.Enabled = enabled;
        return ok;
    }

    public void ApplyBootImpact(IEnumerable<StartupEntry> entries, BootInfo boot)
    {
        foreach (var e in entries)
        {
            var file = Path.GetFileName(e.ExecutablePath);
            if (boot.AppDegradationMs.TryGetValue(file, out var ms))
            {
                e.ImpactMs = ms;
                e.Impact = ms >= 3000 ? $"Alto ({ms / 1000:0.0}s)" : ms >= 1000 ? $"Médio ({ms / 1000:0.0}s)" : $"Baixo ({ms:0} ms)";
            }
            else if (boot.Unavailable is not null) e.Impact = "Requer admin";
            else e.Impact = "Sem atraso registrado";
        }
    }

    public static void OpenFileLocation(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(Path.GetDirectoryName(path))) Process.Start("explorer.exe", $"\"{Path.GetDirectoryName(path)}\"");
        }
        catch (Exception ex) { Logger.Warn("Inicialização", ex.Message); }
    }
}
