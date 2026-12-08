using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public enum SafetyLevel { Seguro, Moderado, Avancado, Informativo }

public sealed class ServiceInfo
{
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string State { get; init; } = "";
    public string StartMode { get; init; } = "";
    public bool DelayedAutoStart { get; init; }
    public string Description { get; init; } = "";
    public string PathName { get; init; } = "";
    public bool IsProtected { get; init; }
    public bool IsMicrosoft { get; init; }
    public ServiceRecommendation? Recommendation { get; init; }
    public string StateText => State switch { "Running" => "Em execução", "Stopped" => "Parado", _ => State };
    public string StartModeText => StartMode switch
    {
        "Auto" => DelayedAutoStart ? "Automático (atrasado)" : "Automático",
        "Manual" => "Manual",
        "Disabled" => "Desativado",
        "Boot" or "System" => "Sistema",
        _ => StartMode,
    };
    public string ProtectionText => IsProtected ? "Essencial (protegido)" : "";
}

public sealed record ServiceRecommendation(string Service, string TargetStart, SafetyLevel Safety, string Reason, string Condition);

/// <summary>
/// Gerenciador de serviços. Serviços essenciais e de segurança são bloqueados no código e nunca podem ser alterados.
/// </summary>
public sealed class WindowsServicesManager
{
    /// <summary>Serviços que o aplicativo NUNCA altera (segurança, atualização, rede, núcleo do sistema).</summary>
    public static readonly HashSet<string> ProtectedServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "WinDefend", "WdNisSvc", "WdNisDrv", "WdFilter", "WdBoot", "Sense", "SecurityHealthService", "wscsvc", "mpssvc", "BFE", "MDCoreSvc",
        "wuauserv", "UsoSvc", "WaaSMedicSvc", "BITS", "CryptSvc", "TrustedInstaller", "DoSvc",
        "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "EventLog", "Schedule", "Winmgmt", "ProfSvc", "Power", "PlugPlay", "SamSs",
        "Dhcp", "Dnscache", "nsi", "NlaSvc", "netprofm", "LanmanWorkstation", "Wcmsvc", "WlanSvc", "WinHttpAutoProxySvc", "iphlpsvc",
        "AudioSrv", "AudioEndpointBuilder", "gpsvc", "CoreMessagingRegistrar", "SystemEventsBroker", "StateRepository", "AppXSvc",
        "ClipSVC", "BrokerInfrastructure", "Themes", "UserManager", "KeyIso", "VaultSvc", "Appinfo", "msiserver", "EventSystem",
        "FontCache", "ShellHWDetection", "TimeBrokerSvc", "TokenBroker", "camsvc", "AppIDSvc", "SgrmBroker", "WinRM", "VaultSvc",
        "Netlogon", "LanmanServer", "SENS", "DeviceInstall", "DispBrokerDesktopSvc", "DisplayEnhancementService", "WpnService",
        "SysMain", "Wcncsvc", "WSearch", "TrkWks_", "embeddedmode", "InstallService", "LicenseManager", "NgcSvc", "NgcCtnrSvc",
    };

    /// <summary>Serviços opcionais com recomendação justificada. Só aparecem se estiverem em "Automático".</summary>
    public static readonly ServiceRecommendation[] Recommendations =
    {
        new("RemoteRegistry", "disabled", SafetyLevel.Seguro, "Permite editar o registro remotamente. Desativar reduz a superfície de ataque.", "Não use administração remota do registro."),
        new("RetailDemo", "disabled", SafetyLevel.Seguro, "Serviço de modo de demonstração de lojas.", "Sempre seguro em computadores pessoais."),
        new("Fax", "demand", SafetyLevel.Seguro, "Envio/recebimento de fax.", "Se você não usa fax."),
        new("MapsBroker", "demand", SafetyLevel.Seguro, "Gerenciador de mapas offline; em Manual continua funcionando quando o app Mapas abrir.", "Sempre seguro (Manual)."),
        new("TrkWks", "demand", SafetyLevel.Seguro, "Rastreia atalhos de arquivos movidos entre volumes NTFS de rede.", "Sempre seguro (Manual)."),
        new("WMPNetworkSvc", "demand", SafetyLevel.Seguro, "Compartilhamento de mídia do Windows Media Player.", "Se você não compartilha mídia na rede."),
        new("DiagTrack", "demand", SafetyLevel.Moderado, "Experiências do usuário conectado e telemetria. Não afeta o Windows Update nem a segurança.", "Reduz envio de dados de diagnóstico."),
        new("dmwappushservice", "demand", SafetyLevel.Moderado, "Roteamento de mensagens push WAP (telemetria/MDM).", "Se o PC não é gerenciado por empresa (MDM)."),
        new("Spooler", "demand", SafetyLevel.Moderado, "Spooler de impressão.", "Somente se você NÃO usa impressoras — em Manual, inicia ao imprimir."),
        new("PrintNotify", "demand", SafetyLevel.Moderado, "Notificações de impressora.", "Se você não usa impressoras."),
        new("XblAuthManager", "demand", SafetyLevel.Moderado, "Autenticação Xbox Live.", "Se não usa Xbox app / Game Pass."),
        new("XblGameSave", "demand", SafetyLevel.Moderado, "Salvamento em nuvem Xbox Live.", "Se não usa Xbox app / Game Pass."),
        new("XboxNetApiSvc", "demand", SafetyLevel.Moderado, "Rede Xbox Live.", "Se não usa Xbox app / Game Pass."),
        new("SharedAccess", "demand", SafetyLevel.Moderado, "Compartilhamento de conexão com a internet (ICS).", "Se você não compartilha sua internet / hotspot."),
        new("lfsvc", "demand", SafetyLevel.Avancado, "Serviço de geolocalização.", "Se você não usa localização (mapas, clima, Encontrar meu dispositivo)."),
        new("WbioSrvc", "demand", SafetyLevel.Avancado, "Biometria do Windows (Windows Hello digital/rosto).", "Somente se o PC não usa Windows Hello biométrico."),
    };

    public List<ServiceInfo> GetServices()
    {
        var recs = Recommendations.ToDictionary(r => r.Service, StringComparer.OrdinalIgnoreCase);
        var list = new List<ServiceInfo>();
        foreach (var s in Wmi.Query("SELECT Name, DisplayName, State, StartMode, DelayedAutoStart, Description, PathName FROM Win32_Service"))
        {
            var name = s.Str("Name");
            var path = s.Str("PathName");
            var mode = s.Str("StartMode");
            recs.TryGetValue(name, out var rec);
            list.Add(new ServiceInfo
            {
                Name = name,
                DisplayName = s.Str("DisplayName"),
                State = s.Str("State"),
                StartMode = mode,
                DelayedAutoStart = s.Get<bool>("DelayedAutoStart"),
                Description = s.Str("Description"),
                PathName = path,
                IsProtected = IsProtected(name),
                IsMicrosoft = path.Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase),
                Recommendation = rec is not null && mode == "Auto" ? rec : null,
            });
        }
        return list.OrderBy(s => s.DisplayName).ToList();
    }

    public static bool IsProtected(string name) =>
        ProtectedServices.Contains(name) || name.StartsWith("Wd", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Defender", StringComparison.OrdinalIgnoreCase) || name.Contains('_'); // serviços por usuário (ex.: CDPUserSvc_xxxx)

    /// <summary>Altera o tipo de inicialização (auto|demand|disabled|delayed-auto) com registro para desfazer.</summary>
    public async Task<CommandResult> SetStartTypeAsync(ServiceInfo svc, string target, IProgress<string>? progress = null)
    {
        if (svc.IsProtected) return new CommandResult(-1, $"O serviço {svc.DisplayName} é essencial e não pode ser alterado por segurança.");
        var old = svc.StartMode switch
        {
            "Auto" => svc.DelayedAutoStart ? "delayed-auto" : "auto",
            "Manual" => "demand",
            "Disabled" => "disabled",
            _ => "demand",
        };
        var r = await CommandRunner.RunElevatedAsync("sc.exe", $"config \"{svc.Name}\" start= {target}", TimeSpan.FromSeconds(60), live: progress);
        if (r.Success)
        {
            ChangeTracker.Current.Record(new ChangeRecord
            {
                Category = "Serviços",
                Description = $"Serviço '{svc.DisplayName}': {svc.StartModeText} → {TargetText(target)}",
                Kind = ChangeKind.ServiceStartType,
                Data = new() { ["service"] = svc.Name, ["oldStart"] = old, ["newStart"] = target },
            });
        }
        return r;
    }

    public async Task<CommandResult> ControlAsync(ServiceInfo svc, bool start)
    {
        if (svc.IsProtected && !start) return new CommandResult(-1, $"O serviço {svc.DisplayName} é essencial e não pode ser parado.");
        var r = await CommandRunner.RunElevatedAsync("sc.exe", $"{(start ? "start" : "stop")} \"{svc.Name}\"", TimeSpan.FromSeconds(60));
        if (r.Success)
            ChangeTracker.Current.Record(new ChangeRecord { Category = "Serviços", Description = $"Serviço '{svc.DisplayName}' {(start ? "iniciado" : "parado")} manualmente", Kind = ChangeKind.Informational });
        return r;
    }

    public static string TargetText(string target) => target switch
    {
        "auto" => "Automático", "delayed-auto" => "Automático (atrasado)", "demand" => "Manual", "disabled" => "Desativado", _ => target,
    };
}
