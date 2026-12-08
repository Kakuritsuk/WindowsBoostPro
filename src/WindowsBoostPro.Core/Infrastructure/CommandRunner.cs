using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace WindowsBoostPro.Core.Infrastructure;

public sealed record CommandResult(int ExitCode, string Output, bool TimedOut = false, bool Cancelled = false)
{
    public bool Success => ExitCode == 0 && !TimedOut && !Cancelled;
    public static CommandResult UacDenied => new(-1223, "Operação cancelada: a permissão de administrador (UAC) foi negada.", Cancelled: true);
}

/// <summary>
/// Executa ferramentas nativas do Windows (ipconfig, netsh, sfc, dism, chkdsk, powercfg, PowerShell...)
/// sem travar a interface, com captura de saída, timeout e elevação somente quando necessária.
/// </summary>
public static class CommandRunner
{
    private static readonly Encoding Oem;

    static CommandRunner()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { Oem = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
        catch { Oem = Encoding.UTF8; }
    }

    public static async Task<CommandResult> RunAsync(string fileName, string arguments, TimeSpan? timeout = null,
        CancellationToken ct = default, IProgress<string>? live = null, Encoding? encoding = null)
    {
        Logger.Info("Cmd", $"Executando: {fileName} {arguments}");
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = encoding ?? Oem,
            StandardErrorEncoding = encoding ?? Oem,
        };

        var output = new StringBuilder();
        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        void OnData(object _, DataReceivedEventArgs e)
        {
            if (e.Data is null) return;
            var line = e.Data.Replace("\0", string.Empty);
            lock (output) output.AppendLine(line);
            if (!string.IsNullOrWhiteSpace(line)) live?.Report(line);
        }
        proc.OutputDataReceived += OnData;
        proc.ErrorDataReceived += OnData;

        try
        {
            if (!proc.Start()) return new CommandResult(-1, "Não foi possível iniciar o processo.");
        }
        catch (Exception ex)
        {
            Logger.Error("Cmd", $"Falha ao iniciar {fileName}", ex);
            return new CommandResult(-1, ex.Message);
        }

        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var timeoutCts = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(10));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        try
        {
            await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            proc.WaitForExit(); // garante o flush dos eventos de saída
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            var timedOut = timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested;
            Logger.Warn("Cmd", $"{fileName} {(timedOut ? "excedeu o tempo limite" : "foi cancelado")}.");
            return new CommandResult(-1, output.ToString(), TimedOut: timedOut, Cancelled: !timedOut);
        }

        var result = new CommandResult(proc.ExitCode, output.ToString());
        Logger.Info("Cmd", $"{fileName} finalizado com código {proc.ExitCode}.");
        return result;
    }

    /// <summary>Executa um script PowerShell (codificado em Base64 para evitar problemas de aspas).</summary>
    public static Task<CommandResult> RunPowerShellAsync(string script, TimeSpan? timeout = null,
        CancellationToken ct = default, IProgress<string>? live = null)
    {
        var full = "$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        return RunAsync("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            timeout, ct, live, Encoding.UTF8);
    }

    /// <summary>
    /// Executa um comando com privilégios de administrador. Se o app já estiver elevado, executa diretamente;
    /// caso contrário solicita o UAC apenas para este comando e captura a saída através de arquivo temporário.
    /// </summary>
    public static async Task<CommandResult> RunElevatedAsync(string fileName, string arguments, TimeSpan? timeout = null,
        CancellationToken ct = default, IProgress<string>? live = null)
    {
        if (AdminHelper.IsAdmin) return await RunAsync(fileName, arguments, timeout, ct, live).ConfigureAwait(false);

        var id = Guid.NewGuid().ToString("N");
        var outFile = Path.Combine(AppPaths.Temp, $"{id}.out");
        var codeFile = Path.Combine(AppPaths.Temp, $"{id}.code");
        var cmdFile = Path.Combine(AppPaths.Temp, $"{id}.cmd");
        await File.WriteAllTextAsync(cmdFile,
            "@echo off\r\n" +
            $"\"{fileName}\" {arguments} > \"{outFile}\" 2>&1\r\n" +
            $"echo %errorlevel% > \"{codeFile}\"\r\n", Oem, ct).ConfigureAwait(false);

        Logger.Info("Cmd", $"Solicitando elevação para: {fileName} {arguments}");
        try
        {
            using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{cmdFile}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (proc is null) return new CommandResult(-1, "Falha ao iniciar processo elevado.");
            using var timeoutCts = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(30));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Logger.Warn("Cmd", "Usuário negou a elevação (UAC).");
            return CommandResult.UacDenied;
        }
        catch (OperationCanceledException)
        {
            return new CommandResult(-1, "Operação cancelada ou excedeu o tempo limite.", Cancelled: true);
        }
        catch (Exception ex)
        {
            Logger.Error("Cmd", "Falha na execução elevada", ex);
            return new CommandResult(-1, ex.Message);
        }
        finally
        {
            TryDelete(cmdFile);
        }

        var output = ReadSmart(outFile);
        int code = -1;
        try { int.TryParse(File.ReadAllText(codeFile).Trim(), out code); } catch { }
        TryDelete(outFile);
        TryDelete(codeFile);
        foreach (var line in output.Split('\n')) if (!string.IsNullOrWhiteSpace(line)) live?.Report(line.TrimEnd('\r'));
        Logger.Info("Cmd", $"{fileName} (elevado) finalizado com código {code}.");
        return new CommandResult(code, output);
    }

    public static Task<CommandResult> RunPowerShellElevatedAsync(string script, TimeSpan? timeout = null,
        CancellationToken ct = default, IProgress<string>? live = null)
    {
        if (AdminHelper.IsAdmin) return RunPowerShellAsync(script, timeout, ct, live);
        var full = "$ProgressPreference='SilentlyContinue'; " + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        return RunElevatedAsync("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            timeout, ct, live);
    }

    private static string ReadSmart(string file)
    {
        try
        {
            if (!File.Exists(file)) return string.Empty;
            var bytes = File.ReadAllBytes(file);
            // sfc/dism às vezes gravam UTF-16
            if (bytes.Length > 1 && bytes.Length % 2 == 0 && bytes.Skip(1).Take(40).Where((_, i) => i % 2 == 0).All(b => b == 0))
                return Encoding.Unicode.GetString(bytes).Replace("\0", string.Empty);
            var utf8 = new UTF8Encoding(false, true);
            try { return utf8.GetString(bytes).Replace("\0", string.Empty); }
            catch { return Oem.GetString(bytes).Replace("\0", string.Empty); }
        }
        catch { return string.Empty; }
    }

    private static void TryDelete(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); } catch { }
    }
}
