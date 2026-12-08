using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public sealed class GameInfo
{
    public string Name { get; init; } = "";
    public string Platform { get; init; } = "";
    public string InstallPath { get; init; } = "";
    public string LaunchUri { get; init; } = "";
    public string ExecutablePath { get; init; } = "";
    public bool IsCustom { get; init; }
}

public sealed class GamerProfile
{
    public bool EnableGameMode { get; set; } = true;
    public bool HighPerformancePower { get; set; } = true;
    public bool CloseSelectedApps { get; set; } = true;
    public bool AllowOnBattery { get; set; }
    public List<string> AppsToClose { get; set; } = new();
    public List<GameInfo> CustomGames { get; set; } = new();
}

/// <summary>Estado salvo ao ativar o Gamer Boost, para restaurar tudo ao sair (mesmo após falha do app).</summary>
public sealed class GamerState
{
    public bool Active { get; set; }
    public DateTime ActivatedAt { get; set; }
    public string? PreviousPowerScheme { get; set; }
    public int? PreviousGameMode { get; set; }
    public bool PreviousGameModeExisted { get; set; }
    public List<string> ClosedApps { get; set; } = new();
}

/// <summary>
/// Gamer Boost: Modo de Jogo do Windows, plano de energia de alto desempenho e fechamento de apps escolhidos.
/// NÃO desativa antivírus, firewall, Windows Update ou serviços essenciais.
/// </summary>
public sealed class GamerBoostService
{
    public const string HighPerformanceGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    public const string UltimateGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    private const string StateFile = "gamer_state.json";
    private const string GameBarKey = @"Software\Microsoft\GameBar";

    public GamerState State { get; private set; } = JsonStore.Load<GamerState>(StateFile);

    // ------------------------------------------------------------ Jogos instalados

    public List<GameInfo> DetectGames(IEnumerable<GameInfo>? custom = null)
    {
        var games = new List<GameInfo>();
        try { games.AddRange(Steam()); } catch (Exception ex) { Logger.Warn("Gamer", "Steam: " + ex.Message); }
        try { games.AddRange(Epic()); } catch (Exception ex) { Logger.Warn("Gamer", "Epic: " + ex.Message); }
        try { games.AddRange(Gog()); } catch (Exception ex) { Logger.Warn("Gamer", "GOG: " + ex.Message); }
        try { games.AddRange(Ubisoft()); } catch (Exception ex) { Logger.Warn("Gamer", "Ubisoft: " + ex.Message); }
        if (custom is not null) games.AddRange(custom);
        return games.GroupBy(g => g.Name + g.Platform).Select(g => g.First()).OrderBy(g => g.Name).ToList();
    }

