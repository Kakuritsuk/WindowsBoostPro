using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public sealed class DriveDetails
{
    public string Letter { get; init; } = "";
    public string Label { get; init; } = "";
    public string FileSystem { get; init; } = "";
    public long Total { get; init; }
    public long Free { get; init; }
    public string MediaType { get; init; } = "Desconhecido";
    public string BusType { get; init; } = "";
    public string Health { get; init; } = "Desconhecido";
    public string Model { get; init; } = "";
    public bool IsSystem { get; init; }
    public double UsedPercent => Total == 0 ? 0 : 100.0 * (Total - Free) / Total;
    public string UsageText => $"{Fmt.Bytes(Total - Free)} usados de {Fmt.Bytes(Total)} • {Fmt.Bytes(Free)} livres";
    public string OptimizeAction => MediaType switch { "SSD" => "TRIM (Otimizar)", "HDD" => "Desfragmentar", _ => "Otimizar (automático)" };
    public string Title => string.IsNullOrWhiteSpace(Label) ? Letter : $"{Label} ({Letter})";
}

public sealed class FolderSize
{
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public long Size { get; init; }
    public double Percent { get; init; }
    public string SizeText => Fmt.Bytes(Size);
}

/// <summary>Unidades, tipo de mídia, otimização (TRIM/desfragmentação via defrag.exe), CHKDSK e análise de espaço.</summary>
public sealed class DiskService
{
    public List<DriveDetails> GetDrives()
    {
        // Mapear letra → disco físico
        var letterToDisk = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Wmi.Query("SELECT DriveLetter, DiskNumber FROM MSFT_Partition", @"root\Microsoft\Windows\Storage"))
        {
            var l = p.Get<char>("DriveLetter");
            if (l != '\0' && char.IsLetter(l)) letterToDisk[l + ":"] = p.Get<uint>("DiskNumber");
        }
        var disks = new Dictionary<uint, (string media, string bus, string health, string model)>();
        foreach (var d in Wmi.Query("SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage"))
        {
            if (!uint.TryParse(d.Str("DeviceId"), out var id)) continue;
            var media = d.Get<ushort>("MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "Desconhecido" };
            var bus = d.Get<ushort>("BusType") switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 15 => "Virtual", _ => "" };
            var health = d.Get<ushort>("HealthStatus") switch { 0 => "Saudável", 1 => "Aviso", 2 => "Não saudável", _ => "Desconhecido" };
            disks[id] = (media, bus, health, d.Str("FriendlyName"));
        }

