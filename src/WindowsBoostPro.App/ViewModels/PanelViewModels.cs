using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using WindowsBoostPro.App.Mvvm;
using WindowsBoostPro.App.Services;
using WindowsBoostPro.Core.Infrastructure;
using WindowsBoostPro.Core.Services;

namespace WindowsBoostPro.App.ViewModels;

/// <summary>Gerenciador de serviços (usado em System Boost e Ferramentas avançadas).</summary>
public sealed class ServicesPanelViewModel : ObservableObject
{
    public static ServicesPanelViewModel Shared { get; } = new();

    private string _filter = "";
    private bool _onlyRecommended;
    private ServiceInfo? _selected;
    private bool _loading;

    public ObservableCollection<ServiceInfo> Services { get; } = new();
    public ICollectionView View { get; }
    public ConsoleLog Log { get; } = new();
    public string Filter { get => _filter; set { Set(ref _filter, value); View.Refresh(); } }
    public bool OnlyRecommended { get => _onlyRecommended; set { Set(ref _onlyRecommended, value); View.Refresh(); } }
    public ServiceInfo? Selected { get => _selected; set => Set(ref _selected, value); }
    public bool IsLoading { get => _loading; private set => Set(ref _loading, value); }
    public int RecommendedCount => Services.Count(s => s.Recommendation is not null);
    public string[] StartTypes { get; } = { "Automático", "Automático (atrasado)", "Manual", "Desativado" };

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand ApplyRecommendationCommand { get; }
    public AsyncRelayCommand SetStartTypeCommand { get; }
    public AsyncRelayCommand StartCommand { get; }
    public AsyncRelayCommand StopCommand { get; }

    private ServicesPanelViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Services);
        View.Filter = o => o is ServiceInfo s && (!OnlyRecommended || s.Recommendation is not null) &&
                           (string.IsNullOrWhiteSpace(Filter) || s.DisplayName.Contains(Filter, StringComparison.OrdinalIgnoreCase) || s.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase));
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
        ApplyRecommendationCommand = new AsyncRelayCommand(async p =>
        {
            if (p is not ServiceInfo s || s.Recommendation is null) return;
            var rec = s.Recommendation;
            if (!Dialogs.Confirm($"Alterar '{s.DisplayName}'?",
                    $"{rec.Reason}\n\nCondição: {rec.Condition}\nNível: {rec.Safety}\n\nTipo de inicialização: {s.StartModeText} → {WindowsServicesManager.TargetText(rec.TargetStart)}\n\nO serviço não é removido e a alteração pode ser desfeita em Relatórios › Alterações.",
                    "Aplicar", danger: rec.Safety != SafetyLevel.Seguro)) return;
            await ChangeAsync(s, rec.TargetStart);
        });
        SetStartTypeCommand = new AsyncRelayCommand(async p =>
        {
            if (Selected is null || p is not string label) return;
            var target = label switch { "Automático" => "auto", "Automático (atrasado)" => "delayed-auto", "Manual" => "demand", _ => "disabled" };
            if (Selected.IsProtected) { Dialogs.Alert("Serviço protegido", $"'{Selected.DisplayName}' é essencial para o Windows ou para a segurança e não pode ser alterado pelo Windows Boost Pro."); return; }
            if (!Dialogs.Confirm($"Alterar '{Selected.DisplayName}'?",
                    $"Tipo de inicialização: {Selected.StartModeText} → {label}\n\n{(target == "disabled" ? "Desativar serviços pode fazer recursos do Windows ou de programas pararem de funcionar. Prefira 'Manual', que inicia o serviço quando ele é necessário.\n\n" : "")}Reversível em Relatórios › Alterações.",
                    "Alterar", danger: target == "disabled")) return;
            await ChangeAsync(Selected, target);
        }, _ => Selected is not null);
        StartCommand = new AsyncRelayCommand(async () => await ControlAsync(true), () => Selected is { State: "Stopped" });
        StopCommand = new AsyncRelayCommand(async () => await ControlAsync(false), () => Selected is { State: "Running", IsProtected: false });
    }

    public async Task EnsureLoadedAsync() { if (Services.Count == 0) await LoadAsync(); }

    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var list = await Task.Run(() => AppServices.Services.GetServices());
            Services.Clear();
            foreach (var s in list) Services.Add(s);
            OnPropertyChanged(nameof(RecommendedCount));
        }
        finally { IsLoading = false; }
    }

    private async Task ChangeAsync(ServiceInfo s, string target)
    {
        var r = await AppServices.Services.SetStartTypeAsync(s, target, Log.Progress);
        if (r.Success)
        {
            AppServices.History.AddOperation($"Serviço {s.DisplayName}", $"→ {WindowsServicesManager.TargetText(target)}");
            Notify.Success("Serviço alterado", $"{s.DisplayName} → {WindowsServicesManager.TargetText(target)}");
        }
        else if (!r.Cancelled) Notify.Error("Falha ao alterar serviço", r.Output.Trim());
        await LoadAsync();
    }

    private async Task ControlAsync(bool start)
    {
        if (Selected is null) return;
        if (!start && !Dialogs.Confirm($"Parar '{Selected.DisplayName}'?", "Recursos que dependem deste serviço podem parar até que ele seja iniciado novamente.", "Parar serviço", danger: true)) return;
        var r = await AppServices.Services.ControlAsync(Selected, start);
        Log.Append(r.Output.Trim());
        if (r.Success) Notify.Success(start ? "Serviço iniciado" : "Serviço parado", Selected.DisplayName);
        else if (!r.Cancelled) Notify.Error("Falha", r.Output.Trim());
        await LoadAsync();
    }
}

