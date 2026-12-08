using System.Text.Json;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public enum ProcessVerdict { Confiavel, Atencao, Suspeito, SemAcesso }

public sealed class SignatureInfo
{
    public string Status { get; init; } = "Unknown";
    public string Signer { get; init; } = "";
    public bool IsValid => Status == "Valid";
    public bool IsMicrosoft => IsValid && Signer.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
    public string Text => Status switch
    {
        "Valid" => $"Válida — {Signer}",
        "NotSigned" => "Sem assinatura digital",
        "HashMismatch" => "INVÁLIDA (arquivo alterado após a assinatura)",
        "NotTrusted" => "Certificado não confiável",
        "UnknownError" => "Não foi possível verificar",
        _ => Status,
    };
}

public sealed class ProcessSecurityItem
{
    public int Pid { get; init; }
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public int ParentPid { get; init; }
    public string ParentName { get; init; } = "";
    public string CommandLine { get; init; } = "";
    public DateTime? Started { get; init; }
    public long WorkingSet { get; init; }
    public double CpuPercent { get; init; }
    public SignatureInfo Signature { get; init; } = new();
    public string Services { get; init; } = "";
    public ProcessVerdict Verdict { get; init; }
    public List<string> Reasons { get; init; } = new();
    public string VerdictText => Verdict switch
    {
        ProcessVerdict.Confiavel => "Confiável",
        ProcessVerdict.Atencao => "Atenção",
        ProcessVerdict.Suspeito => "Suspeito",
        _ => "Sem acesso",
    };
    public string ReasonText => Reasons.Count == 0 ? "Local e assinatura corretos." : string.Join(" • ", Reasons);
    public string MemoryText => Fmt.Bytes(WorkingSet);
    public string CpuText => $"{CpuPercent:0.0}%";
    public string PathText => string.IsNullOrEmpty(Path) ? "(caminho protegido — execute como administrador)" : Path;
}

public sealed class SvchostGroup
{
    public int Pid { get; init; }
    public long WorkingSet { get; init; }
    public double CpuPercent { get; init; }
    public string ServiceNames { get; init; } = "";
    public string ServiceDisplay { get; init; } = "";
    public bool Legit { get; init; }
    public string MemoryText => Fmt.Bytes(WorkingSet);
    public string CpuText => $"{CpuPercent:0.0}%";
}

public sealed class ProcessScanResult
{
    public List<ProcessSecurityItem> Items { get; init; } = new();
    public List<SvchostGroup> Svchosts { get; init; } = new();
    public int Trusted => Items.Count(i => i.Verdict == ProcessVerdict.Confiavel);
    public int Warnings => Items.Count(i => i.Verdict == ProcessVerdict.Atencao);
    public int Suspicious => Items.Count(i => i.Verdict == ProcessVerdict.Suspeito);
    public int NoAccess => Items.Count(i => i.Verdict == ProcessVerdict.SemAcesso);
    public int UniqueFiles { get; init; }
}

/// <summary>
/// Verificação de segurança dos processos em execução (não substitui o antivírus):
/// local do executável, assinatura digital (inclui catálogos do Windows), processo pai, nomes que imitam
/// processos do sistema e execução a partir de pastas temporárias. Integra o Microsoft Defender para análise.
/// </summary>
public sealed class ProcessSecurityScanner
{
    private static readonly string Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string Sys32 = System.IO.Path.Combine(Win, "System32");
    private static readonly string SysWow = System.IO.Path.Combine(Win, "SysWOW64");
    private readonly Dictionary<string, (DateTime stamp, SignatureInfo sig)> _sigCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Processos do Windows e o local onde DEVEM estar.</summary>
    private static readonly Dictionary<string, string[]> SystemLocations = new(StringComparer.OrdinalIgnoreCase)
    {
        ["svchost.exe"] = new[] { Sys32, SysWow },
        ["lsass.exe"] = new[] { Sys32 },
        ["csrss.exe"] = new[] { Sys32 },
        ["winlogon.exe"] = new[] { Sys32 },
        ["services.exe"] = new[] { Sys32 },
        ["smss.exe"] = new[] { Sys32 },
        ["wininit.exe"] = new[] { Sys32 },
        ["explorer.exe"] = new[] { Win },
        ["dwm.exe"] = new[] { Sys32 },
        ["spoolsv.exe"] = new[] { Sys32 },
        ["taskhostw.exe"] = new[] { Sys32 },
        ["rundll32.exe"] = new[] { Sys32, SysWow },
        ["conhost.exe"] = new[] { Sys32 },
        ["dllhost.exe"] = new[] { Sys32, SysWow },
        ["sihost.exe"] = new[] { Sys32 },
        ["ctfmon.exe"] = new[] { Sys32, SysWow },
        ["RuntimeBroker.exe"] = new[] { Sys32 },
        ["fontdrvhost.exe"] = new[] { Sys32 },
        ["audiodg.exe"] = new[] { Sys32 },
        ["lsaiso.exe"] = new[] { Sys32 },
        ["wmiprvse.exe"] = new[] { System.IO.Path.Combine(Sys32, "wbem"), System.IO.Path.Combine(SysWow, "wbem") },
    };

