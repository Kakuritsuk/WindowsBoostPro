using Microsoft.Win32;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public enum ChangeKind { Registry, ServiceStartType, Dns, PowerScheme, TcpGlobal, ProcessClosed, Informational }

public sealed class ChangeRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime Time { get; set; } = DateTime.Now;
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";
    public ChangeKind Kind { get; set; }
    public Dictionary<string, string?> Data { get; set; } = new();
    public bool Undone { get; set; }
    public DateTime? UndoneAt { get; set; }
    public bool CanUndo => !Undone && Kind is not (ChangeKind.Informational or ChangeKind.ProcessClosed);
    public string StatusText => Undone ? "Desfeita" : CanUndo ? "Ativa" : "Registrada";
}

public sealed class ChangeLog
{
    public List<ChangeRecord> Changes { get; set; } = new();
}

/// <summary>
/// Sistema de restauração: toda alteração feita pelo app é registrada aqui junto com o valor anterior,
/// com backup .reg da chave antes da modificação, e pode ser desfeita individualmente ou em lote.
/// </summary>
public sealed class ChangeTracker
{
    public static ChangeTracker Current { get; } = new();
    private const string FileName = "changes.json";
    private readonly object _sync = new();
    private readonly ChangeLog _log;

    public event Action? Changed;

    private ChangeTracker() => _log = JsonStore.Load<ChangeLog>(FileName);

    public IReadOnlyList<ChangeRecord> All
    {
        get { lock (_sync) return _log.Changes.OrderByDescending(c => c.Time).ToList(); }
    }

    public void Record(ChangeRecord record)
    {
        lock (_sync)
        {
            _log.Changes.Add(record);
            JsonStore.Save(FileName, _log);
        }
        Logger.Change(record.Category, record.Description);
        Changed?.Invoke();
    }

