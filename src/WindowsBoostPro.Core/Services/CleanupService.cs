using System.ComponentModel;
using System.Runtime.CompilerServices;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public enum CleanupCategory
{
    UserTemp, WindowsTemp, InstallerTemp, AppCache, BrowserCache, ErrorReports, OldLogs, UpdateFiles, Thumbnails, RecycleBin,
}

public sealed class CleanupItem : INotifyPropertyChanged
{
    private bool _selected;
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public string Location => System.IO.Path.GetDirectoryName(Path) ?? Path;
    public long Size { get; init; }
    public string SizeText => Fmt.Bytes(Size);
    public CleanupCategory Category { get; init; }
    public string CategoryName => CleanupService.CategoryName(Category);
    public string Reason { get; init; } = "";
    public bool IsRecycleBin { get; init; }
    public DateTime Modified { get; init; }

    public bool IsSelected
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; OnChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public sealed class CleanupResult
{
    public int Deleted { get; set; }
    public int Skipped { get; set; }
    public long BytesFreed { get; set; }
}

/// <summary>
/// Limpeza inteligente: só varre locais conhecidos de arquivos descartáveis, lista cada arquivo com motivo
/// e nunca toca em Documentos, Downloads, Área de Trabalho, senhas, cookies ou histórico de navegação.
/// </summary>
public sealed class CleanupService
{
    private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static readonly string Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    private static readonly string[] InstallerExt = { ".msi", ".msp", ".cab", ".exe", ".msix", ".appx" };

    private static readonly string[] ProtectedRoots = new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive"),
    }.Where(p => !string.IsNullOrEmpty(p)).ToArray();

    /// <summary>Nomes de arquivos de navegador que contêm dados pessoais — nunca são listados.</summary>
    private static readonly string[] BrowserPersonal = { "cookies", "login data", "web data", "history", "bookmarks", "places.sqlite", "key4.db", "logins.json", "cookies.sqlite", "formhistory.sqlite" };

    public static string CategoryName(CleanupCategory c) => c switch
    {
        CleanupCategory.UserTemp => "Temporários do usuário",
        CleanupCategory.WindowsTemp => "Temporários do Windows",
        CleanupCategory.InstallerTemp => "Instalação temporária",
        CleanupCategory.AppCache => "Cache de aplicativos",
        CleanupCategory.BrowserCache => "Cache de navegadores",
        CleanupCategory.ErrorReports => "Relatórios de erros",
        CleanupCategory.OldLogs => "Logs antigos",
        CleanupCategory.UpdateFiles => "Arquivos do Windows Update",
        CleanupCategory.Thumbnails => "Miniaturas em cache",
        CleanupCategory.RecycleBin => "Lixeira",
        _ => c.ToString(),
    };

    public static string CategoryDescription(CleanupCategory c) => c switch
    {
        CleanupCategory.UserTemp => "Arquivos temporários criados por programas, com mais de 24 horas.",
        CleanupCategory.WindowsTemp => "Pasta Temp do Windows (alguns arquivos exigem administrador).",
        CleanupCategory.InstallerTemp => "Instaladores (.msi/.exe/.cab) esquecidos nas pastas temporárias.",
        CleanupCategory.AppCache => "Caches de shaders DirectX/GPU e cache da internet do Windows — são recriados automaticamente.",
        CleanupCategory.BrowserCache => "Somente o cache de páginas. Cookies, senhas e histórico NÃO são tocados. Feche o navegador antes.",
        CleanupCategory.ErrorReports => "Relatórios do Windows Error Reporting e despejos de falha de aplicativos.",
        CleanupCategory.OldLogs => "Logs de manutenção do Windows com mais de 30 dias.",
        CleanupCategory.UpdateFiles => "Pacotes já baixados pelo Windows Update/Otimização de Entrega (requer administrador).",
        CleanupCategory.Thumbnails => "Cache de miniaturas do Explorer; é recriado quando necessário.",
        CleanupCategory.RecycleBin => "Itens na Lixeira. Depois de esvaziar, não podem ser recuperados.",
        _ => "",
    };