    private static readonly string[] UserWritable =
    {
        @"\AppData\Local\Temp\", @"\Windows\Temp\", @"\Downloads\", @"\Users\Public\", @"\$Recycle.Bin\", @"\Desktop\",
    };

    public async Task<ProcessScanResult> ScanAsync(IReadOnlyList<ProcessEntry> live, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        progress?.Report("Lendo processos e serviços...");
        var procs = await Task.Run(() => Wmi.Query("SELECT ProcessId, Name, ExecutablePath, ParentProcessId, CommandLine, CreationDate FROM Win32_Process"), ct);
        var services = await Task.Run(() => Wmi.Query("SELECT Name, DisplayName, ProcessId, PathName, State FROM Win32_Service WHERE State='Running'"), ct);
        var svcByPid = services.GroupBy(s => (int)s.Get<uint>("ProcessId")).ToDictionary(g => g.Key, g => g.ToList());
        var names = procs.ToDictionary(p => (int)p.Get<uint>("ProcessId"), p => p.Str("Name"));
        var liveByPid = live.ToDictionary(p => p.Pid);
        var servicesPid = procs.FirstOrDefault(p => p.Str("Name").Equals("services.exe", StringComparison.OrdinalIgnoreCase)) is { } sp ? (int)sp.Get<uint>("ProcessId") : -1;

        // Caminhos: do processo; se protegido, do serviço hospedado
        var rows = procs.Select(p =>
        {
            var pid = (int)p.Get<uint>("ProcessId");
            var path = p.Str("ExecutablePath");
            if (path.Length == 0 && svcByPid.TryGetValue(pid, out var sv)) path = ExtractExe(sv[0].Str("PathName"));
            if (path.Length == 0 && liveByPid.TryGetValue(pid, out var lp)) path = lp.Path;
            return (p, pid, path);
        }).Where(r => r.pid > 4).ToList();

        var files = rows.Select(r => r.path).Where(p => p.Length > 0 && File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        progress?.Report($"Verificando assinaturas digitais de {files.Count} executáveis...");
        var sigs = await GetSignaturesAsync(files, ct);

        progress?.Report("Avaliando cada processo...");
        var items = new List<ProcessSecurityItem>();
        foreach (var (p, pid, path) in rows)
        {
            var name = p.Str("Name");
            var parent = (int)p.Get<uint>("ParentProcessId");
            var cmd = p.Str("CommandLine");
            var sig = path.Length > 0 && sigs.TryGetValue(path, out var s) ? s : new SignatureInfo { Status = path.Length == 0 ? "Unknown" : "UnknownError" };
            liveByPid.TryGetValue(pid, out var live1);
            DateTime? started = null;
            try { var cd = p.Str("CreationDate"); if (cd.Length > 0) started = System.Management.ManagementDateTimeConverter.ToDateTime(cd); } catch { }
            var svcNames = svcByPid.TryGetValue(pid, out var hosted) ? string.Join(", ", hosted.Select(h => h.Str("Name"))) : "";

            var reasons = new List<string>();
            var verdict = Evaluate(name, path, sig, parent, servicesPid, names, cmd, svcNames, reasons);
            items.Add(new ProcessSecurityItem
            {
                Pid = pid, Name = name, Path = path, ParentPid = parent, ParentName = names.GetValueOrDefault(parent, "(encerrado)"), CommandLine = cmd,
                Started = started, WorkingSet = live1?.WorkingSet ?? 0, CpuPercent = live1?.CpuPercent ?? 0, Signature = sig, Services = svcNames,
                Verdict = verdict, Reasons = reasons,
            });
        }

        var svchosts = items.Where(i => i.Name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase)).Select(i => new SvchostGroup
        {
            Pid = i.Pid, WorkingSet = i.WorkingSet, CpuPercent = i.CpuPercent, Legit = i.Verdict != ProcessVerdict.Suspeito,
            ServiceNames = i.Services,
            ServiceDisplay = svcByPid.TryGetValue(i.Pid, out var hs) ? string.Join(", ", hs.Select(h => h.Str("DisplayName"))) : "(serviços não identificados)",
        }).OrderByDescending(g => g.WorkingSet).ToList();

        Logger.Info("Processos", $"Verificação: {items.Count} processos, {items.Count(i => i.Verdict == ProcessVerdict.Suspeito)} suspeitos, {items.Count(i => i.Verdict == ProcessVerdict.Atencao)} com atenção.");
        return new ProcessScanResult
        {
            Items = items.OrderBy(i => i.Verdict switch { ProcessVerdict.Suspeito => 0, ProcessVerdict.Atencao => 1, ProcessVerdict.SemAcesso => 3, _ => 2 })
                         .ThenByDescending(i => i.WorkingSet).ToList(),
            Svchosts = svchosts,
            UniqueFiles = files.Count,
        };
    }