/// <summary>Programas instalados com dados de uso (System Boost e Ferramentas avançadas).</summary>
public sealed class ProgramsPanelViewModel : ObservableObject
{
    public static ProgramsPanelViewModel Shared { get; } = new();

    private string _filter = "";
    private bool _onlyRarely;
    private InstalledProgram? _selected;
    private bool _loading;

    public ObservableCollection<InstalledProgram> Programs { get; } = new();
    public ICollectionView View { get; }
    public string Filter { get => _filter; set { Set(ref _filter, value); View.Refresh(); } }
    public bool OnlyRarelyUsed { get => _onlyRarely; set { Set(ref _onlyRarely, value); View.Refresh(); } }
    public InstalledProgram? Selected { get => _selected; set => Set(ref _selected, value); }
    public bool IsLoading { get => _loading; private set => Set(ref _loading, value); }
    public string Summary => $"{Programs.Count} programas • {Programs.Count(p => p.IsRarelyUsed)} sem uso registrado há mais de 90 dias • {Fmt.Bytes(Programs.Sum(p => p.SizeBytes))} (tamanho informado)";

    public AsyncRelayCommand RefreshCommand { get; }
    public ICommand UninstallCommand { get; }
    public ICommand OpenLocationCommand { get; }

    private ProgramsPanelViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Programs);
        View.Filter = o => o is InstalledProgram p && (!OnlyRarelyUsed || p.IsRarelyUsed) &&
                           (string.IsNullOrWhiteSpace(Filter) || p.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase) || p.Publisher.Contains(Filter, StringComparison.OrdinalIgnoreCase));
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
        UninstallCommand = new RelayCommand(() =>
        {
            if (Selected is null) return;
            if (!Dialogs.Confirm($"Desinstalar {Selected.Name}?",
                    $"O desinstalador oficial do programa será aberto e conduzirá a remoção.\n\nEditor: {Selected.Publisher}\nVersão: {Selected.Version}\nÚltimo uso: {Selected.UsageText}\n\nDesinstalar remove o programa; para usá-lo novamente será necessário reinstalar.",
                    "Abrir desinstalador", danger: true)) return;
            if (!InstalledProgramsService.LaunchUninstaller(Selected, out var err)) Notify.Error("Não foi possível desinstalar", err);
            else AppServices.History.AddOperation("Desinstalador aberto", Selected.Name);
        }, () => Selected is not null);
        OpenLocationCommand = new RelayCommand(() =>
        {
            if (Selected is { InstallLocation.Length: > 0 }) StartupService.OpenFileLocation(Selected.InstallLocation.TrimEnd('\\') + "\\");
        }, () => Selected is { InstallLocation.Length: > 0 });
    }

    public async Task EnsureLoadedAsync() { if (Programs.Count == 0) await LoadAsync(); }

    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var list = await Task.Run(() => AppServices.Programs.GetPrograms());
            Programs.Clear();
            foreach (var p in list) Programs.Add(p);
            OnPropertyChanged(nameof(Summary));
        }
        finally { IsLoading = false; }
    }
}