    private void Persist()
    {
        lock (_sync) JsonStore.Save(FileName, _log);
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ Registro

    /// <summary>Altera um valor do registro guardando o valor anterior para desfazer. HKLM sem admin usa reg.exe elevado.</summary>
    public async Task<bool> SetRegistryValueAsync(string hive, string subKey, string name, object value,
        RegistryValueKind kind, string category, string description)
    {
        var old = ReadRaw(hive, subKey, name);
        await BackupKeyAsync(hive, subKey).ConfigureAwait(false);

        bool ok = await WriteRegistryAsync(hive, subKey, name, value, kind).ConfigureAwait(false);
        if (!ok) return false;

        Record(new ChangeRecord
        {
            Category = category,
            Description = description,
            Kind = ChangeKind.Registry,
            Data = new()
            {
                ["hive"] = hive, ["key"] = subKey, ["name"] = name,
                ["oldExists"] = old.exists ? "1" : "0",
                ["oldKind"] = old.kind.ToString(),
                ["oldData"] = old.data,
                ["newData"] = Serialize(value, kind),
            },
        });
        return true;
    }

    private static (bool exists, RegistryValueKind kind, string? data) ReadRaw(string hive, string subKey, string name)
    {
        try
        {
            using var k = RegistryHelper.Base(RegistryHelper.ParseHive(hive)).OpenSubKey(subKey);
            if (k is null || !k.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) return (false, RegistryValueKind.Unknown, null);
            var kind = k.GetValueKind(name);
            var v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return (true, kind, v is null ? null : Serialize(v, kind));
        }
        catch { return (false, RegistryValueKind.Unknown, null); }
    }

    private static string Serialize(object v, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.Binary => Convert.ToHexString((byte[])v),
        RegistryValueKind.MultiString => string.Join("\u001f", (string[])v),
        _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "",
    };

    private static object Deserialize(string data, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.DWord => unchecked((int)long.Parse(data)),
        RegistryValueKind.QWord => long.Parse(data),
        RegistryValueKind.Binary => Convert.FromHexString(data),
        RegistryValueKind.MultiString => data.Split('\u001f'),
        _ => data,
    };

    private static async Task<bool> WriteRegistryAsync(string hive, string subKey, string name, object value, RegistryValueKind kind)
    {
        try
        {
            using var k = RegistryHelper.Base(RegistryHelper.ParseHive(hive)).CreateSubKey(subKey, true);
            k.SetValue(name, value, kind);
            return true;
        }
        catch (UnauthorizedAccessException) when (hive == "HKLM" && !AdminHelper.IsAdmin)
        {
            var type = kind switch
            {
                RegistryValueKind.DWord => "REG_DWORD",
                RegistryValueKind.QWord => "REG_QWORD",
                RegistryValueKind.Binary => "REG_BINARY",
                RegistryValueKind.ExpandString => "REG_EXPAND_SZ",
                RegistryValueKind.MultiString => "REG_MULTI_SZ",
                _ => "REG_SZ",
            };
            var data = kind == RegistryValueKind.MultiString ? string.Join("\\0", (string[])value) : Serialize(value, kind);
            var r = await CommandRunner.RunElevatedAsync("reg.exe",
                $"add \"HKLM\\{subKey}\" /v \"{name}\" /t {type} /d \"{data}\" /f").ConfigureAwait(false);
            if (!r.Success) Logger.Warn("Registro", $"Falha ao gravar HKLM\\{subKey}\\{name}: {r.Output.Trim()}");
            return r.Success;
        }
        catch (Exception ex)
        {
            Logger.Error("Registro", $"Falha ao gravar {hive}\\{subKey}\\{name}", ex);
            return false;
        }
    }

    private static async Task<bool> DeleteRegistryValueAsync(string hive, string subKey, string name)
    {
        try
        {
            using var k = RegistryHelper.Base(RegistryHelper.ParseHive(hive)).OpenSubKey(subKey, true);
            k?.DeleteValue(name, false);
            return true;
        }
        catch (UnauthorizedAccessException) when (hive == "HKLM" && !AdminHelper.IsAdmin)
        {
            var r = await CommandRunner.RunElevatedAsync("reg.exe", $"delete \"HKLM\\{subKey}\" /v \"{name}\" /f").ConfigureAwait(false);
            return r.Success;
        }
        catch (Exception ex)
        {
            Logger.Error("Registro", $"Falha ao excluir {hive}\\{subKey}\\{name}", ex);
            return false;
        }
    }

    /// <summary>Exporta a chave para um arquivo .reg em %LocalAppData%\WindowsBoostPro\backups antes de modificá-la.</summary>
    public static async Task BackupKeyAsync(string hive, string subKey)
    {
        try
        {
            var safe = string.Concat($"{hive}_{subKey}".Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '\\' ? '_' : c));
            if (safe.Length > 120) safe = safe[..120];
            var file = Path.Combine(AppPaths.Backups, $"{DateTime.Now:yyyyMMdd_HHmmss}_{safe}.reg");
            using (var test = RegistryHelper.Base(RegistryHelper.ParseHive(hive)).OpenSubKey(subKey))
                if (test is null) return; // chave ainda não existe: nada a exportar
            await CommandRunner.RunAsync("reg.exe", $"export \"{hive}\\{subKey}\" \"{file}\" /y", TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        }
        catch (Exception ex) { Logger.Warn("Backup", "Não foi possível exportar a chave: " + ex.Message); }
    }

    // ------------------------------------------------------------------ Desfazer

    public async Task<(bool ok, string message)> UndoAsync(ChangeRecord rec)
    {
        if (!rec.CanUndo) return (false, "Esta alteração não pode ser desfeita automaticamente.");
        bool ok;
        string msg;
        try
        {
            switch (rec.Kind)
            {
                case ChangeKind.Registry:
                {
                    var hive = rec.Data["hive"]!;
                    var key = rec.Data["key"]!;
                    var name = rec.Data["name"]!;
                    if (rec.Data["oldExists"] == "1")
                    {
                        var kind = Enum.Parse<RegistryValueKind>(rec.Data["oldKind"]!);
                        ok = await WriteRegistryAsync(hive, key, name, Deserialize(rec.Data["oldData"] ?? "", kind), kind);
                    }
                    else ok = await DeleteRegistryValueAsync(hive, key, name);
                    msg = ok ? "Valor do registro restaurado." : "Falha ao restaurar o registro.";
                    break;
                }
                case ChangeKind.ServiceStartType:
                {
                    var r = await CommandRunner.RunElevatedAsync("sc.exe", $"config \"{rec.Data["service"]}\" start= {rec.Data["oldStart"]}");
                    ok = r.Success; msg = ok ? "Tipo de inicialização do serviço restaurado." : r.Output.Trim();
                    break;
                }
                case ChangeKind.Dns:
                {
                    // Não usa o ifIndex gravado: ele muda após reiniciar e pode apontar para outro adaptador.
                    rec.Data.TryGetValue("adapterId", out var adapterId);
                    rec.Data.TryGetValue("adapter", out var adapterName);
                    if (NetworkService.ResolveIfIndex(adapterId, adapterName) is not int idx)
                    {
                        ok = false; msg = $"Adaptador '{adapterName}' não encontrado; o DNS não foi alterado.";
                        break;
                    }
                    // Registros antigos podem conter caracteres nulos vindos do registro do Windows: só IPs válidos são restaurados.
                    var old = NetworkService.ParseDnsList(rec.Data["oldServers"]);
                    var r = await CommandRunner.RunPowerShellElevatedAsync(NetworkService.BuildDnsScript(idx, old));
                    ok = r.Success; msg = ok ? "Configuração de DNS restaurada." : r.Output.Trim();
                    break;
                }
                case ChangeKind.PowerScheme:
                {
                    var r = await CommandRunner.RunAsync("powercfg.exe", $"/setactive {rec.Data["oldScheme"]}");
                    ok = r.Success; msg = ok ? "Plano de energia anterior restaurado." : r.Output.Trim();
                    break;
                }
                case ChangeKind.TcpGlobal:
                {
                    var r = await CommandRunner.RunElevatedAsync("netsh.exe", $"int tcp set global {rec.Data["param"]}={rec.Data["oldValue"]}");
                    ok = r.Success; msg = ok ? "Parâmetro TCP restaurado." : r.Output.Trim();
                    break;
                }
                default:
                    return (false, "Tipo de alteração sem rotina de restauração.");
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Restauração", "Falha ao desfazer alteração", ex);
            return (false, ex.Message);
        }

        if (ok)
        {
            rec.Undone = true;
            rec.UndoneAt = DateTime.Now;
            Persist();
            Logger.Change("Restauração", $"Desfeito: {rec.Description}");
        }
        return (ok, msg);
    }

    public async Task<(int ok, int failed)> UndoAllAsync(IProgress<string>? progress = null)
    {
        int ok = 0, fail = 0;
        foreach (var rec in All.Where(r => r.CanUndo))
        {
            progress?.Report($"Desfazendo: {rec.Description}");
            var (success, _) = await UndoAsync(rec);
            if (success) ok++; else fail++;
        }
        return (ok, fail);
    }
}
