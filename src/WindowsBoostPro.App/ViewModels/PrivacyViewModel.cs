using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.ViewModels;

public sealed class PrivacyViewModel : PageViewModel
{
    public override string Title => "Privacidade e segurança";
    public override string Subtitle => "Analise permissões e configurações. Proteções de segurança nunca são desativadas — apenas verificadas.";

    public sealed record CapabilityItem(string Key, string Name);

    private SecurityOverview? _sec;
    private CapabilityItem _capability;

    public SecurityOverview? Security { get => _sec; private set { Set(ref _sec, value); OnPropertyChanged(nameof(ScoreText)); } }
    public string ScoreText => Security is null ? "—" : $"{Security.Findings.Count(f => f.Status == DiagStatus.Ok)} OK • {Security.Findings.Count(f => f.Status == DiagStatus.Warning)} avisos • {Security.Findings.Count(f => f.Status == DiagStatus.Fail)} críticos";
    public ObservableCollection<PrivacySetting> Settings { get; } = new();
    public ObservableCollection<AppPermission> Permissions { get; } = new();
    public CapabilityItem[] Capabilities { get; } = PrivacySecurityService.Capabilities.Select(c => new CapabilityItem(c.key, c.name)).ToArray();
    public CapabilityItem Capability { get => _capability; set { if (value is null) return; Set(ref _capability, value); LoadPermissions(); } }
    public string PrivacySummary => $"{Settings.Count(s => s.IsPrivate)} de {Settings.Count} configurações no modo mais privado";

    // ---- Verificação de processos ----
    private readonly ProcessSecurityScanner _scanner = new();
    private ProcessScanResult? _scan;
    private bool _showAll;
    private bool _scanning;
    private ProcessSecurityItem? _selectedProc;
    private string _scanStatus = "Clique em 'Verificar processos' para analisar tudo o que está em execução.";
    public ObservableCollection<ProcessSecurityItem> ProcessItems { get; } = new();
    public ObservableCollection<SvchostGroup> Svchosts { get; } = new();
    public ConsoleLog DefenderLog { get; } = new();
    public ProcessScanResult? Scan { get => _scan; private set { Set(ref _scan, value); OnPropertyChanged(nameof(ScanVerdict)); OnPropertyChanged(nameof(SvchostSummary)); } }
    public bool ShowAllProcesses { get => _showAll; set { Set(ref _showAll, value); FillProcessList(); } }
    public bool IsScanningProcesses { get => _scanning; private set => Set(ref _scanning, value); }
    public string ScanStatus { get => _scanStatus; private set => Set(ref _scanStatus, value); }
    public ProcessSecurityItem? SelectedProc { get => _selectedProc; set => Set(ref _selectedProc, value); }
    public string ScanVerdict => Scan is null ? "" : Scan.Suspicious > 0
        ? $"{Scan.Suspicious} processo(s) suspeito(s) — analise com o Microsoft Defender"
        : Scan.Warnings > 0 ? $"Nenhum processo suspeito • {Scan.Warnings} ponto(s) de atenção" : "Nenhum processo suspeito encontrado";
    public string SvchostSummary => Scan is null ? "" :
        $"{Scan.Svchosts.Count} svchost em execução • {Fmt.Bytes(Scan.Svchosts.Sum(s => s.WorkingSet))} no total • {Scan.Svchosts.Count(s => s.Legit)} legítimos (System32, iniciados pelo services.exe)";

    public AsyncRelayCommand ScanProcessesCommand { get; }
    public AsyncRelayCommand DefenderScanFileCommand { get; }
    public AsyncRelayCommand DefenderQuickScanCommand { get; }
    public ICommand OpenProcLocationCommand { get; }
    public ICommand KillProcCommand { get; }
    public ICommand SearchProcCommand { get; }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand ToggleSettingCommand { get; }
    public AsyncRelayCommand TogglePermissionCommand { get; }
    public ICommand OpenActionCommand { get; }
    public ICommand OpenSettingsCommand { get; }