        var sysRoot = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
        var list = new List<DriveDetails>();
        foreach (var di in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            var letter = di.Name.TrimEnd('\\');
            (string media, string bus, string health, string model) info = ("Desconhecido", "", "Desconhecido", "");
            if (letterToDisk.TryGetValue(letter, out var num) && disks.TryGetValue(num, out var dd)) info = dd;
            list.Add(new DriveDetails
            {
                Letter = letter, Label = di.VolumeLabel, FileSystem = di.DriveFormat, Total = di.TotalSize, Free = di.AvailableFreeSpace,
                MediaType = info.media, BusType = info.bus, Health = info.health, Model = info.model,
                IsSystem = letter.Equals(sysRoot, StringComparison.OrdinalIgnoreCase),
            });
        }
        return list;
    }

    /// <summary>Analisa a fragmentação/estado sem alterar nada.</summary>
    public Task<CommandResult> AnalyzeAsync(string letter, IProgress<string>? live, CancellationToken ct = default) =>
        CommandRunner.RunElevatedAsync("defrag.exe", $"{letter} /A /U /V", TimeSpan.FromMinutes(30), ct, live);

    /// <summary>Otimização nativa: o Windows escolhe TRIM para SSD e desfragmentação para HDD.</summary>
    public Task<CommandResult> OptimizeAsync(string letter, IProgress<string>? live, CancellationToken ct = default)
    {
        ChangeTracker.Current.Record(new ChangeRecord { Category = "Disco", Description = $"Otimização de unidade executada em {letter}", Kind = ChangeKind.Informational });
        return CommandRunner.RunElevatedAsync("defrag.exe", $"{letter} /O /U /V", TimeSpan.FromHours(3), ct, live);
    }

    /// <summary>CHKDSK online somente leitura (/scan): verifica sem desmontar e sem reparar.</summary>
    public Task<CommandResult> ChkdskScanAsync(string letter, IProgress<string>? live, CancellationToken ct = default) =>
        CommandRunner.RunElevatedAsync("chkdsk.exe", $"{letter} /scan", TimeSpan.FromHours(2), ct, live);

    /// <summary>Reparo pontual (/spotfix). Na unidade do sistema é agendado para a próxima reinicialização.</summary>
    public Task<CommandResult> ChkdskSpotFixAsync(string letter, IProgress<string>? live, CancellationToken ct = default)
    {
        ChangeTracker.Current.Record(new ChangeRecord { Category = "Disco", Description = $"CHKDSK /spotfix solicitado em {letter}", Kind = ChangeKind.Informational });
        return CommandRunner.RunElevatedAsync("cmd.exe", $"/c echo {(System.Globalization.CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "pt" ? "S" : "Y")}| chkdsk {letter} /spotfix", TimeSpan.FromHours(2), ct, live);
    }

    /// <summary>Calcula o tamanho das subpastas de primeiro nível de um caminho.</summary>
    public async Task<List<FolderSize>> AnalyzeSpaceAsync(string root, IProgress<string>? progress, CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            var result = new List<FolderSize>();
            IEnumerable<DirectoryInfo> dirs;
            try { dirs = new DirectoryInfo(root).GetDirectories(); } catch { return result; }
            var opts = new System.IO.EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var d in dirs)
            {
                if (ct.IsCancellationRequested) break;
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                progress?.Report($"Medindo {d.FullName}");
                long size = 0;
                try { foreach (var f in d.EnumerateFiles("*", opts)) { size += f.Length; if (ct.IsCancellationRequested) break; } } catch { }
                result.Add(new FolderSize { Path = d.FullName, Name = d.Name, Size = size });
            }
            try { foreach (var f in new DirectoryInfo(root).GetFiles()) result.Add(new FolderSize { Path = f.FullName, Name = f.Name + " (arquivo)", Size = f.Length }); } catch { }
            var total = Math.Max(1, result.Sum(r => r.Size));
            return result.OrderByDescending(r => r.Size).Take(40)
                .Select(r => new FolderSize { Path = r.Path, Name = r.Name, Size = r.Size, Percent = 100.0 * r.Size / total }).ToList();
        }, ct);
    }
}

/// <summary>Verificação de integridade com ferramentas nativas: SFC e DISM. Reparos só após confirmação do usuário.</summary>
public sealed class IntegrityService
{
    public Task<CommandResult> SfcVerifyAsync(IProgress<string>? live, CancellationToken ct = default) =>
        CommandRunner.RunElevatedAsync("sfc.exe", "/verifyonly", TimeSpan.FromHours(2), ct, live);

    public Task<CommandResult> SfcScanNowAsync(IProgress<string>? live, CancellationToken ct = default)
    {
        ChangeTracker.Current.Record(new ChangeRecord { Category = "Integridade", Description = "SFC /scannow executado (reparo de arquivos do sistema)", Kind = ChangeKind.Informational });
        return CommandRunner.RunElevatedAsync("sfc.exe", "/scannow", TimeSpan.FromHours(2), ct, live);
    }

    public Task<CommandResult> DismCheckAsync(IProgress<string>? live, CancellationToken ct = default) =>
        CommandRunner.RunElevatedAsync("dism.exe", "/Online /Cleanup-Image /CheckHealth", TimeSpan.FromMinutes(30), ct, live);

    public Task<CommandResult> DismScanAsync(IProgress<string>? live, CancellationToken ct = default) =>
        CommandRunner.RunElevatedAsync("dism.exe", "/Online /Cleanup-Image /ScanHealth", TimeSpan.FromHours(2), ct, live);

    public Task<CommandResult> DismRestoreAsync(IProgress<string>? live, CancellationToken ct = default)
    {
        ChangeTracker.Current.Record(new ChangeRecord { Category = "Integridade", Description = "DISM /RestoreHealth executado", Kind = ChangeKind.Informational });
        return CommandRunner.RunElevatedAsync("dism.exe", "/Online /Cleanup-Image /RestoreHealth", TimeSpan.FromHours(3), ct, live);
    }

