using System.Windows;
using System.Windows.Threading;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.App;

public partial class App : Application
{
    private static Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Operação elevada pontual (sem interface): limpar cache de memória e sair
        if (e.Args.Contains(Core.Services.MemoryOptimizer.ElevatedArgument))
        {
            int code;
            try { code = Core.Services.MemoryOptimizer.PurgeInProcess(); }
            catch (Exception ex) { Logger.Error("RAM", "Falha na limpeza elevada", ex); code = 3; }
            Shutdown(code);
            return;
        }

        _singleInstance = new Mutex(true, @"Local\WindowsBoostPro.SingleInstance", out var created);
        if (!created && !e.Args.Contains("--allow-multiple"))
        {
            // Quando reiniciado como admin, a instância anterior ainda pode estar fechando: aguarda um pouco.
            bool acquired;
            try { acquired = _singleInstance.WaitOne(TimeSpan.FromSeconds(5)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired)
            {
                MessageBox.Show("O Windows Boost Pro já está em execução.", "Windows Boost Pro", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }
        }

        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Logger.Error("App", "Exceção não tratada", ex.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ex) => { Logger.Error("App", "Tarefa com exceção não observada", ex.Exception); ex.SetObserved(); };

        base.OnStartup(e);

        var win = AppServices.WindowsVersion;
        Logger.Info("App", $"Windows Boost Pro {Core.Services.SettingsService.CurrentVersion} iniciado • {win.FriendlyName} • Admin: {AdminHelper.IsAdmin}");
        ThemeService.Apply(AppServices.Settings.Settings.Theme);

        var main = new MainWindow();
        MainWindow = main;
        if (e.Args.Contains("--minimized") && AppServices.Settings.Settings.StartMinimized) main.WindowState = WindowState.Minimized;
        main.Show();

        if (!win.IsSupported)
            Dialogs.Alert("Versão do Windows não suportada", $"{win.FriendlyName}\n\nO Windows Boost Pro foi projetado para Windows 10 e 11. Algumas funções podem não funcionar.");
    }

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Logger.Error("App", "Erro na interface", e.Exception);
        Notify.Error("Erro inesperado", e.Exception.Message);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Logger.Info("App", "Aplicativo encerrado.");
        try { _singleInstance?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }
}