    public PrivacyViewModel()
    {
        _capability = Capabilities[0];
        ScanProcessesCommand = new AsyncRelayCommand(ScanProcessesAsync);
        DefenderScanFileCommand = new AsyncRelayCommand(async () =>
        {
            var p = SelectedProc;
            if (p is null || p.Path.Length == 0) { Notify.Info("Selecione um processo", "Escolha um processo com caminho conhecido."); return; }
            DefenderLog.Clear();
            DefenderLog.Append($"▶ Microsoft Defender analisando {p.Path}...");
            var (clean, output) = await ProcessSecurityScanner.ScanFileAsync(p.Path, DefenderLog.Progress);
            DefenderLog.Append(output);
            AppServices.History.AddOperation("Análise do Defender", $"{p.Name}: {(clean ? "nenhuma ameaça" : "verifique o resultado")}", 0, clean);
            if (clean) Notify.Success("Nenhuma ameaça encontrada", $"{p.Name} foi analisado pelo Microsoft Defender.");
            else Notify.Warning("Resultado do Defender", "Veja o registro abaixo. Se houver ameaça, trate-a em Segurança do Windows.");
        });
        DefenderQuickScanCommand = new AsyncRelayCommand(async () =>
        {
            if (!Dialogs.Confirm("Verificação rápida do Microsoft Defender", "Verifica a memória, os programas de inicialização e os locais onde malwares costumam ficar. Leva de 2 a 10 minutos e você pode continuar usando o PC.\n\nSe algo for encontrado, o Defender trata a ameaça conforme as configurações dele.", "Iniciar verificação")) return;
            DefenderLog.Clear();
            DefenderLog.Append("▶ Verificação rápida do Microsoft Defender iniciada...");
            var (clean, output) = await ProcessSecurityScanner.QuickScanAsync(DefenderLog.Progress);
            DefenderLog.Append(output);
            AppServices.History.AddOperation("Verificação rápida do Defender", clean ? "Nenhuma ameaça" : "Verifique o resultado", 0, clean);
            if (clean) Notify.Success("Verificação concluída", "O Microsoft Defender não encontrou ameaças.");
            else Notify.Warning("Verificação concluída", "Veja o resultado e a Segurança do Windows.");
        });
        OpenProcLocationCommand = new RelayCommand(() => { if (SelectedProc is { Path.Length: > 0 } p) StartupService.OpenFileLocation(p.Path); }, () => SelectedProc is { Path.Length: > 0 });
        SearchProcCommand = new RelayCommand(() =>
        {
            if (SelectedProc is null) return;
            Open($"https://www.bing.com/search?q={Uri.EscapeDataString($"{SelectedProc.Name} {SelectedProc.Signature.Signer} processo é seguro")}");
        }, () => SelectedProc is not null);
        KillProcCommand = new RelayCommand(() =>
        {
            var p = SelectedProc;
            if (p is null) return;
            if (ProcessService.Critical.Contains(System.IO.Path.GetFileNameWithoutExtension(p.Name)) && p.Verdict != ProcessVerdict.Suspeito)
            { Dialogs.Alert("Processo protegido", $"{p.Name} é essencial para o Windows e não pode ser encerrado."); return; }
            if (!Dialogs.Confirm($"Encerrar {p.Name} (PID {p.Pid})?", $"{p.PathText}\n\nEncerrar não remove o programa. Se ele for malicioso, use o Microsoft Defender para removê-lo.", "Encerrar", danger: true)) return;
            var (_, errors) = ProcessService.Kill(new[] { p.Pid }, graceful: false);
            if (errors.Count > 0) Notify.Error("Falha ao encerrar", errors[0]); else Notify.Success("Processo encerrado", p.Name);
        }, () => SelectedProc is not null);
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
        ToggleSettingCommand = new AsyncRelayCommand(async p =>
        {
            if (p is not PrivacySetting s) return;
            var target = s.IsOn; // o CheckBox já refletiu o clique: IsOn contém o valor desejado
            if (s.RequiresAdmin && !AdminHelper.IsAdmin)
                Notify.Info("Permissão necessária", "Esta configuração vale para todo o computador; o Windows pedirá confirmação (UAC).");
            var ok = await s.ApplyAsync(target);
            if (!ok) { s.IsOn = !target; Notify.Error("Não foi possível alterar", s.Title); }
            else
            {
                AppServices.History.AddOperation("Privacidade", $"{s.Title}: {(target ? "ativado" : "desativado")}");
                Notify.Success("Privacidade atualizada", $"{s.Title}: {(target ? "ativado" : "desativado")}");
            }
            OnPropertyChanged(nameof(PrivacySummary));
        });
        TogglePermissionCommand = new AsyncRelayCommand(async p =>
        {
            if (p is not AppPermission a) return;
            var ok = await AppServices.Privacy.SetAppPermissionAsync(a, a.Allowed);
            if (!ok) { a.Allowed = !a.Allowed; Notify.Error("Falha", $"Não foi possível alterar a permissão de {a.AppName}."); }
            else Notify.Success("Permissão alterada", $"{a.AppName}: {(a.Allowed ? "permitido" : "negado")}");
        });
        OpenActionCommand = new RelayCommand(p => { if (p is SecurityFinding f) Open(f.ActionUri); });
        OpenSettingsCommand = new RelayCommand(p => Open(p?.ToString() ?? "ms-settings:privacy"));
    }