    private static IEnumerable<GameInfo> Steam()
    {
        var steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath")?.ToString()?.Replace('/', '\\');
        if (string.IsNullOrEmpty(steam) || !Directory.Exists(steam)) yield break;
        var libs = new List<string> { steam };
        var vdf = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
        if (File.Exists(vdf))
            foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"(.+?)\""))
                libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
        foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.GetFiles(apps, "appmanifest_*.acf"))
            {
                var text = File.ReadAllText(acf);
                var name = Regex.Match(text, "\"name\"\\s+\"(.+?)\"").Groups[1].Value;
                var dir = Regex.Match(text, "\"installdir\"\\s+\"(.+?)\"").Groups[1].Value;
                var id = Regex.Match(text, "\"appid\"\\s+\"(\\d+)\"").Groups[1].Value;
                if (string.IsNullOrEmpty(name) || name.Contains("Redistributable") || name.StartsWith("Steamworks") || name.StartsWith("Proton") || name.StartsWith("Steam Linux")) continue;
                yield return new GameInfo { Name = name, Platform = "Steam", InstallPath = Path.Combine(apps, "common", dir), LaunchUri = $"steam://rungameid/{id}" };
            }
        }
    }

    private static IEnumerable<GameInfo> Epic()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        if (!Directory.Exists(dir)) yield break;
        foreach (var item in Directory.GetFiles(dir, "*.item"))
        {
            GameInfo? g = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(item));
                var r = doc.RootElement;
                var name = r.GetProperty("DisplayName").GetString() ?? "";
                var loc = r.GetProperty("InstallLocation").GetString() ?? "";
                var app = r.TryGetProperty("AppName", out var a) ? a.GetString() : "";
                var exe = r.TryGetProperty("LaunchExecutable", out var e) ? e.GetString() : "";
                g = new GameInfo { Name = name, Platform = "Epic Games", InstallPath = loc, LaunchUri = $"com.epicgames.launcher://apps/{app}?action=launch&silent=true", ExecutablePath = string.IsNullOrEmpty(exe) ? "" : Path.Combine(loc, exe) };
            }
            catch { }
            if (g is not null) yield return g;
        }
    }

    private static IEnumerable<GameInfo> Gog()
    {
        using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(@"SOFTWARE\GOG.com\Games");
        if (k is null) yield break;
        foreach (var id in k.GetSubKeyNames())
        {
            using var g = k.OpenSubKey(id);
            var name = g?.GetValue("gameName")?.ToString();
            if (string.IsNullOrEmpty(name)) continue;
            yield return new GameInfo { Name = name, Platform = "GOG", InstallPath = g!.GetValue("path")?.ToString() ?? "", ExecutablePath = g.GetValue("exe")?.ToString() ?? "" };
        }
    }

    private static IEnumerable<GameInfo> Ubisoft()
    {
        using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(@"SOFTWARE\Ubisoft\Launcher\Installs");
        if (k is null) yield break;
        foreach (var id in k.GetSubKeyNames())
        {
            using var g = k.OpenSubKey(id);
            var dir = g?.GetValue("InstallDir")?.ToString()?.Replace('/', '\\').TrimEnd('\\');
            if (string.IsNullOrEmpty(dir)) continue;
            yield return new GameInfo { Name = Path.GetFileName(dir), Platform = "Ubisoft Connect", InstallPath = dir, LaunchUri = $"uplay://launch/{id}/0" };
        }
    }

    public static bool Launch(GameInfo g, out string error)
    {
        error = "";
        try
        {
            var target = !string.IsNullOrEmpty(g.LaunchUri) ? g.LaunchUri : g.ExecutablePath;
            if (string.IsNullOrEmpty(target)) { error = "Sem comando de execução conhecido."; return false; }
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = Directory.Exists(g.InstallPath) ? g.InstallPath : "" });
            Logger.Info("Gamer", $"Jogo iniciado: {g.Name}");
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    // ------------------------------------------------------------ Energia / Modo de Jogo

    public async Task<(string guid, string name)> GetActivePowerSchemeAsync()
    {
        var r = await CommandRunner.RunAsync("powercfg.exe", "/getactivescheme", TimeSpan.FromSeconds(15));
        var m = Regex.Match(r.Output, @"([0-9a-fA-F\-]{36})\s+\((.+?)\)");
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : ("", "Desconhecido");
    }

    public async Task<List<(string guid, string name)>> ListPowerSchemesAsync()
    {
        var r = await CommandRunner.RunAsync("powercfg.exe", "/list", TimeSpan.FromSeconds(15));
        return Regex.Matches(r.Output, @"([0-9a-fA-F\-]{36})\s+\((.+?)\)").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();
    }

    public static bool IsGameModeEnabled() => (RegistryHelper.ReadInt("HKCU", GameBarKey, "AutoGameModeEnabled") ?? 1) == 1;

    public async Task<List<string>> ActivateAsync(GamerProfile profile, IEnumerable<ProcessEntry> appsToClose, IProgress<string>? progress = null)
    {
        var log = new List<string>();
        var state = new GamerState { Active = true, ActivatedAt = DateTime.Now };

        if (profile.EnableGameMode)
        {
            var current = RegistryHelper.ReadInt("HKCU", GameBarKey, "AutoGameModeEnabled");
            state.PreviousGameModeExisted = current is not null;
            state.PreviousGameMode = current;
            if (current != 1)
            {
                using var k = Registry.CurrentUser.CreateSubKey(GameBarKey, true);
                k.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord);
                k.SetValue("AllowAutoGameMode", 1, RegistryValueKind.DWord);
                log.Add("✔ Modo de Jogo do Windows ativado.");
            }
            else log.Add("✔ Modo de Jogo do Windows já estava ativo.");
        }

        if (profile.HighPerformancePower)
        {
            var onBattery = SystemInfoService.IsOnBattery(out var hasBattery);
            if (onBattery && !profile.AllowOnBattery)
                log.Add("⚠ Notebook na bateria: plano de alto desempenho NÃO aplicado (reduziria muito a autonomia).");
            else
            {
                var (activeGuid, _) = await GetActivePowerSchemeAsync();
                state.PreviousPowerScheme = activeGuid;
                var schemes = await ListPowerSchemesAsync();
                var target = schemes.FirstOrDefault(s => s.guid.Equals(UltimateGuid, StringComparison.OrdinalIgnoreCase) || s.name.Contains("Desempenho Máximo") || s.name.Contains("Ultimate"));
                if (string.IsNullOrEmpty(target.guid))
                    target = schemes.FirstOrDefault(s => s.guid.Equals(HighPerformanceGuid, StringComparison.OrdinalIgnoreCase) || s.name.Contains("Alto desempenho") || s.name.Contains("High performance"));
                if (string.IsNullOrEmpty(target.guid))
                {
                    progress?.Report("Criando plano de Alto desempenho a partir do modelo do Windows...");
                    var dup = await CommandRunner.RunAsync("powercfg.exe", $"-duplicatescheme {HighPerformanceGuid}", TimeSpan.FromSeconds(20));
                    var m = Regex.Match(dup.Output, @"([0-9a-fA-F\-]{36})");
                    if (dup.Success && m.Success) target = (m.Groups[1].Value, "Alto desempenho");
                }
                if (string.IsNullOrEmpty(target.guid))
                    log.Add("⚠ Este PC não oferece plano de Alto desempenho (comum em equipamentos com Modern Standby). Mantido o plano atual.");
                else if (target.guid.Equals(activeGuid, StringComparison.OrdinalIgnoreCase))
                    log.Add($"✔ Plano '{target.name}' já estava ativo.");
                else
                {
                    var r = await CommandRunner.RunAsync("powercfg.exe", $"/setactive {target.guid}", TimeSpan.FromSeconds(15));
                    if (r.Success)
                    {
                        log.Add($"✔ Plano de energia alterado para '{target.name}'.");
                        ChangeTracker.Current.Record(new ChangeRecord { Category = "Gamer Boost", Description = $"Plano de energia → {target.name}", Kind = ChangeKind.PowerScheme, Data = new() { ["oldScheme"] = activeGuid, ["newScheme"] = target.guid } });
                    }
                    else log.Add("⚠ Não foi possível alterar o plano de energia: " + r.Output.Trim());
                }
            }
        }

        if (profile.CloseSelectedApps)
        {
            foreach (var app in appsToClose)
            {
                var (killed, errors) = ProcessService.Kill(app.Pids, graceful: true);
                if (killed > 0)
                {
                    log.Add($"✔ Fechado: {app.DisplayName}");
                    if (!string.IsNullOrEmpty(app.Path)) state.ClosedApps.Add(app.Path);
                }
                foreach (var e in errors) log.Add("⚠ " + e);
            }
        }

        State = state;
        JsonStore.Save(StateFile, state);
        Logger.Change("Gamer", "Gamer Boost ativado. " + string.Join(" | ", log));
        return log;
    }

    public async Task<List<string>> DeactivateAsync(bool relaunchApps)
    {
        var log = new List<string>();
        var s = State;
        if (!s.Active) return log;

        if (!string.IsNullOrEmpty(s.PreviousPowerScheme))
        {
            var r = await CommandRunner.RunAsync("powercfg.exe", $"/setactive {s.PreviousPowerScheme}", TimeSpan.FromSeconds(15));
            log.Add(r.Success ? "✔ Plano de energia anterior restaurado." : "⚠ Falha ao restaurar plano de energia.");
        }
        if (s.PreviousGameMode != 1)
        {
            using var k = Registry.CurrentUser.CreateSubKey(GameBarKey, true);
            if (s.PreviousGameModeExisted && s.PreviousGameMode is { } v) k.SetValue("AutoGameModeEnabled", v, RegistryValueKind.DWord);
            else k.DeleteValue("AutoGameModeEnabled", false);
            log.Add("✔ Configuração do Modo de Jogo restaurada.");
        }
        if (relaunchApps)
        {
            foreach (var path in s.ClosedApps.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); log.Add($"✔ Reaberto: {Path.GetFileName(path)}"); }
                catch (Exception ex) { log.Add($"⚠ {Path.GetFileName(path)}: {ex.Message}"); }
            }
        }
        State = new GamerState();
        JsonStore.Save(StateFile, State);
        Logger.Change("Gamer", "Gamer Boost desativado; configurações anteriores restauradas.");
        return log;
    }
}

