using System.Management;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace WindowsBoostPro.Core.Infrastructure;

/// <summary>Persistência simples em JSON (gravação atômica).</summary>
public static class JsonStore
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static T Load<T>(string name) where T : new()
    {
        var path = Path.Combine(AppPaths.Data, name);
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? new T();
        }
        catch (Exception ex) { Logger.Error("JsonStore", $"Falha ao ler {name}", ex); }
        return new T();
    }

    public static void Save<T>(string name, T value)
    {
        var path = Path.Combine(AppPaths.Data, name);
        try
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
            File.Move(tmp, path, true);
        }
        catch (Exception ex) { Logger.Error("JsonStore", $"Falha ao gravar {name}", ex); }
    }
}

/// <summary>Consultas WMI tolerantes a falhas.</summary>
public static class Wmi
{
    public static List<ManagementBaseObject> Query(string query, string scope = @"root\cimv2", int timeoutSeconds = 15)
    {
        var list = new List<ManagementBaseObject>();
        try
        {
            var options = new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(timeoutSeconds), ReturnImmediately = true };
            using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(query), options);
            foreach (var o in searcher.Get()) list.Add(o);
        }
        catch (Exception ex) { Logger.Warn("WMI", $"{scope} :: {query} -> {ex.Message}"); }
        return list;
    }

    public static T? Get<T>(this ManagementBaseObject o, string prop)
    {
        try
        {
            var v = o[prop];
            if (v is null) return default;
            if (v is T t) return t;
            return (T)Convert.ChangeType(v, typeof(T));
        }
        catch { return default; }
    }

    public static string Str(this ManagementBaseObject o, string prop) => o.Get<object>(prop)?.ToString()?.Trim() ?? string.Empty;
}

public static class RegistryHelper
{
    public static RegistryKey Base(RegistryHive hive) => RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);

    public static RegistryHive ParseHive(string hive) => hive.ToUpperInvariant() switch
    {
        "HKCU" or "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
        "HKLM" or "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
        _ => throw new ArgumentException("Hive não suportada: " + hive),
    };

    public static object? Read(string hive, string subKey, string name)
    {
        try
        {
            using var k = Base(ParseHive(hive)).OpenSubKey(subKey);
            return k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }
        catch { return null; }
    }

    public static int? ReadInt(string hive, string subKey, string name)
    {
        var v = Read(hive, subKey, name);
        return v switch
        {
            int i => i,
            long l => (int)l,
            string s when int.TryParse(s, out var p) => p,
            _ => null,
        };
    }

    public static string? ReadString(string hive, string subKey, string name) => Read(hive, subKey, name)?.ToString();
}

public static class Fmt
{
    public static string Bytes(double bytes)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        double v = Math.Abs(bytes);
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return $"{(bytes < 0 ? "-" : "")}{v:0.##} {u[i]}";
    }

    public static string BitRate(double bytesPerSecond)
    {
        var bits = bytesPerSecond * 8;
        if (bits >= 1_000_000_000) return $"{bits / 1_000_000_000:0.00} Gbps";
        if (bits >= 1_000_000) return $"{bits / 1_000_000:0.0} Mbps";
        if (bits >= 1_000) return $"{bits / 1_000:0} Kbps";
        return $"{bits:0} bps";
    }

    public static string Duration(TimeSpan t)
    {
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays}d {t.Hours}h {t.Minutes}m";
        if (t.TotalHours >= 1) return $"{t.Hours}h {t.Minutes}m";
        return $"{t.Minutes}m {t.Seconds}s";
    }
}
