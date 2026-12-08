using System.Diagnostics;
using System.Security.Principal;

namespace WindowsBoostPro.Core.Infrastructure;

public static class AdminHelper
{
    private static readonly Lazy<bool> _isAdmin = new(() =>
    {
        try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        catch { return false; }
    });

    public static bool IsAdmin => _isAdmin.Value;

    /// <summary>Reinicia o aplicativo com privilégios elevados (prompt do UAC). Retorna false se o usuário cancelar.</summary>
    public static bool RestartAsAdmin(string? arguments = null)
    {
        try
        {
            var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName;
            Process.Start(new ProcessStartInfo(exe, arguments ?? string.Empty) { UseShellExecute = true, Verb = "runas" });
            Logger.Info("Admin", "Aplicativo reiniciado com privilégios de administrador.");
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn("Admin", "Elevação cancelada ou falhou: " + ex.Message);
            return false;
        }
    }
}