/// <summary>
/// FPS via Intel PresentMon (ferramenta gratuita, licença MIT). O Windows não expõe FPS por API pública simples;
/// se "PresentMon.exe" estiver na pasta Tools do app, o FPS do jogo é medido via ETW. Requer administrador.
/// </summary>
public sealed class FpsMonitor : IDisposable
{
    private Process? _proc;
    private readonly Queue<(DateTime t, double ms)> _frames = new();
    private readonly object _sync = new();
    private int _msColumn = -1;

    public static string? FindPresentMon()
    {
        if (!Directory.Exists(AppPaths.Tools)) return null;
        return Directory.GetFiles(AppPaths.Tools, "PresentMon*.exe").FirstOrDefault();
    }

    public bool IsRunning => _proc is { HasExited: false };

    public string? Start(string processName)
    {
        var exe = FindPresentMon();
        if (exe is null) return "PresentMon não encontrado. Coloque PresentMon.exe na pasta 'Tools' do aplicativo para medir FPS.";
        if (!AdminHelper.IsAdmin) return "A medição de FPS requer executar como administrador.";
        Stop();
        try
        {
            var name = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName : processName + ".exe";
            _proc = Process.Start(new ProcessStartInfo(exe, $"--process_name {name} --output_stdout --stop_existing_session --session_name WindowsBoostPro --terminate_on_proc_exit")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            });
            if (_proc is null) return "Falha ao iniciar PresentMon.";
            _proc.OutputDataReceived += (_, e) => Parse(e.Data);
            _proc.BeginOutputReadLine();
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    private void Parse(string? line)
    {
        if (string.IsNullOrEmpty(line)) return;
        var cols = line.Split(',');
        if (_msColumn < 0)
        {
            _msColumn = Array.FindIndex(cols, c => c.Equals("MsBetweenPresents", StringComparison.OrdinalIgnoreCase) || c.Equals("FrameTime", StringComparison.OrdinalIgnoreCase) || c.Equals("msBetweenPresents", StringComparison.OrdinalIgnoreCase));
            return;
        }
        if (_msColumn < cols.Length && double.TryParse(cols[_msColumn], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ms) && ms > 0)
            lock (_sync)
            {
                _frames.Enqueue((DateTime.Now, ms));
                while (_frames.Count > 0 && (DateTime.Now - _frames.Peek().t).TotalSeconds > 2) _frames.Dequeue();
            }
    }

    public double? CurrentFps
    {
        get
        {
            lock (_sync)
            {
                var recent = _frames.Where(f => (DateTime.Now - f.t).TotalSeconds <= 1).ToList();
                if (recent.Count == 0) return null;
                return 1000.0 / recent.Average(f => f.ms);
            }
        }
    }

    public void Stop()
    {
        try { if (_proc is { HasExited: false }) _proc.Kill(true); } catch { }
        _proc?.Dispose();
        _proc = null;
        _msColumn = -1;
        lock (_sync) _frames.Clear();
    }

    public void Dispose() => Stop();
}