    public Task<CommandResult> DismComponentCleanupAsync(IProgress<string>? live, CancellationToken ct = default)
    {
        ChangeTracker.Current.Record(new ChangeRecord { Category = "Integridade", Description = "Limpeza do repositório de componentes (DISM /StartComponentCleanup)", Kind = ChangeKind.Informational });
        return CommandRunner.RunElevatedAsync("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup", TimeSpan.FromHours(3), ct, live);
    }
}

public sealed class RestorePointInfo
{
    public int Sequence { get; init; }
    public string Description { get; init; } = "";
    public DateTime Created { get; init; }
    public string Type { get; init; } = "";
}

/// <summary>Pontos de restauração do sistema (System Restore).</summary>
public sealed class RestorePointService
{
    public async Task<(List<RestorePointInfo> points, string? error)> ListAsync()
    {
        if (!AdminHelper.IsAdmin)
            return (new(), "A listagem de pontos de restauração requer executar o app como administrador.");
        var list = new List<RestorePointInfo>();
        await Task.Run(() =>
        {
            foreach (var rp in Wmi.Query("SELECT SequenceNumber, Description, CreationTime, RestorePointType FROM SystemRestore", @"root\default"))
            {
                DateTime created = DateTime.MinValue;
                try { created = System.Management.ManagementDateTimeConverter.ToDateTime(rp.Str("CreationTime")); } catch { }
                list.Add(new RestorePointInfo
                {
                    Sequence = (int)rp.Get<uint>("SequenceNumber"),
                    Description = rp.Str("Description"),
                    Created = created,
                    Type = rp.Get<uint>("RestorePointType") switch { 0 => "Instalação de aplicativo", 1 => "Desinstalação", 10 => "Driver", 12 => "Configuração", 13 => "Cancelado", _ => "Sistema" },
                });
            }
        });
        return (list.OrderByDescending(p => p.Created).ToList(), null);
    }

    /// <summary>Cria um ponto de restauração. Ignora temporariamente o limite de 1 ponto/24h do Windows e o restaura em seguida.</summary>
    public async Task<(bool ok, string message)> CreateAsync(string description, IProgress<string>? progress = null)
    {
        progress?.Report("Criando ponto de restauração do sistema...");
        var desc = description.Replace("'", "''");
        var script =
            "$k='HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\SystemRestore'; " +
            "$old=(Get-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -ErrorAction SilentlyContinue).SystemRestorePointCreationFrequency; " +
            "Set-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -Value 0 -Type DWord; " +
            "try { Checkpoint-Computer -Description '" + desc + "' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop; Write-Output 'OK' } " +
            "catch { Write-Output ('ERRO: ' + $_.Exception.Message) } " +
            "finally { if ($null -eq $old) { Remove-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -ErrorAction SilentlyContinue } else { Set-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -Value $old -Type DWord } }";
        var r = await CommandRunner.RunPowerShellElevatedAsync(script, TimeSpan.FromMinutes(10));
        if (r.Cancelled) return (false, r.Output);
        var ok = r.Output.Contains("OK") && !r.Output.Contains("ERRO");
        if (ok)
        {
            Logger.Change("Restauração", $"Ponto de restauração criado: {description}");
            return (true, "Ponto de restauração criado com sucesso.");
        }
        var msg = r.Output.Trim();
        if (msg.Contains("disabled", StringComparison.OrdinalIgnoreCase) || msg.Contains("desativad", StringComparison.OrdinalIgnoreCase) || msg.Contains("0x80042306"))
            msg = "A Proteção do Sistema está desativada na unidade C:. Ative-a em 'Configurações de Proteção do Sistema'.";
        Logger.Warn("Restauração", "Falha ao criar ponto: " + msg);
        return (false, string.IsNullOrWhiteSpace(msg) ? "Falha ao criar o ponto de restauração." : msg);
    }

    public static void OpenRestoreWizard() => TryStart("rstrui.exe");
    public static void OpenProtectionSettings() => TryStart("SystemPropertiesProtection.exe");

    private static void TryStart(string exe)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true }); }
        catch (Exception ex) { Logger.Warn("Restauração", ex.Message); }
    }
}
