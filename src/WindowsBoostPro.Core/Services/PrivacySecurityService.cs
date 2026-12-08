using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Win32;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public sealed class SecurityOverview
{
    public bool AntivirusActive { get; init; }
    public string AntivirusName { get; init; } = "Desconhecido";
    public bool RealTimeProtection { get; init; }
    public DateTime? SignatureUpdated { get; init; }
    public bool? TamperProtection { get; init; }
    public bool FirewallActive { get; init; }
    public string FirewallDetail { get; init; } = "";
    public List<SecurityFinding> Findings { get; init; } = new();
}

public sealed class SecurityFinding
{
    public string Title { get; init; } = "";
    public DiagStatus Status { get; init; }
    public string Detail { get; init; } = "";
    public string ActionText { get; init; } = "";
    public string ActionUri { get; init; } = "";
    public bool HasAction => !string.IsNullOrEmpty(ActionUri);
}

public sealed class PrivacySetting : INotifyPropertyChanged
{
    private bool _isOn;
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string Category { get; init; } = "";
    public bool RequiresAdmin { get; init; }
    /// <summary>Valor recomendado para mais privacidade.</summary>
    public bool PrivateValue { get; init; }
    public bool IsOn { get => _isOn; set { if (_isOn != value) { _isOn = value; OnChanged(); OnChanged(nameof(IsPrivate)); } } }
    public bool IsPrivate => IsOn == PrivateValue;
    internal Func<bool, Task<bool>>? Apply { get; init; }
    public Task<bool> ApplyAsync(bool on) => Apply?.Invoke(on) ?? Task.FromResult(false);
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public sealed class AppPermission : INotifyPropertyChanged
{
    private bool _allowed;
    public string Capability { get; init; } = "";
    public string AppName { get; init; } = "";
    public string KeyPath { get; init; } = "";
    public bool IsDesktopApp { get; init; }
    public DateTime? LastUsed { get; init; }
    public string LastUsedText => LastUsed?.ToString("dd/MM/yyyy HH:mm") ?? "Nunca / sem registro";
    public bool Allowed { get => _allowed; set { if (_allowed != value) { _allowed = value; OnChanged(); } } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>
/// Privacidade e segurança: somente leitura para proteções de segurança (Defender/Firewall nunca são desativados);
/// alterações de privacidade usam apenas as opções oficiais que o próprio app Configurações expõe.
/// </summary>
public sealed class PrivacySecurityService
{
    private const string ConsentStore = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";

    public static readonly (string key, string name)[] Capabilities =
    {
        ("location", "Localização"), ("webcam", "Câmera"), ("microphone", "Microfone"), ("contacts", "Contatos"),
        ("appointments", "Calendário"), ("userNotificationListener", "Notificações"), ("documentsLibrary", "Documentos"),
        ("picturesLibrary", "Imagens"), ("videosLibrary", "Vídeos"), ("broadFileSystemAccess", "Sistema de arquivos"),
        ("phoneCall", "Chamadas"), ("radios", "Rádios (Bluetooth/Wi-Fi)"),
    };

    // ------------------------------------------------------------ Segurança

    public SecurityOverview GetSecurityOverview()
    {
        var findings = new List<SecurityFinding>();

        // Antivírus: Defender (WMI) ou produto de terceiros (Central de Segurança)
        bool avActive = false, rtp = false;
        string avName = "Microsoft Defender";
        DateTime? sig = null;
        bool? tamper = null;
        var mp = Wmi.Query("SELECT AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureLastUpdated, IsTamperProtected, AMRunningMode FROM MSFT_MpComputerStatus", @"root\Microsoft\Windows\Defender");
        if (mp.Count > 0)
        {
            var m = mp[0];
            avActive = m.Get<bool>("AntivirusEnabled");
            rtp = m.Get<bool>("RealTimeProtectionEnabled");
            tamper = m.Get<bool>("IsTamperProtected");
            try { sig = System.Management.ManagementDateTimeConverter.ToDateTime(m.Str("AntivirusSignatureLastUpdated")); } catch { }
            var mode = m.Str("AMRunningMode");
            if (mode.Contains("Passive", StringComparison.OrdinalIgnoreCase)) { avActive = false; avName = "Microsoft Defender (modo passivo)"; }
        }
        foreach (var av in Wmi.Query("SELECT displayName, productState FROM AntiVirusProduct", @"root\SecurityCenter2"))
        {
            var state = av.Get<uint>("productState");
            var enabled = ((state >> 12) & 0xF) == 1;
            var name = av.Str("displayName");
            if (enabled && !name.Contains("Defender", StringComparison.OrdinalIgnoreCase)) { avActive = true; rtp = true; avName = name; }
            else if (enabled && name.Contains("Defender", StringComparison.OrdinalIgnoreCase)) avActive = true;
        }

        findings.Add(avActive && rtp
            ? new SecurityFinding { Title = "Antivírus", Status = DiagStatus.Ok, Detail = $"{avName}: ativo, proteção em tempo real ligada." }
            : new SecurityFinding { Title = "Antivírus", Status = DiagStatus.Fail, Detail = $"{avName}: proteção em tempo real desligada.", ActionText = "Abrir Segurança do Windows", ActionUri = "windowsdefender://threat" });
        if (sig is not null && (DateTime.Now - sig.Value).TotalDays > 7)
            findings.Add(new SecurityFinding { Title = "Definições de vírus", Status = DiagStatus.Warning, Detail = $"Última atualização em {sig:dd/MM/yyyy}.", ActionText = "Verificar atualizações", ActionUri = "windowsdefender://threat" });
        if (tamper == false && avName.StartsWith("Microsoft"))
            findings.Add(new SecurityFinding { Title = "Proteção contra adulteração", Status = DiagStatus.Warning, Detail = "Desativada: programas podem alterar as configurações do Defender.", ActionText = "Abrir configurações", ActionUri = "windowsdefender://threatsettings" });

        // Firewall
        var profiles = new[] { ("DomainProfile", "Domínio"), ("StandardProfile", "Privada"), ("PublicProfile", "Pública") };
        var off = new List<string>();
        foreach (var (key, name) in profiles)
            if (RegistryHelper.ReadInt("HKLM", $@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\{key}", "EnableFirewall") == 0) off.Add(name);
        bool thirdFw = Wmi.Query("SELECT displayName, productState FROM FirewallProduct", @"root\SecurityCenter2").Any(f => ((f.Get<uint>("productState") >> 12) & 0xF) == 1);
        bool fwActive = off.Count == 0 || thirdFw;
        findings.Add(fwActive
            ? new SecurityFinding { Title = "Firewall", Status = DiagStatus.Ok, Detail = thirdFw && off.Count > 0 ? "Firewall de terceiros ativo." : "Ativo em todos os perfis de rede." }
            : new SecurityFinding { Title = "Firewall", Status = DiagStatus.Fail, Detail = "Desativado nos perfis: " + string.Join(", ", off), ActionText = "Abrir Firewall", ActionUri = "windowsdefender://network" });

        // UAC
        var lua = RegistryHelper.ReadInt("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA");
        var prompt = RegistryHelper.ReadInt("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "ConsentPromptBehaviorAdmin");
        if (lua == 0) findings.Add(new SecurityFinding { Title = "Controle de Conta de Usuário (UAC)", Status = DiagStatus.Fail, Detail = "UAC desativado: qualquer programa roda com privilégios totais.", ActionText = "Abrir configurações do UAC", ActionUri = "UserAccountControlSettings.exe" });
        else if (prompt == 0) findings.Add(new SecurityFinding { Title = "Controle de Conta de Usuário (UAC)", Status = DiagStatus.Warning, Detail = "UAC eleva sem perguntar (nível mínimo).", ActionText = "Abrir configurações do UAC", ActionUri = "UserAccountControlSettings.exe" });
        else findings.Add(new SecurityFinding { Title = "Controle de Conta de Usuário (UAC)", Status = DiagStatus.Ok, Detail = "Ativado." });

        // SMBv1
        using (var smb1 = RegistryHelper.Base(RegistryHive.LocalMachine).OpenSubKey(@"SYSTEM\CurrentControlSet\Services\mrxsmb10"))
        {
            var start = smb1?.GetValue("Start") as int?;
            if (smb1 is not null && start != 4)
                findings.Add(new SecurityFinding { Title = "SMBv1", Status = DiagStatus.Warning, Detail = "Protocolo SMB 1.0 instalado (obsoleto e explorado por ransomware).", ActionText = "Recursos do Windows", ActionUri = "optionalfeatures.exe" });
        }

        // Área de Trabalho Remota
        if (RegistryHelper.ReadInt("HKLM", @"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections") == 0)
            findings.Add(new SecurityFinding { Title = "Área de Trabalho Remota", Status = DiagStatus.Info, Detail = "Conexões remotas permitidas. Desative se não usar.", ActionText = "Abrir configurações", ActionUri = "ms-settings:remotedesktop" });

        // Registro remoto
        var rr = Wmi.Query("SELECT State, StartMode FROM Win32_Service WHERE Name='RemoteRegistry'");
        if (rr.Count > 0 && rr[0].Str("StartMode") == "Auto")
            findings.Add(new SecurityFinding { Title = "Registro remoto", Status = DiagStatus.Warning, Detail = "Serviço de Registro Remoto em inicialização automática.", ActionText = "Ver em Serviços", ActionUri = "services.msc" });

        // Conta Convidado
        var guest = Wmi.Query("SELECT Name, Disabled, SID FROM Win32_UserAccount WHERE LocalAccount=True");
        if (guest.Any(g => g.Str("SID").EndsWith("-501") && !g.Get<bool>("Disabled")))
            findings.Add(new SecurityFinding { Title = "Conta Convidado", Status = DiagStatus.Warning, Detail = "A conta Convidado está habilitada." });

        // Windows Update
        var pause = RegistryHelper.ReadString("HKLM", @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "PauseUpdatesExpiryTime");
        if (DateTime.TryParse(pause, out var pauseUntil) && pauseUntil > DateTime.Now)
            findings.Add(new SecurityFinding { Title = "Windows Update", Status = DiagStatus.Warning, Detail = $"Atualizações pausadas até {pauseUntil:dd/MM/yyyy}.", ActionText = "Abrir Windows Update", ActionUri = "ms-settings:windowsupdate" });
        var hotfix = Wmi.Query("SELECT InstalledOn FROM Win32_QuickFixEngineering")
            .Select(h => DateTime.TryParse(h.Str("InstalledOn"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : (DateTime?)null)
            .Where(d => d is not null).Max();
        if (hotfix is not null && (DateTime.Now - hotfix.Value).TotalDays > 60)
            findings.Add(new SecurityFinding { Title = "Atualizações", Status = DiagStatus.Warning, Detail = $"Última atualização instalada em {hotfix:dd/MM/yyyy}.", ActionText = "Abrir Windows Update", ActionUri = "ms-settings:windowsupdate" });
        if (RegistryHelper.Base(RegistryHive.LocalMachine).OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired") is { } rk)
        {
            rk.Dispose();
            findings.Add(new SecurityFinding { Title = "Reinicialização pendente", Status = DiagStatus.Info, Detail = "Há atualizações aguardando reinicialização." });
        }

        // Secure Boot
        var sb = RegistryHelper.ReadInt("HKLM", @"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled");
        if (sb == 0) findings.Add(new SecurityFinding { Title = "Inicialização Segura", Status = DiagStatus.Info, Detail = "Secure Boot desativado no firmware (UEFI)." });

        return new SecurityOverview
        {
            AntivirusActive = avActive, AntivirusName = avName, RealTimeProtection = rtp, SignatureUpdated = sig, TamperProtection = tamper,
            FirewallActive = fwActive, FirewallDetail = off.Count == 0 ? "Todos os perfis ativos" : "Desativado: " + string.Join(", ", off),
            Findings = findings.OrderBy(f => f.Status switch { DiagStatus.Fail => 0, DiagStatus.Warning => 1, DiagStatus.Info => 2, _ => 3 }).ToList(),
        };
    }

    // ------------------------------------------------------------ Privacidade

    public List<PrivacySetting> GetPrivacySettings()
    {
        var ct = ChangeTracker.Current;
        var list = new List<PrivacySetting>();

        PrivacySetting Reg(string key, string title, string desc, string cat, string hive, string sub, string name, int onValue, int offValue, int defaultWhenMissing, bool privateValue, bool admin = false)
        {
            var v = RegistryHelper.ReadInt(hive, sub, name) ?? defaultWhenMissing;
            return new PrivacySetting
            {
                Key = key, Title = title, Description = desc, Category = cat, RequiresAdmin = admin, PrivateValue = privateValue, IsOn = v == onValue,
                Apply = on => ct.SetRegistryValueAsync(hive, sub, name, on ? onValue : offValue, RegistryValueKind.DWord, "Privacidade", $"{title}: {(on ? "ativado" : "desativado")}"),
            };
        }

        list.Add(Reg("adid", "ID de publicidade", "Permite que apps mostrem anúncios personalizados com base no seu ID.", "Geral",
            "HKCU", @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 1, 0, 1, false));
        list.Add(Reg("tailored", "Experiências personalizadas", "Dicas e anúncios baseados nos dados de diagnóstico.", "Geral",
            "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 1, 0, 1, false));
        list.Add(Reg("langlist", "Conteúdo local pela lista de idiomas", "Sites acessam sua lista de idiomas.", "Geral",
            "HKCU", @"Control Panel\International\User Profile", "HttpAcceptLanguageOptOut", 0, 1, 0, false));
        list.Add(Reg("trackapps", "Rastrear inicialização de apps", "Windows melhora Iniciar/pesquisa rastreando os apps abertos.", "Geral",
            "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Start_TrackProgs", 1, 0, 1, false));
        list.Add(Reg("suggest", "Sugestões em Configurações", "Conteúdo sugerido no app Configurações.", "Geral",
            "HKCU", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338393Enabled", 1, 0, 1, false));
        list.Add(Reg("tips", "Dicas e sugestões do Windows", "Notificações com dicas e truques.", "Geral",
            "HKCU", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338389Enabled", 1, 0, 1, false));
        list.Add(Reg("bgapps", "Aplicativos em segundo plano (global)", "Windows 10: permite apps da Store rodarem em segundo plano. No Windows 11 o controle é por app em Configurações.", "Segundo plano",
            "HKCU", @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 0, 1, 0, false));
        list.Add(Reg("diag", "Dados de diagnóstico opcionais", "Envia dados opcionais à Microsoft. Desligado = apenas dados obrigatórios (nível permitido pelo Windows).", "Diagnóstico",
            "HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "AllowTelemetry", 3, 1, 3, false, admin: true));
        list.Add(Reg("activity", "Histórico de atividades", "Armazena o histórico de atividades neste dispositivo.", "Diagnóstico",
            "HKLM", @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 1, 0, 1, false, admin: true));
        list.Add(Reg("feedback", "Frequência de feedback", "Windows pede sua opinião periodicamente.", "Diagnóstico",
            "HKCU", @"Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 1, 0, 1, false));

        foreach (var (cap, name) in Capabilities.Take(3))
        {
            var sub = $@"{ConsentStore}\{cap}";
            var v = RegistryHelper.ReadString("HKCU", sub, "Value") ?? "Allow";
            list.Add(new PrivacySetting
            {
                Key = "cap_" + cap, Title = $"{name}: acesso dos aplicativos", Description = $"Chave geral do usuário para {name.ToLowerInvariant()}. Apps individuais podem ser controlados abaixo.",
                Category = "Permissões", PrivateValue = false, IsOn = v.Equals("Allow", StringComparison.OrdinalIgnoreCase),
                Apply = on => ct.SetRegistryValueAsync("HKCU", sub, "Value", on ? "Allow" : "Deny", RegistryValueKind.String, "Privacidade", $"Acesso a {name}: {(on ? "permitido" : "negado")}"),
            });
        }
        return list;
    }

    public List<AppPermission> GetAppPermissions(string capability)
    {
        var list = new List<AppPermission>();
        var root = $@"{ConsentStore}\{capability}";
        void ReadKey(string sub, bool desktop)
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(sub);
                if (k is null) return;
                foreach (var app in k.GetSubKeyNames())
                {
                    if (app == "NonPackaged") continue;
                    using var ak = k.OpenSubKey(app);
                    if (ak is null) continue;
                    var value = ak.GetValue("Value")?.ToString() ?? "Allow";
                    DateTime? last = null;
                    if (ak.GetValue("LastUsedTimeStart") is long ft && ft > 0) { try { last = DateTime.FromFileTime(ft); } catch { } }
                    var display = desktop ? app.Replace('#', '\\') : app;
                    if (!desktop)
                    {
                        var us = display.IndexOf('_');
                        if (us > 0) display = display[..us];
                    }
                    list.Add(new AppPermission { Capability = capability, AppName = display, KeyPath = $@"{sub}\{app}", IsDesktopApp = desktop, LastUsed = last, Allowed = value.Equals("Allow", StringComparison.OrdinalIgnoreCase) });
                }
            }
            catch { }
        }
        ReadKey(root, false);
        ReadKey(root + @"\NonPackaged", true);
        return list.OrderByDescending(a => a.LastUsed ?? DateTime.MinValue).ToList();
    }

    public Task<bool> SetAppPermissionAsync(AppPermission p, bool allow) =>
        ChangeTracker.Current.SetRegistryValueAsync("HKCU", p.KeyPath, "Value", allow ? "Allow" : "Deny", RegistryValueKind.String,
            "Privacidade", $"{p.AppName}: acesso a {p.Capability} {(allow ? "permitido" : "negado")}");
}