/// <summary>Verificação de integridade (SFC/DISM).</summary>
public sealed class IntegrityPanelViewModel : ObservableObject
{
    public static IntegrityPanelViewModel Shared { get; } = new();
    private bool _running;
    private string _status = "Nenhuma verificação executada nesta sessão.";
    private CancellationTokenSource? _cts;

    public ConsoleLog Log { get; } = new();
    public bool IsRunning { get => _running; private set => Set(ref _running, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }

    public AsyncRelayCommand SfcVerifyCommand { get; }
    public AsyncRelayCommand SfcScanCommand { get; }
    public AsyncRelayCommand DismCheckCommand { get; }
    public AsyncRelayCommand DismScanCommand { get; }
    public AsyncRelayCommand DismRestoreCommand { get; }
    public AsyncRelayCommand DismCleanupCommand { get; }
    public ICommand CancelCommand { get; }

    private IntegrityPanelViewModel()
    {
        Func<object?, bool> can = _ => !IsRunning;
        SfcVerifyCommand = new AsyncRelayCommand(_ => Run("SFC /verifyonly (somente verificação)", ct => AppServices.Integrity.SfcVerifyAsync(Log.Progress, ct)), can);
        SfcScanCommand = new AsyncRelayCommand(async _ =>
        {
            if (!Dialogs.Confirm("Executar SFC /scannow?",
                    "O Verificador de Arquivos do Sistema analisa todos os arquivos protegidos do Windows e SUBSTITUI automaticamente os corrompidos por cópias originais.\n\n• Pode levar de 10 a 30 minutos.\n• Requer administrador.\n• Recomendado: rode DISM /RestoreHealth antes se o SFC não conseguir reparar.",
                    "Verificar e reparar")) return;
            await Run("SFC /scannow (verificar e reparar)", ct => AppServices.Integrity.SfcScanNowAsync(Log.Progress, ct));
        }, can);
        DismCheckCommand = new AsyncRelayCommand(_ => Run("DISM /CheckHealth (rápido)", ct => AppServices.Integrity.DismCheckAsync(Log.Progress, ct)), can);
        DismScanCommand = new AsyncRelayCommand(_ => Run("DISM /ScanHealth (completo, somente leitura)", ct => AppServices.Integrity.DismScanAsync(Log.Progress, ct)), can);
        DismRestoreCommand = new AsyncRelayCommand(async _ =>
        {
            if (!Dialogs.Confirm("Executar DISM /RestoreHealth?",
                    "Repara a imagem do Windows baixando componentes íntegros pelo Windows Update.\n\n• Requer internet e administrador.\n• Pode levar de 10 a 40 minutos.\n• Não remove programas nem arquivos pessoais.",
                    "Reparar imagem")) return;
            await Run("DISM /RestoreHealth (reparo)", ct => AppServices.Integrity.DismRestoreAsync(Log.Progress, ct));
        }, can);
        DismCleanupCommand = new AsyncRelayCommand(async _ =>
        {
            if (!Dialogs.Confirm("Limpar repositório de componentes?",
                    "Remove versões antigas de componentes substituídos por atualizações (WinSxS), liberando espaço.\n\n• Recurso oficial do Windows (DISM /StartComponentCleanup).\n• Após a limpeza, algumas atualizações antigas deixam de poder ser desinstaladas.\n• Pode levar vários minutos.",
                    "Limpar componentes", danger: true)) return;
            await Run("DISM /StartComponentCleanup", ct => AppServices.Integrity.DismComponentCleanupAsync(Log.Progress, ct));
        }, can);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsRunning);
    }