    /// <summary>Categorias marcadas por padrão (seguras). Navegadores e Lixeira exigem escolha explícita.</summary>
    public static bool IsSafeByDefault(CleanupCategory c) => c is not (CleanupCategory.BrowserCache or CleanupCategory.RecycleBin or CleanupCategory.UpdateFiles);

    public async Task<List<CleanupItem>> ScanAsync(IEnumerable<CleanupCategory>? only = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var cats = (only ?? Enum.GetValues<CleanupCategory>()).ToHashSet();
        return await Task.Run(() =>
        {
            var items = new List<CleanupItem>();
            var day = DateTime.Now.AddHours(-24);
            var month = DateTime.Now.AddDays(-30);

            void Scan(string root, CleanupCategory cat, string reason, Func<FileInfo, bool>? filter = null, string pattern = "*", bool recurse = true)
            {
                if (ct.IsCancellationRequested || !Directory.Exists(root)) return;
                progress?.Report($"Analisando {root}");
                try
                {
                    var opts = new System.IO.EnumerationOptions { RecurseSubdirectories = recurse, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                    foreach (var f in new DirectoryInfo(root).EnumerateFiles(pattern, opts))
                    {
                        if (ct.IsCancellationRequested) return;
                        try
                        {
                            if (filter is not null && !filter(f)) continue;
                            if (IsProtected(f.FullName)) continue;
                            var finalCat = cat;
                            var finalReason = reason;
                            if (cat is CleanupCategory.UserTemp or CleanupCategory.WindowsTemp && InstallerExt.Contains(f.Extension.ToLowerInvariant()))
                            {
                                finalCat = CleanupCategory.InstallerTemp;
                                finalReason = "Instalador temporário deixado na pasta Temp após a instalação.";
                            }
                            if (!cats.Contains(finalCat)) continue;
                            items.Add(new CleanupItem
                            {
                                Path = f.FullName, Name = f.Name, Size = f.Length, Category = finalCat, Reason = finalReason,
                                Modified = f.LastWriteTime, IsSelected = IsSafeByDefault(finalCat),
                            });
                        }
                        catch { }
                    }
                }
                catch (Exception ex) { Logger.Warn("Limpeza", $"{root}: {ex.Message}"); }
            }

            if (cats.Contains(CleanupCategory.UserTemp) || cats.Contains(CleanupCategory.InstallerTemp))
                Scan(System.IO.Path.GetTempPath(), CleanupCategory.UserTemp, "Arquivo temporário com mais de 24h, não modificado recentemente.", f => f.LastWriteTime < day);
            if (cats.Contains(CleanupCategory.WindowsTemp) || cats.Contains(CleanupCategory.InstallerTemp))
                Scan(System.IO.Path.Combine(Win, "Temp"), CleanupCategory.WindowsTemp, "Temporário do sistema com mais de 24h.", f => f.LastWriteTime < day);

            if (cats.Contains(CleanupCategory.ErrorReports))
            {
                foreach (var d in new[]
                {
                    System.IO.Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportArchive"),
                    System.IO.Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportQueue"),
                    System.IO.Path.Combine(Local, @"Microsoft\Windows\WER"),
                })
                    Scan(d, CleanupCategory.ErrorReports, "Relatório de erro já processado pelo Windows.");
                Scan(System.IO.Path.Combine(Local, "CrashDumps"), CleanupCategory.ErrorReports, "Despejo de memória de um aplicativo que travou.");
                Scan(System.IO.Path.Combine(Win, "Minidump"), CleanupCategory.ErrorReports, "Minidump de tela azul antiga (útil só para diagnóstico).", f => f.LastWriteTime < month);
            }

            if (cats.Contains(CleanupCategory.Thumbnails))
                Scan(System.IO.Path.Combine(Local, @"Microsoft\Windows\Explorer"), CleanupCategory.Thumbnails, "Cache de miniaturas; recriado automaticamente.", pattern: "thumbcache_*.db", recurse: false);

            if (cats.Contains(CleanupCategory.AppCache))
            {
                Scan(System.IO.Path.Combine(Local, "D3DSCache"), CleanupCategory.AppCache, "Cache de shaders DirectX; recompilado quando necessário.");
                Scan(System.IO.Path.Combine(Local, @"NVIDIA\DXCache"), CleanupCategory.AppCache, "Cache de shaders NVIDIA; recompilado quando necessário.");
                Scan(System.IO.Path.Combine(Local, @"NVIDIA\GLCache"), CleanupCategory.AppCache, "Cache OpenGL NVIDIA; recompilado quando necessário.");
                Scan(System.IO.Path.Combine(Local, @"AMD\DxCache"), CleanupCategory.AppCache, "Cache de shaders AMD; recompilado quando necessário.");
                Scan(System.IO.Path.Combine(Local, @"AMD\DxcCache"), CleanupCategory.AppCache, "Cache de shaders AMD; recompilado quando necessário.");
                Scan(System.IO.Path.Combine(Local, @"Microsoft\Windows\INetCache\IE"), CleanupCategory.AppCache, "Cache de internet legado do Windows.");
            }

            if (cats.Contains(CleanupCategory.BrowserCache))
            {
                var chromium = new (string name, string root)[]
                {
                    ("Chrome", System.IO.Path.Combine(Local, @"Google\Chrome\User Data")),
                    ("Edge", System.IO.Path.Combine(Local, @"Microsoft\Edge\User Data")),
                    ("Brave", System.IO.Path.Combine(Local, @"BraveSoftware\Brave-Browser\User Data")),
                    ("Vivaldi", System.IO.Path.Combine(Local, @"Vivaldi\User Data")),
                };
                foreach (var (name, root) in chromium)
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (var profile in SafeDirs(root).Where(d => d.Name == "Default" || d.Name.StartsWith("Profile ")))
                        foreach (var sub in new[] { @"Cache\Cache_Data", "Code Cache", "GPUCache", @"Service Worker\CacheStorage" })
                            Scan(System.IO.Path.Combine(profile.FullName, sub), CleanupCategory.BrowserCache, $"Cache de páginas do {name} ({profile.Name}). Não inclui cookies/senhas/histórico.", f => !IsBrowserPersonal(f));
                }
                Scan(System.IO.Path.Combine(Roaming, @"Opera Software\Opera Stable\Cache"), CleanupCategory.BrowserCache, "Cache de páginas do Opera.", f => !IsBrowserPersonal(f));
                Scan(System.IO.Path.Combine(Local, @"Opera Software\Opera Stable\Cache"), CleanupCategory.BrowserCache, "Cache de páginas do Opera.", f => !IsBrowserPersonal(f));
                var ff = System.IO.Path.Combine(Local, @"Mozilla\Firefox\Profiles");
                if (Directory.Exists(ff))
                    foreach (var profile in SafeDirs(ff))
                        Scan(System.IO.Path.Combine(profile.FullName, "cache2"), CleanupCategory.BrowserCache, $"Cache de páginas do Firefox ({profile.Name}).", f => !IsBrowserPersonal(f));
            }

            if (cats.Contains(CleanupCategory.OldLogs))
            {
                foreach (var sub in new[] { "CBS", "DISM", "MoSetup", "WindowsUpdate", "SIH", "waasmedic" })
                    Scan(System.IO.Path.Combine(Win, "Logs", sub), CleanupCategory.OldLogs, "Log de manutenção com mais de 30 dias.",
                        f => f.LastWriteTime < month && (f.Extension is ".log" or ".cab" or ".etl" or ".txt"));
                Scan(System.IO.Path.Combine(Win, "Panther"), CleanupCategory.OldLogs, "Log de instalação/atualização do Windows com mais de 30 dias.",
                    f => f.LastWriteTime < month && f.Extension is ".log" or ".etl", recurse: false);
            }

            if (cats.Contains(CleanupCategory.UpdateFiles))
            {
                Scan(System.IO.Path.Combine(Win, @"SoftwareDistribution\Download"), CleanupCategory.UpdateFiles, "Pacote de atualização já baixado; o Windows baixa novamente se precisar.", f => f.LastWriteTime < day);
                Scan(System.IO.Path.Combine(Win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"), CleanupCategory.UpdateFiles, "Cache da Otimização de Entrega.", f => f.LastWriteTime < day);
            }

            if (cats.Contains(CleanupCategory.RecycleBin))
            {
                foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
                {
                    var info = new Native.SHQUERYRBINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.SHQUERYRBINFO>() };
                    if (Native.SHQueryRecycleBin(drive.RootDirectory.FullName, ref info) == 0 && info.i64NumItems > 0)
                        items.Add(new CleanupItem
                        {
                            Path = drive.RootDirectory.FullName, Name = $"Lixeira ({drive.Name.TrimEnd('\\')}) — {info.i64NumItems} item(ns)",
                            Size = info.i64Size, Category = CleanupCategory.RecycleBin, IsRecycleBin = true,
                            Reason = "Arquivos que você já excluiu. Revise antes: após esvaziar não há como recuperar.", IsSelected = false,
                        });
                }
            }
            return items;
        }, ct);
    }

    public async Task<CleanupResult> CleanAsync(IEnumerable<CleanupItem> items, IProgress<(int done, int total, string current)>? progress = null, CancellationToken ct = default)
    {
        var list = items.ToList();
        return await Task.Run(() =>
        {
            var result = new CleanupResult();
            int i = 0;
            foreach (var item in list)
            {
                if (ct.IsCancellationRequested) break;
                i++;
                if (i % 25 == 0 || item.IsRecycleBin) progress?.Report((i, list.Count, item.Name));
                try
                {
                    if (item.IsRecycleBin)
                    {
                        if (Native.SHEmptyRecycleBin(IntPtr.Zero, item.Path, Native.SHERB_NOCONFIRMATION | Native.SHERB_NOPROGRESSUI | Native.SHERB_NOSOUND) == 0)
                        { result.Deleted++; result.BytesFreed += item.Size; }
                        else result.Skipped++;
                        continue;
                    }
                    if (IsProtected(item.Path)) { result.Skipped++; continue; }
                    var fi = new FileInfo(item.Path);
                    if (!fi.Exists) continue;
                    if (fi.IsReadOnly) fi.IsReadOnly = false;
                    var len = fi.Length;
                    fi.Delete();
                    result.Deleted++;
                    result.BytesFreed += len;
                }
                catch { result.Skipped++; } // arquivo em uso ou sem permissão: ignorado com segurança
            }
            CleanupEmptyDirs(System.IO.Path.GetTempPath());
            Logger.Change("Limpeza", $"Limpeza concluída: {result.Deleted} itens removidos, {result.Skipped} ignorados (em uso), {Fmt.Bytes(result.BytesFreed)} liberados.");
            return result;
        }, ct);
    }

    private static void CleanupEmptyDirs(string root)
    {
        try
        {
            foreach (var d in Directory.EnumerateDirectories(root, "*", new System.IO.EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                         .OrderByDescending(d => d.Length))
            {
                try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
            }
        }
        catch { }
    }

    private static IEnumerable<DirectoryInfo> SafeDirs(string root)
    {
        try { return new DirectoryInfo(root).GetDirectories(); } catch { return Array.Empty<DirectoryInfo>(); }
    }

    private static bool IsBrowserPersonal(FileInfo f) => BrowserPersonal.Any(p => f.Name.Equals(p, StringComparison.OrdinalIgnoreCase));

    public static bool IsProtected(string path) =>
        ProtectedRoots.Any(r => path.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase) || path.Equals(r, StringComparison.OrdinalIgnoreCase));
}