    protected override async Task LoadAsync()
    {
        await Busy("Analisando segurança e privacidade...", async () =>
        {
            Security = await Task.Run(() => AppServices.Privacy.GetSecurityOverview());
            var settings = await Task.Run(() => AppServices.Privacy.GetPrivacySettings());
            Settings.Clear();
            foreach (var s in settings) Settings.Add(s);
            LoadPermissions();
            OnPropertyChanged(nameof(PrivacySummary));
        });
        _ = AppServices.Hub.RefreshSecurityAsync();
    }

    private async Task ScanProcessesAsync()
    {
        IsScanningProcesses = true;
        try
        {
            var live = await Task.Run(() => AppServices.Processes.GetProcesses());
            await Task.Delay(1000);
            live = await Task.Run(() => AppServices.Processes.GetProcesses()); // 2ª amostra para medir CPU
            var progress = new Progress<string>(s => ScanStatus = s);
            Scan = await _scanner.ScanAsync(live, progress);
            FillProcessList();
            Svchosts.Clear();
            foreach (var s in Scan.Svchosts) Svchosts.Add(s);
            ScanStatus = $"{Scan.Items.Count} processos • {Scan.UniqueFiles} executáveis verificados • {Scan.Trusted} confiáveis, {Scan.Warnings} atenção, {Scan.Suspicious} suspeitos" +
                         (Scan.NoAccess > 0 ? $", {Scan.NoAccess} protegidos (execute como administrador para ver)" : "");
            AppServices.History.AddOperation("Verificação de processos", ScanVerdict, 0, Scan.Suspicious == 0);
            if (Scan.Suspicious > 0) Notify.Warning("Processos suspeitos", ScanVerdict);
            else Notify.Success("Verificação de processos", ScanVerdict);
        }
        finally { IsScanningProcesses = false; }
    }

    private void FillProcessList()
    {
        ProcessItems.Clear();
        if (Scan is null) return;
        foreach (var i in Scan.Items.Where(i => ShowAllProcesses || i.Verdict is ProcessVerdict.Suspeito or ProcessVerdict.Atencao)) ProcessItems.Add(i);
    }

    private void LoadPermissions()
    {
        Permissions.Clear();
        foreach (var p in AppServices.Privacy.GetAppPermissions(Capability.Key)) Permissions.Add(p);
    }

    private static void Open(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { Notify.Error("Não foi possível abrir", ex.Message); }
    }
}