    private async Task Run(string name, Func<CancellationToken, Task<CommandResult>> action)
    {
        IsRunning = true;
        _cts = new CancellationTokenSource();
        Log.Clear();
        Log.Append($"▶ {name} — iniciado em {DateTime.Now:HH:mm:ss}");
        Status = $"Executando: {name}...";
        try
        {
            var r = await action(_cts.Token);
            Status = r.Cancelled && r.ExitCode == -1223 ? "Cancelado: permissão de administrador negada."
                : r.Success ? $"{name}: concluído com sucesso." : $"{name}: finalizado com código {r.ExitCode}. Veja o registro abaixo.";
            Log.Append($"■ Finalizado (código {r.ExitCode})");
            AppServices.History.AddOperation(name, r.Success ? "Concluído" : $"Código {r.ExitCode}", 0, r.Success);
            if (r.Success) Notify.Success("Verificação concluída", name);
            else if (!r.Cancelled) Notify.Warning("Verificação finalizada", Status);
        }
        finally
        {
            IsRunning = false;
            _cts = null;
        }
    }
}

/// <summary>Unidades: análise, otimização (TRIM/desfragmentação), CHKDSK e espaço em disco.</summary>
public sealed class DisksPanelViewModel : ObservableObject
{
    public static DisksPanelViewModel Shared { get; } = new();
    private DriveDetails? _selected;
    private bool _running;
    private bool _chkdskFoundIssues;
    private string _spaceRoot = "";
    private CancellationTokenSource? _cts;

    public ObservableCollection<DriveDetails> Drives { get; } = new();
    public ObservableCollection<FolderSize> Folders { get; } = new();
    public ConsoleLog Log { get; } = new();
    public DriveDetails? Selected { get => _selected; set { Set(ref _selected, value); SpaceRoot = value?.Letter + "\\"; } }
    public bool IsRunning { get => _running; private set => Set(ref _running, value); }
    public string SpaceRoot { get => _spaceRoot; set => Set(ref _spaceRoot, value); }
    public bool ChkdskFoundIssues { get => _chkdskFoundIssues; private set => Set(ref _chkdskFoundIssues, value); }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand AnalyzeCommand { get; }
    public AsyncRelayCommand OptimizeCommand { get; }
    public AsyncRelayCommand ChkdskCommand { get; }
    public AsyncRelayCommand SpotFixCommand { get; }
    public AsyncRelayCommand AnalyzeSpaceCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand CancelCommand { get; }