    private static ProcessVerdict Evaluate(string name, string path, SignatureInfo sig, int parent, int servicesPid,
        Dictionary<int, string> names, string cmd, string svcNames, List<string> reasons)
    {
        if (path.Length > 0 && string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
        {
            reasons.Add("Este aplicativo (Windows Boost Pro)");
            return ProcessVerdict.Confiavel;
        }
        int score = 0;
        var dir = path.Length > 0 ? System.IO.Path.GetDirectoryName(path) ?? "" : "";

        // 1) Nome de processo do sistema fora do local correto (disfarce clássico de malware)
        if (SystemLocations.TryGetValue(name, out var expected) && path.Length > 0 &&
            !expected.Any(e => dir.Equals(e, StringComparison.OrdinalIgnoreCase)))
        {
            reasons.Add($"Usa o nome de um processo do Windows, mas está fora de {expected[0]}");
            score += 10;
        }

        // 2) Nome quase igual ao de um processo do sistema (ex.: svch0st.exe, lsasss.exe)
        if (!SystemLocations.ContainsKey(name))
        {
            var bare = System.IO.Path.GetFileNameWithoutExtension(name).ToLowerInvariant();
            var look = SystemLocations.Keys.Select(k => System.IO.Path.GetFileNameWithoutExtension(k).ToLowerInvariant())
                .FirstOrDefault(k => k.Length >= 5 && Levenshtein(k, bare) == 1);
            if (look is not null && !sig.IsValid) { reasons.Add($"Nome parecido com '{look}.exe' do Windows e sem assinatura"); score += 8; }
        }

        // 3) svchost: deve ser filho de services.exe e hospedar serviços
        if (name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (servicesPid > 0 && parent != servicesPid && names.ContainsKey(parent))
            { reasons.Add($"svchost iniciado por '{names[parent]}' em vez de services.exe"); score += 8; }
            if (cmd.Length > 0 && !cmd.Contains("-k", StringComparison.OrdinalIgnoreCase))
            { reasons.Add("svchost sem o parâmetro '-k' (grupo de serviços)"); score += 5; }
        }

        // 4) Assinatura digital
        var storeApp = path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
        switch (sig.Status)
        {
            case "Valid": break;
            case "HashMismatch": reasons.Add("Assinatura digital inválida: o arquivo foi modificado"); score += 9; break;
            case "NotTrusted": reasons.Add("Assinado com certificado não confiável"); score += 4; break;
            case "NotSigned" when storeApp: break; // apps da Store: assinatura no pacote
            case "NotSigned": reasons.Add("Executável sem assinatura digital"); score += 2; break;
        }

        // 5) Executando de pasta temporária / gravável pelo usuário
        var writable = UserWritable.FirstOrDefault(w => path.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (writable is not null)
        {
            reasons.Add($"Executando de pasta temporária/pessoal ({writable.Trim('\\')})");
            score += sig.IsValid ? 1 : 4;
        }
        else if (!sig.IsValid && !storeApp && path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase))
        {
            reasons.Add("Sem assinatura e instalado em AppData");
            score += 2;
        }

        if (path.Length == 0 && score == 0) return ProcessVerdict.SemAcesso;
        return score >= 6 ? ProcessVerdict.Suspeito : score >= 3 ? ProcessVerdict.Atencao : ProcessVerdict.Confiavel;
    }

    private async Task<Dictionary<string, SignatureInfo>> GetSignaturesAsync(List<string> files, CancellationToken ct)
    {
        var result = new Dictionary<string, SignatureInfo>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<string>();
        foreach (var f in files)
        {
            DateTime stamp;
            try { stamp = File.GetLastWriteTimeUtc(f); } catch { continue; }
            if (_sigCache.TryGetValue(f, out var c) && c.stamp == stamp) result[f] = c.sig;
            else pending.Add(f);
        }
        if (pending.Count == 0) return result;

        // Get-AuthenticodeSignature verifica também assinaturas por catálogo (arquivos do Windows)
        var listFile = System.IO.Path.Combine(AppPaths.Temp, $"sig_{Guid.NewGuid():N}.txt");
        await File.WriteAllLinesAsync(listFile, pending, System.Text.Encoding.UTF8, ct);
        var script = $"Get-Content -LiteralPath '{listFile.Replace("'", "''")}' -Encoding UTF8 | ForEach-Object {{ $s = Get-AuthenticodeSignature -LiteralPath $_ -ErrorAction SilentlyContinue; " +
                     "[pscustomobject]@{ P = [string]$_; S = [string]$s.Status; N = if ($s.SignerCertificate) { $s.SignerCertificate.GetNameInfo('SimpleName', $false) } else { '' } } } | ConvertTo-Json -Compress";
        var r = await CommandRunner.RunPowerShellAsync(script, TimeSpan.FromMinutes(3), ct);
        try { File.Delete(listFile); } catch { }
        try
        {
            var start = r.Output.IndexOfAny(new[] { '[', '{' });
            if (start >= 0)
            {
                using var doc = JsonDocument.Parse(r.Output[start..]);
                var arr = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
                foreach (var e in arr)
                {
                    var p = e.GetProperty("P").GetString() ?? "";
                    var info = new SignatureInfo { Status = e.GetProperty("S").GetString() ?? "UnknownError", Signer = e.GetProperty("N").GetString() ?? "" };
                    result[p] = info;
                    try { _sigCache[p] = (File.GetLastWriteTimeUtc(p), info); } catch { }
                }
            }
        }
        catch (Exception ex) { Logger.Warn("Processos", "Falha ao ler assinaturas: " + ex.Message); }
        return result;
    }

    private static string ExtractExe(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        if (cmd.StartsWith('"')) { var e = cmd.IndexOf('"', 1); return e > 0 ? cmd[1..e] : ""; }
        var i = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return i > 0 ? cmd[..(i + 4)] : "";
    }

    private static int Levenshtein(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }

    // ------------------------------------------------------------ Microsoft Defender

    public static string? DefenderPath()
    {
        var p = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Windows Defender\MpCmdRun.exe");
        return File.Exists(p) ? p : null;
    }

    /// <summary>Analisa um arquivo com o Microsoft Defender (sem remover nada automaticamente).</summary>
    public static async Task<(bool clean, string output)> ScanFileAsync(string file, IProgress<string>? live = null, CancellationToken ct = default)
    {
        var mp = DefenderPath();
        if (mp is null) return (false, "Microsoft Defender não encontrado (outro antivírus pode estar ativo). Use o seu antivírus para analisar o arquivo.");
        var r = await CommandRunner.RunAsync(mp, $"-Scan -ScanType 3 -File \"{file}\" -DisableRemediation", TimeSpan.FromMinutes(10), ct, live);
        Logger.Info("Defender", $"Análise de {file}: código {r.ExitCode}");
        return (r.ExitCode == 0, r.Output.Trim());
    }

    /// <summary>Verificação rápida do Microsoft Defender (memória, inicialização e locais comuns de malware).</summary>
    public static async Task<(bool clean, string output)> QuickScanAsync(IProgress<string>? live = null, CancellationToken ct = default)
    {
        var mp = DefenderPath();
        if (mp is null) return (false, "Microsoft Defender não encontrado (outro antivírus pode estar ativo).");
        var r = await CommandRunner.RunAsync(mp, "-Scan -ScanType 1", TimeSpan.FromMinutes(40), ct, live);
        if (r.ExitCode != 0 && r.Output.Contains("0x80070005"))
            r = await CommandRunner.RunElevatedAsync(mp, "-Scan -ScanType 1", TimeSpan.FromMinutes(40), ct, live);
        Logger.Info("Defender", $"Verificação rápida: código {r.ExitCode}");
        return (r.ExitCode == 0, r.Output.Trim());
    }
}
