using System.Reflection;
using System.Text.Json;
using Microsoft.Win32;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public sealed class AppSettings
{
    public string Theme { get; set; } = "Dark";
    public string Language { get; set; } = "pt-BR";
    public bool RunAtStartup { get; set; }
    public bool StartMinimized { get; set; }
    public bool CheckUpdates { get; set; } = true;
    // URL de um JSON { "version": "1.2.0", "url": "https://...", "notes": "..." } publicado pelo
    // distribuidor.
    public string UpdateManifestUrl { get; set; } = "";
    public bool Notifications { get; set; } = true;
    public bool CreateRestorePoint { get; set; } = true;
    public bool ConfirmDangerousActions { get; set; } = true;
    // Desligado por padrão: DNS em VPN/adaptador virtual (Radmin, Hamachi...) costuma travar jogos e launchers.
    public bool AllowVirtualAdapterDns { get; set; }
    public GamerProfile Gamer { get; set; } = new();
}

public sealed class SettingsService
{
    public static SettingsService Current { get; } = new();
    private const string FileName = "settings.json";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "WindowsBoostPro";

    public AppSettings Settings { get; }
    public event Action? Saved;

    private SettingsService() => Settings = JsonStore.Load<AppSettings>(FileName);

    public void Save()
    {
        JsonStore.Save(FileName, Settings);
        ApplyRunAtStartup();
        Saved?.Invoke();
    }

    private void ApplyRunAtStartup()
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (Settings.RunAtStartup)
            {
                var exe = Environment.ProcessPath ?? "";
                k.SetValue(RunValue, $"\"{exe}\" --minimized");
            }
            else k.DeleteValue(RunValue, false);
        }
        catch (Exception ex) { Logger.Warn("Configurações", "Inicialização automática: " + ex.Message); }
    }

    public static Version CurrentVersion => Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0);
}

public sealed record UpdateInfo(bool Available, string Version, string Url, string Notes, string Message);

public sealed class UpdateService
{
    public async Task<UpdateInfo> CheckAsync(string manifestUrl)
    {
        var current = SettingsService.CurrentVersion;
        if (string.IsNullOrWhiteSpace(manifestUrl))
            return new UpdateInfo(false, current.ToString(3), "", "", "Nenhum servidor de atualização configurado (defina 'UpdateManifestUrl' em settings.json).");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var json = await http.GetStringAsync(manifestUrl);
            using var doc = JsonDocument.Parse(json);
            var ver = doc.RootElement.GetProperty("version").GetString() ?? "0.0.0";
            var url = doc.RootElement.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
            var notes = doc.RootElement.TryGetProperty("notes", out var n) ? n.GetString() ?? "" : "";
            var available = Version.TryParse(ver, out var remote) && remote > current;
            return new UpdateInfo(available, ver, url, notes, available ? $"Nova versão {ver} disponível." : $"Você está na versão mais recente ({current.ToString(3)}).");
        }
        catch (Exception ex)
        {
            Logger.Warn("Atualização", ex.Message);
            return new UpdateInfo(false, current.ToString(3), "", "", "Não foi possível verificar atualizações: " + ex.Message);
        }
    }
}
