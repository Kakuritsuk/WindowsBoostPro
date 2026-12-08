using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.ViewModels;

public sealed class StartupViewModel : PageViewModel
{
    public override string Title => "Inicialização";
    public override string Subtitle => "Controle o que abre junto com o Windows. Desativar não exclui nada e pode ser revertido a qualquer momento.";

    private StartupEntry? _selected;
    private string _bootText = "Carregando...";
    private bool _restorePointCreated;

    public ObservableCollection<StartupEntry> Entries { get; } = new();
    public StartupEntry? Selected { get => _selected; set => Set(ref _selected, value); }
    public string BootText { get => _bootText; private set => Set(ref _bootText, value); }
    public int EnabledCount => Entries.Count(e => e.Enabled);
    public int DisabledCount => Entries.Count(e => !e.Enabled);

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand ToggleCommand { get; }
    public ICommand OpenLocationCommand { get; }
    public ICommand InfoCommand { get; }
    public AsyncRelayCommand CreateRestorePointCommand { get; }

    public StartupViewModel()
    {
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
        ToggleCommand = new AsyncRelayCommand(async p =>
        {
            if (p is not StartupEntry e) return;
            var enable = !e.Enabled;
            if (!enable && e.IsMicrosoft && !Dialogs.Confirm($"Desativar '{e.Name}'?",
                    $"Este item é da Microsoft ({e.Publisher}). Alguns componentes do Windows/Office dependem dele. Desative somente se souber o que ele faz.\n\nVocê pode reativá-lo depois aqui mesmo.",
                    "Desativar", danger: true)) { e.NotifyEnabled(); return; }
            if (!_restorePointCreated && e.RequiresAdmin && AppServices.Settings.Settings.CreateRestorePoint)
            {
                _restorePointCreated = await AppServices.EnsureRestorePointAsync("Alterações na inicialização");
                if (!_restorePointCreated) { e.NotifyEnabled(); return; }
            }
            var ok = await AppServices.Startup.SetEnabledAsync(e, enable);
            if (ok)
            {
                AppServices.History.AddOperation(enable ? "Inicialização reativada" : "Removido da inicialização", e.Name);
                Notify.Success(enable ? "Reativado" : "Desativado", $"{e.Name} {(enable ? "voltará a" : "não vai mais")} iniciar com o Windows.");
            }
            else Notify.Error("Falha ao alterar", $"Não foi possível alterar {e.Name}." + (e.RequiresAdmin ? " Este item requer administrador." : ""));
            e.NotifyEnabled();
            RaiseCounts();
        });
        OpenLocationCommand = new RelayCommand(p => { if (p is StartupEntry e) StartupService.OpenFileLocation(e.ExecutablePath); });
        InfoCommand = new RelayCommand(p =>
        {
            if (p is not StartupEntry e) return;
            string version = "—", size = "—", product = "—";
            try
            {
                if (File.Exists(e.ExecutablePath))
                {
                    var vi = FileVersionInfo.GetVersionInfo(e.ExecutablePath);
                    version = vi.FileVersion ?? "—";
                    product = vi.ProductName ?? "—";
                    size = Fmt.Bytes(new FileInfo(e.ExecutablePath).Length);
                }
            }
            catch { }
            var ok = Dialogs.Confirm(e.Name,
                $"Produto: {product}\nEditor: {e.Publisher}\nDescrição: {(string.IsNullOrEmpty(e.Description) ? "—" : e.Description)}\nVersão: {version}\nTamanho: {size}\n\nComando: {e.Command}\nLocal: {e.Location}\nImpacto na inicialização: {e.Impact}\nArquivo existe: {(e.FileExists ? "sim" : "NÃO (entrada órfã)")}",
                "Pesquisar na web", cancelText: "Fechar");
            if (ok)
            {
                var q = Uri.EscapeDataString($"{Path.GetFileName(e.ExecutablePath)} {e.Publisher} o que é inicialização");
                try { Process.Start(new ProcessStartInfo($"https://www.bing.com/search?q={q}") { UseShellExecute = true }); } catch { }
            }
        });
        CreateRestorePointCommand = new AsyncRelayCommand(async () =>
        {
            var (ok, msg) = await AppServices.RestorePoints.CreateAsync("Windows Boost Pro: antes de alterar a inicialização");
            if (ok) { _restorePointCreated = true; Notify.Success("Ponto de restauração criado", msg); }
            else Notify.Warning("Ponto de restauração", msg);
        });
    }

    protected override async Task LoadAsync()
    {
        var entries = await Task.Run(() => AppServices.Startup.GetEntries());
        var boot = await Task.Run(() => AppServices.SystemInfo.GetBootInfo());
        AppServices.Startup.ApplyBootImpact(entries, boot);
        Entries.Clear();
        foreach (var e in entries.OrderByDescending(e => e.Enabled).ThenByDescending(e => e.ImpactMs ?? 0).ThenBy(e => e.Name)) Entries.Add(e);
        BootText = boot.Unavailable ?? (boot.LastBootMs is { } ms
            ? $"Última inicialização: {ms / 1000:0.0} s (medida pelo Windows em {boot.When:dd/MM HH:mm}){(boot.PostBootMs is { } p ? $" • pós-inicialização: {p / 1000:0.0} s" : "")}"
            : "O Windows ainda não registrou o tempo de inicialização.");
        RaiseCounts();
    }

    protected override Task RefreshOnReturnAsync() => LoadAsync();

    private void RaiseCounts() { OnPropertyChanged(nameof(EnabledCount)); OnPropertyChanged(nameof(DisabledCount)); }
}