    private DisksPanelViewModel()
    {
        Func<object?, bool> can = _ => !IsRunning && Selected is not null;
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
        AnalyzeCommand = new AsyncRelayCommand(_ => Run($"Análise de otimização {Selected!.Letter}", ct => AppServices.Disks.AnalyzeAsync(Selected!.Letter, Log.Progress, ct)), can);
        OptimizeCommand = new AsyncRelayCommand(async _ =>
        {
            var d = Selected!;
            var what = d.MediaType switch
            {
                "SSD" => "Como esta unidade é um SSD, o Windows executará o TRIM (informa ao SSD os blocos livres). SSDs NÃO são desfragmentados.",
                "HDD" => "Como esta unidade é um HD mecânico, o Windows executará a desfragmentação. Pode levar bastante tempo; evite uso intenso do disco.",
                _ => "O Windows escolherá automaticamente o método adequado (TRIM para SSD, desfragmentação para HD).",
            };
            if (!Dialogs.Confirm($"Otimizar {d.Title}?", $"{what}\n\nFerramenta nativa: Otimizar Unidades (defrag.exe /O). Requer administrador.", "Otimizar")) return;
            await Run($"Otimização {d.Letter} ({d.OptimizeAction})", ct => AppServices.Disks.OptimizeAsync(d.Letter, Log.Progress, ct));
        }, can);
        ChkdskCommand = new AsyncRelayCommand(async _ =>
        {
            ChkdskFoundIssues = false;
            var r = await Run($"CHKDSK {Selected!.Letter} /scan (somente análise)", ct => AppServices.Disks.ChkdskScanAsync(Selected!.Letter, Log.Progress, ct));
            if (r is not null && !r.Success && !r.Cancelled)
            {
                ChkdskFoundIssues = true;
                Notify.Warning("CHKDSK encontrou problemas", "Revise o registro. Você pode agendar o reparo pontual (spotfix).");
            }
        }, can);
        SpotFixCommand = new AsyncRelayCommand(async _ =>
        {
            var d = Selected!;
            if (!Dialogs.Confirm($"Reparar {d.Letter} (CHKDSK /spotfix)?",
                    $"Corrige os problemas encontrados na análise.\n\n{(d.IsSystem ? "Por ser a unidade do sistema, o reparo será AGENDADO para a próxima reinicialização (leva poucos segundos na inicialização)." : "A unidade será desmontada brevemente; feche arquivos abertos nela.")}\n\nRecomendado ter backup dos dados importantes antes de qualquer reparo de disco.",
                    "Reparar", danger: true)) return;
            await Run($"CHKDSK {d.Letter} /spotfix", ct => AppServices.Disks.ChkdskSpotFixAsync(d.Letter, Log.Progress, ct));
        }, _ => !IsRunning && Selected is not null && ChkdskFoundIssues);
        AnalyzeSpaceCommand = new AsyncRelayCommand(async () =>
        {
            if (string.IsNullOrWhiteSpace(SpaceRoot) || !Directory.Exists(SpaceRoot)) { Notify.Warning("Pasta inválida", SpaceRoot); return; }
            IsRunning = true;
            _cts = new CancellationTokenSource();
            Folders.Clear();
            try
            {
                var list = await AppServices.Disks.AnalyzeSpaceAsync(SpaceRoot, Log.Progress, _cts.Token);
                foreach (var f in list) Folders.Add(f);
                Log.Append($"Análise de espaço concluída: {list.Count} itens.");
            }
            finally { IsRunning = false; _cts = null; }
        }, () => !IsRunning);
        OpenFolderCommand = new RelayCommand(p =>
        {
            if (p is not FolderSize f) return;
            if (Directory.Exists(f.Path)) SpaceRoot = f.Path;
            else StartupService.OpenFileLocation(f.Path);
        });
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsRunning);
    }

    public async Task EnsureLoadedAsync() { if (Drives.Count == 0) await LoadAsync(); }

    public async Task LoadAsync()
    {
        var list = await Task.Run(() => AppServices.Disks.GetDrives());
        Drives.Clear();
        foreach (var d in list) Drives.Add(d);
        Selected ??= Drives.FirstOrDefault(d => d.IsSystem) ?? Drives.FirstOrDefault();
    }

    private async Task<CommandResult?> Run(string name, Func<CancellationToken, Task<CommandResult>> action)
    {
        IsRunning = true;
        _cts = new CancellationTokenSource();
        Log.Clear();
        Log.Append($"▶ {name}");
        try
        {
            var r = await action(_cts.Token);
            Log.Append($"■ Finalizado (código {r.ExitCode})");
            AppServices.History.AddOperation(name, r.Success ? "Concluído" : $"Código {r.ExitCode}", 0, r.Success);
            if (r.Success) Notify.Success("Concluído", name);
            return r;
        }
        finally { IsRunning = false; _cts = null; }
    }
}
