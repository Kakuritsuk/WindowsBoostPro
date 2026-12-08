namespace WindowsBoostPro.Core.Infrastructure;

/// <summary>Pastas usadas pelo aplicativo (%LocalAppData%\WindowsBoostPro).</summary>
public static class AppPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowsBoostPro");

    public static string Logs => Ensure(Path.Combine(Root, "logs"));
    public static string Backups => Ensure(Path.Combine(Root, "backups"));
    public static string Reports => Ensure(Path.Combine(Root, "reports"));
    public static string Data => Ensure(Path.Combine(Root, "data"));
    public static string Temp => Ensure(Path.Combine(Root, "temp"));

    /// <summary>Pasta opcional de ferramentas externas (ex.: PresentMon.exe para FPS).</summary>
    public static string Tools => Path.Combine(AppContext.BaseDirectory, "Tools");

    private static string Ensure(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}
