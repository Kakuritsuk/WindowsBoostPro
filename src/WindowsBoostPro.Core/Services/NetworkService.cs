using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public sealed class AdapterInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Type { get; init; } = "";
    public string Status { get; init; } = "";
    public bool IsUp { get; init; }
    public long SpeedMbps { get; init; }
    public string Mac { get; init; } = "";
    public string IPv4 { get; init; } = "";
    public string Gateway { get; init; } = "";
    public string DnsServers { get; init; } = "";
    public bool DnsIsStatic { get; init; }
    public bool DhcpEnabled { get; init; }
    public int IfIndex { get; init; }
    // Adaptador possui gateway IPv6 (só então faz sentido configurar DNS IPv6).
    public bool HasIPv6Gateway { get; init; }
    // Adaptador virtual/VPN (Radmin, Hamachi, ZeroTier, Hyper-V...): o DNS dele não deve ser alterado.
    public bool IsVirtual { get; init; }
    public string DnsMode => DnsIsStatic ? "Manual" : "Automático (DHCP)";
    public string DnsProfileName => DnsProfile.Identify(DnsServers);
}

public sealed record DnsProfile(string Key, string Name, string[] Servers, string Description)
{
    public static readonly DnsProfile Automatic = new("auto", "Automático", Array.Empty<string>(), "Usa o DNS fornecido pelo roteador/provedor (DHCP).");
    public static readonly DnsProfile Cloudflare = new("cloudflare", "Cloudflare", new[] { "1.1.1.1", "1.0.0.1", "2606:4700:4700::1111", "2606:4700:4700::1001" }, "1.1.1.1 / 1.0.0.1 — foco em velocidade e privacidade.");
    public static readonly DnsProfile Google = new("google", "Google", new[] { "8.8.8.8", "8.8.4.4", "2001:4860:4860::8888", "2001:4860:4860::8844" }, "8.8.8.8 / 8.8.4.4 — alta disponibilidade global.");
    public static readonly DnsProfile Quad9 = new("quad9", "Quad9", new[] { "9.9.9.9", "149.112.112.112", "2620:fe::fe", "2620:fe::9" }, "9.9.9.9 / 149.112.112.112 — bloqueia domínios maliciosos conhecidos.");
    public static readonly DnsProfile[] All = { Automatic, Cloudflare, Google, Quad9 };

    public string Primary => Servers.Length > 0 ? Servers[0] : "DHCP";
    public string Secondary => Servers.Length > 1 ? Servers[1] : "";

    public static string Identify(string servers)
    {
        foreach (var p in All.Skip(1))
            if (servers.Contains(p.Servers[0])) return p.Name;
        return string.IsNullOrWhiteSpace(servers) ? "—" : "Provedor / personalizado";
    }
}

public sealed class PingStats
{
    public string Target { get; init; } = "";
    public int Sent { get; init; }
    public int Received { get; init; }
    public double LossPercent => Sent == 0 ? 0 : 100.0 * (Sent - Received) / Sent;
    public double Min { get; init; }
    public double Avg { get; init; }
    public double Max { get; init; }
    public double Jitter { get; init; }
}

public enum DiagStatus { Ok, Warning, Fail, Info }

public sealed class DiagnosticItem
{
    public string Name { get; init; } = "";
    public DiagStatus Status { get; init; }
    public string Detail { get; init; } = "";
    public string Suggestion { get; init; } = "";
}

public sealed class TcpSettings
{
    public string AutoTuning { get; init; } = "?";
    public string Congestion { get; init; } = "?";
    public string Ecn { get; init; } = "?";
    public string Rss { get; init; } = "?";
    public string Rsc { get; init; } = "?";
    public bool AutoTuningOk => AutoTuning.Equals("Normal", StringComparison.OrdinalIgnoreCase);
    public bool RssOk => Rss.Equals("Enabled", StringComparison.OrdinalIgnoreCase);
}

public sealed class DnsBenchmarkResult
{
    public string Name { get; init; } = "";
    public string Server { get; init; } = "";
    public double? AvgMs { get; init; }
    public int Failures { get; init; }
    public bool IsCurrent { get; init; }
    public string Display => AvgMs is null ? "Sem resposta" : $"{AvgMs:0} ms";
}

public sealed class ProcessNetUsage
{
    public int Pid { get; init; }
    public string Name { get; init; } = "";
    public int Connections { get; init; }
    public int Established { get; init; }
    public double? DownBps { get; init; }
    public double? UpBps { get; init; }
    public string DownText => DownBps is null ? "—" : Fmt.BitRate(DownBps.Value);
    public string UpText => UpBps is null ? "—" : Fmt.BitRate(UpBps.Value);
}

// Diagnóstico e configuração de rede usando APIs e ferramentas nativas (ipconfig, netsh, PowerShell
// NetTCPIP/DnsClient).
public sealed class NetworkService
{
    // Adaptadores

    public List<AdapterInfo> GetAdapters()
    {
        var list = new List<AdapterInfo>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try
            {
                var p = ni.GetIPProperties();
                int idx = 0; bool dhcp = false;
                try { var v4 = p.GetIPv4Properties(); idx = v4?.Index ?? 0; dhcp = v4?.IsDhcpEnabled ?? false; } catch { }
                var ipv4 = p.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address.ToString());
                var gw = p.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                var hasGw6 = p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetworkV6 && !g.Address.Equals(IPAddress.IPv6Any));
                list.Add(new AdapterInfo
                {
                    Id = ni.Id,
                    Name = ni.Name,
                    Description = ni.Description,
                    Type = ni.NetworkInterfaceType switch
                    {
                        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
                        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => "Ethernet",
                        NetworkInterfaceType.Ppp => "PPP",
                        _ => ni.NetworkInterfaceType.ToString(),
                    },
                    Status = ni.OperationalStatus == OperationalStatus.Up ? "Conectado" : "Desconectado",
                    IsUp = ni.OperationalStatus == OperationalStatus.Up,
                    SpeedMbps = ni.Speed > 0 ? ni.Speed / 1_000_000 : 0,
                    Mac = string.Join(":", ni.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2"))),
                    IPv4 = string.Join(", ", ipv4),
                    Gateway = gw?.ToString() ?? "",
                    DnsServers = string.Join(", ", p.DnsAddresses.Where(d => !d.IsIPv6SiteLocal).Select(d => d.ToString())),
                    DnsIsStatic = IsDnsStatic(ni.Id),
                    DhcpEnabled = dhcp,
                    IfIndex = idx,
                    HasIPv6Gateway = hasGw6,
                    IsVirtual = IsVirtualAdapter(ni.Name, ni.Description),
                });
            }
            catch (Exception ex) { Logger.Warn("Rede", $"Adaptador {ni.Name}: {ex.Message}"); }
        }
        return list.OrderByDescending(a => a.IsUp).ThenBy(a => a.IsVirtual).ThenByDescending(a => !string.IsNullOrEmpty(a.Gateway)).ToList();
    }

    public AdapterInfo? GetPrimaryAdapter() => PickPrimary(GetAdapters());

    // VPNs como o Radmin também têm gateway, então a conexão real (Ethernet/Wi-Fi) tem preferência.
    private static AdapterInfo? PickPrimary(List<AdapterInfo> adapters) =>
        adapters.FirstOrDefault(a => a.IsUp && !a.IsVirtual && !string.IsNullOrEmpty(a.Gateway))
        ?? adapters.FirstOrDefault(a => a.IsUp && !string.IsNullOrEmpty(a.Gateway));

    // Adaptadores virtuais/VPN com DNS público fixo (Cloudflare, Google, Quad9). Normalmente sobra de uma
    // otimização antiga e deixa jogos e launchers lentos para conectar (ex.: Valorant/Riot Client).
    public List<AdapterInfo> GetVirtualAdaptersWithPublicDns() =>
        GetAdapters().Where(a => a.IsVirtual && a.DnsIsStatic && HasPublicProfileDns(GetStaticDnsList(a.Id))).ToList();

    private static bool HasPublicProfileDns(string servers)
    {
        var list = ParseDnsList(servers).Select(ip => ip.ToString()).ToList();
        return DnsProfile.All.Skip(1).Any(p => p.Servers.Any(list.Contains));
    }

    private static bool IsDnsStatic(string id)
    {
        var v4 = RegistryHelper.ReadString("HKLM", $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{id}", "NameServer");
        var v6 = RegistryHelper.ReadString("HKLM", $@"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\{id}", "NameServer");
        return !string.IsNullOrWhiteSpace(v4) || !string.IsNullOrWhiteSpace(v6);
    }

    private static string GetStaticDnsList(string id)
    {
        var v4 = RegistryHelper.ReadString("HKLM", $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{id}", "NameServer") ?? "";
        var v6 = RegistryHelper.ReadString("HKLM", $@"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\{id}", "NameServer") ?? "";
        return string.Join(",", ParseDnsList(v4 + "," + v6));
    }

    private static readonly string[] VirtualAdapterHints =
    {
        "vpn", "radmin", "hamachi", "zerotier", "tailscale", "wireguard", "openvpn", "tap-windows", "tap adapter", "wintun",
        "hyper-v", "vethernet", "virtualbox", "vmware", "npcap", "loopback", "docker", "wsl", "nordlynx", "proton",
    };

    private static bool IsVirtualAdapter(string name, string description)
    {
        var text = (name + " " + description).ToLowerInvariant();
        return VirtualAdapterHints.Any(text.Contains);
    }

    // Converte uma lista de DNS (registro, histórico) em endereços válidos e únicos. O valor NameServer do
    // registro pode vir preenchido com caracteres nulos; qualquer coisa que não seja um IP é descartada.
    public static List<IPAddress> ParseDnsList(string? raw) =>
        (raw ?? "").Split(new[] { ',', ' ', ';', '\0', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => IPAddress.TryParse(s.Trim(), out var ip) ? ip : null)
            .Where(ip => ip is not null)
            .Select(ip => ip!)
            .Distinct()
            .ToList();

    // Script que limpa o DNS das duas famílias (IPv4 e IPv6) do adaptador e, se houver servidores, aplica só
    // esses. Set-DnsClientServerAddress -ResetServerAddresses nem sempre remove servidores estáticos (ex.:
    // adaptadores VPN), por isso o netsh também é usado. Lista vazia = automático (DHCP). Índice atual do
    // adaptador. O InterfaceIndex muda entre reinicializações, então o histórico localiza o adaptador pelo ID
    // (GUID) e, em registros antigos, pelo nome. Retorna null se o adaptador não existir mais.
    public static int? ResolveIfIndex(string? adapterId, string? adapterName)
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            var match = !string.IsNullOrEmpty(adapterId)
                ? string.Equals(ni.Id, adapterId, StringComparison.OrdinalIgnoreCase)
                : string.Equals(ni.Name, adapterName, StringComparison.OrdinalIgnoreCase);
            if (!match) continue;
            try { return ni.GetIPProperties().GetIPv4Properties()?.Index; } catch { return null; }
        }
        return null;
    }

    public static string BuildDnsScript(int ifIndex, IReadOnlyCollection<IPAddress> servers)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"Set-DnsClientServerAddress -InterfaceIndex {ifIndex} -ResetServerAddresses -ErrorAction SilentlyContinue; ");
        sb.Append($"netsh interface ipv4 set dnsservers name={ifIndex} source=dhcp | Out-Null; ");
        sb.Append($"if ($LASTEXITCODE -ne 0) {{ throw 'netsh: falha ao redefinir o DNS IPv4 do adaptador {ifIndex}' }}; ");
        // IPv6 pode estar desativado no adaptador: falha aqui não é fatal.
        sb.Append($"netsh interface ipv6 set dnsservers name={ifIndex} source=dhcp | Out-Null; ");
        if (servers.Count > 0)
            sb.Append($"Set-DnsClientServerAddress -InterfaceIndex {ifIndex} -ServerAddresses @({string.Join(",", servers.Select(s => $"'{s}'"))}) -ErrorAction Stop; ");
        sb.Append("Clear-DnsClientCache; exit 0");
        return sb.ToString();
    }

    // Ping / perda de pacotes

    public async Task<PingStats> PingAsync(string host, int count, int intervalMs = 200, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        using var ping = new Ping();
        var times = new List<double>();
        int sent = 0;
        for (int i = 0; i < count && !ct.IsCancellationRequested; i++)
        {
            sent++;
            try
            {
                var r = await ping.SendPingAsync(host, 2000);
                if (r.Status == IPStatus.Success) { times.Add(r.RoundtripTime); progress?.Report($"Resposta de {host}: {r.RoundtripTime} ms"); }
                else progress?.Report($"{host}: {r.Status}");
            }
            catch (Exception ex) { progress?.Report($"{host}: {ex.InnerException?.Message ?? ex.Message}"); }
            await Task.Delay(intervalMs, ct).ContinueWith(_ => { });
        }
        double jitter = 0;
        if (times.Count > 1) jitter = times.Zip(times.Skip(1), (a, b) => Math.Abs(b - a)).Average();
        return new PingStats
        {
            Target = host, Sent = sent, Received = times.Count,
            Min = times.Count > 0 ? times.Min() : 0, Avg = times.Count > 0 ? times.Average() : 0,
            Max = times.Count > 0 ? times.Max() : 0, Jitter = jitter,
        };
    }

    // Diagnóstico

    public async Task<List<DiagnosticItem>> DiagnoseAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var items = new List<DiagnosticItem>();
        progress?.Report("Verificando adaptadores...");
        var adapters = GetAdapters();
        var primary = PickPrimary(adapters);
        if (primary is null)
        {
            items.Add(new DiagnosticItem { Name = "Adaptador de rede", Status = DiagStatus.Fail, Detail = "Nenhum adaptador conectado com gateway.", Suggestion = "Verifique o cabo/Wi-Fi ou reinicie o adaptador." });
            return items;
        }
        items.Add(new DiagnosticItem { Name = "Adaptador de rede", Status = DiagStatus.Ok, Detail = $"{primary.Name} ({primary.Type}) — {primary.SpeedMbps} Mbps de link" });

        if (primary.IPv4.Split(',').Any(ip => ip.Trim().StartsWith("169.254.")))
            items.Add(new DiagnosticItem { Name = "Endereço IP", Status = DiagStatus.Fail, Detail = "IP automático (APIPA 169.254.x.x): o DHCP não respondeu.", Suggestion = "Renove o endereço IP ou reinicie o roteador." });
        else
            items.Add(new DiagnosticItem { Name = "Endereço IP", Status = DiagStatus.Ok, Detail = primary.IPv4 });

        if (primary.Type == "Wi-Fi" && primary.SpeedMbps is > 0 and < 50)
            items.Add(new DiagnosticItem { Name = "Sinal Wi-Fi", Status = DiagStatus.Warning, Detail = $"Taxa de link baixa ({primary.SpeedMbps} Mbps).", Suggestion = "Aproxime-se do roteador ou use a banda de 5 GHz / cabo." });

        foreach (var v in adapters.Where(a => a.IsVirtual && a.DnsIsStatic && HasPublicProfileDns(GetStaticDnsList(a.Id))))
            items.Add(new DiagnosticItem { Name = $"DNS do adaptador {v.Name}", Status = DiagStatus.Warning, Detail = $"Adaptador virtual/VPN com DNS fixo ({v.DnsServers}).", Suggestion = "Use 'Otimizar agora' para voltar o DNS desse adaptador para automático. DNS fixo em VPN pode atrasar ou impedir a conexão de jogos e launchers." });

        progress?.Report("Testando gateway...");
        var gw = await PingAsync(primary.Gateway, 10, 100, null, ct);
        items.Add(gw.Received == 0
            ? new DiagnosticItem { Name = "Roteador (gateway)", Status = DiagStatus.Fail, Detail = $"{primary.Gateway} não respondeu.", Suggestion = "Reinicie o roteador; alguns roteadores bloqueiam ping." }
            : new DiagnosticItem { Name = "Roteador (gateway)", Status = gw.Avg > 20 || gw.LossPercent > 0 ? DiagStatus.Warning : DiagStatus.Ok, Detail = $"{gw.Avg:0} ms, perda {gw.LossPercent:0}%", Suggestion = gw.LossPercent > 0 ? "Perda na rede local: verifique interferência do Wi-Fi ou o cabo." : "" });

        progress?.Report("Testando resolução DNS...");
        var sw = Stopwatch.StartNew();
        try
        {
            await Dns.GetHostAddressesAsync("www.microsoft.com", ct);
            sw.Stop();
            items.Add(new DiagnosticItem { Name = "Resolução DNS", Status = sw.ElapsedMilliseconds > 300 ? DiagStatus.Warning : DiagStatus.Ok, Detail = $"{sw.ElapsedMilliseconds} ms via {primary.DnsServers}", Suggestion = sw.ElapsedMilliseconds > 300 ? "DNS lento: compare servidores na aba DNS." : "" });
        }
        catch (Exception ex)
        {
            items.Add(new DiagnosticItem { Name = "Resolução DNS", Status = DiagStatus.Fail, Detail = ex.Message, Suggestion = "Limpe o cache DNS ou configure um DNS público." });
        }

        progress?.Report("Testando acesso à internet...");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var text = await http.GetStringAsync("http://www.msftconnecttest.com/connecttest.txt", ct);
            items.Add(new DiagnosticItem { Name = "Acesso à internet", Status = text.Contains("Microsoft Connect Test") ? DiagStatus.Ok : DiagStatus.Warning, Detail = text.Contains("Microsoft Connect Test") ? "Conectado." : "Resposta inesperada (portal cativo/proxy?)." });
        }
        catch (Exception ex)
        {
            items.Add(new DiagnosticItem { Name = "Acesso à internet", Status = DiagStatus.Fail, Detail = ex.Message, Suggestion = "Verifique o modem/provedor." });
        }

        progress?.Report("Medindo latência externa...");
        var ext = await PingAsync("1.1.1.1", 20, 100, null, ct);
        items.Add(new DiagnosticItem
        {
            Name = "Latência e perda (1.1.1.1)",
            Status = ext.Received == 0 ? DiagStatus.Fail : ext.LossPercent >= 5 || ext.Avg > 100 ? DiagStatus.Warning : DiagStatus.Ok,
            Detail = $"média {ext.Avg:0} ms, jitter {ext.Jitter:0} ms, perda {ext.LossPercent:0}%",
            Suggestion = ext.LossPercent >= 5 ? "Perda de pacotes alta: pode ser Wi-Fi, cabo ou o provedor." : "",
        });

        progress?.Report("Verificando Winsock...");
        var ws = await DiagnoseWinsockAsync(ct);
        items.Add(ws);

        var tcp = await GetTcpSettingsAsync(ct);
        items.Add(new DiagnosticItem
        {
            Name = "Parâmetros TCP",
            Status = tcp.AutoTuningOk && tcp.RssOk ? DiagStatus.Ok : DiagStatus.Warning,
            Detail = $"Auto-tuning: {tcp.AutoTuning} • RSS: {tcp.Rss} • Congestionamento: {tcp.Congestion}",
            Suggestion = tcp.AutoTuningOk && tcp.RssOk ? "" : "Restaure os valores padrão recomendados pela Microsoft.",
        });
        return items;
    }

    public async Task<DiagnosticItem> DiagnoseWinsockAsync(CancellationToken ct = default)
    {
        var r = await CommandRunner.RunAsync("netsh.exe", "winsock show catalog", TimeSpan.FromSeconds(30), ct);
        if (!r.Success) return new DiagnosticItem { Name = "Winsock", Status = DiagStatus.Info, Detail = "Não foi possível ler o catálogo Winsock." };
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "mswsock.dll", "napinsp.dll", "pnrpnsp.dll", "wshbth.dll", "nlansp_c.dll", "winrnr.dll", "wshqos.dll", "rsvpsp.dll", "vsocklib.dll", "hvsocket.dll", "mdnsnsp.dll", "nlasvc.dll", "wshhyperv.dll" };
        var dlls = Regex.Matches(r.Output, @"[\w%\\:\.\- ()]+?\.dll", RegexOptions.IgnoreCase)
            .Select(m => Path.GetFileName(m.Value.Trim())).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var third = dlls.Where(d => !known.Contains(d)).ToList();
        return third.Count == 0
            ? new DiagnosticItem { Name = "Winsock", Status = DiagStatus.Ok, Detail = $"Catálogo padrão ({dlls.Count} provedores Microsoft)." }
            : new DiagnosticItem { Name = "Winsock", Status = DiagStatus.Warning, Detail = "Provedores de terceiros: " + string.Join(", ", third), Suggestion = "Se houver falhas de conexão, considere redefinir o Winsock (requer reinicialização)." };
    }

    // DNS / IP

    public Task<CommandResult> FlushDnsAsync() => CommandRunner.RunAsync("ipconfig.exe", "/flushdns", TimeSpan.FromSeconds(30));

    public async Task<CommandResult> RenewIpAsync(IProgress<string>? progress = null)
    {
        progress?.Report("Liberando e renovando o endereço IP (a conexão cai por alguns segundos)...");
        return await CommandRunner.RunElevatedAsync("cmd.exe", "/c ipconfig /release && ipconfig /renew", TimeSpan.FromMinutes(2), live: progress);
    }

    public static bool VirtualDnsAllowed => SettingsService.Current.Settings.AllowVirtualAdapterDns;

    public async Task<CommandResult> SetDnsAsync(AdapterInfo adapter, DnsProfile profile)
    {
        // Adaptadores virtuais/VPN costumam ter a maior prioridade (métrica baixa) sem dar acesso à internet:
        // DNS público neles faz toda consulta esperar o timeout antes de cair no adaptador real.
        // Voltar para automático é sempre permitido; o resto só com a opção ligada nas Configurações.
        if (profile != DnsProfile.Automatic && adapter.IsVirtual && !VirtualDnsAllowed)
            return new CommandResult(1, $"'{adapter.Name}' é um adaptador virtual/VPN. Alterar o DNS dele deixa a resolução de nomes lenta em todo o sistema (jogos e launchers chegam a falhar). Escolha o adaptador Ethernet ou Wi-Fi, ou ligue a opção em Configurações.");
        if (profile != DnsProfile.Automatic && string.IsNullOrEmpty(adapter.Gateway))
            return new CommandResult(1, $"'{adapter.Name}' não tem gateway (não é a conexão com a internet). Escolha o adaptador que tem gateway.");

        // Só usa servidores IPv6 se o adaptador tiver rota IPv6; senão cada consulta espera o timeout do IPv6.
        var servers = profile.Servers.Select(IPAddress.Parse)
            .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork || adapter.HasIPv6Gateway)
            .ToList();

        var oldServers = adapter.DnsIsStatic ? GetStaticDnsList(adapter.Id) : "";
        var script = BuildDnsScript(adapter.IfIndex, servers);
        var r = await CommandRunner.RunPowerShellElevatedAsync(script, TimeSpan.FromMinutes(1));
        if (r.Success && profile != DnsProfile.Automatic)
        {
            // Confere se os sites ainda resolvem rápido; se não, volta a configuração anterior.
            var problem = await CheckResolutionAsync();
            if (problem is not null)
            {
                await CommandRunner.RunPowerShellElevatedAsync(BuildDnsScript(adapter.IfIndex, ParseDnsList(oldServers)), TimeSpan.FromMinutes(1));
                return new CommandResult(1, $"Com o DNS {profile.Name} a resolução de nomes ficou lenta ou falhou ({problem}). A configuração anterior foi restaurada.");
            }
        }
        if (r.Success)
        {
            ChangeTracker.Current.Record(new ChangeRecord
            {
                Category = "Internet",
                Description = $"DNS do adaptador '{adapter.Name}' alterado para {profile.Name}",
                Kind = ChangeKind.Dns,
                Data = new() { ["ifIndex"] = adapter.IfIndex.ToString(), ["adapterId"] = adapter.Id, ["adapter"] = adapter.Name, ["oldServers"] = oldServers, ["newProfile"] = profile.Key },
            });
        }
        return r;
    }

    // Resolve alguns domínios usando o DNS do Windows (o mesmo que jogos e navegadores usam).
    // Retorna null se tudo respondeu em até 2 s, ou o motivo da falha.
    private static async Task<string?> CheckResolutionAsync()
    {
        foreach (var host in new[] { "www.microsoft.com", "auth.riotgames.com", "www.google.com" })
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                await Dns.GetHostAddressesAsync(host, cts.Token);
                if (sw.ElapsedMilliseconds > 2000) return $"{host} levou {sw.ElapsedMilliseconds} ms";
            }
            catch (OperationCanceledException) { return $"{host} não respondeu"; }
            catch (Exception ex) { return $"{host}: {ex.Message}"; }
        }
        return null;
    }

    public async Task<List<DnsBenchmarkResult>> BenchmarkDnsAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        string[] domains = { "google.com", "microsoft.com", "youtube.com", "wikipedia.org", "amazon.com", "cloudflare.com" };
        var targets = new List<(string name, string ip, bool current)>();
        var primary = GetPrimaryAdapter();
        if (primary is not null)
            foreach (var s in primary.DnsServers.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(s => IPAddress.TryParse(s, out var a) && a.AddressFamily == AddressFamily.InterNetwork).Take(2))
                targets.Add(("Atual", s, true));
        foreach (var p in DnsProfile.All.Skip(1)) targets.Add((p.Name, p.Servers[0], false));

        var results = new List<DnsBenchmarkResult>();
        foreach (var (name, ip, current) in targets)
        {
            progress?.Report($"Testando {name} ({ip})...");
            var times = new List<double>(); int fails = 0;
            foreach (var d in domains)
            {
                var t = await DnsProbe.QueryAsync(IPAddress.Parse(ip), d, 2000, ct);
                if (t is null) fails++; else times.Add(t.Value);
            }
            results.Add(new DnsBenchmarkResult { Name = name, Server = ip, AvgMs = times.Count > 0 ? times.OrderBy(x => x).ElementAt(times.Count / 2) : null, Failures = fails, IsCurrent = current });
        }
        return results;
    }

    // TCP / Winsock / adaptador

    public async Task<TcpSettings> GetTcpSettingsAsync(CancellationToken ct = default)
    {
        const string script = "$t=Get-NetTCPSetting -SettingName Internet -ErrorAction SilentlyContinue | Select-Object -First 1; " +
                              "$o=Get-NetOffloadGlobalSetting -ErrorAction SilentlyContinue; " +
                              "[pscustomobject]@{AutoTuning=[string]$t.AutoTuningLevelLocal;Congestion=[string]$t.CongestionProvider;Ecn=[string]$t.EcnCapability;Rss=[string]$o.ReceiveSideScaling;Rsc=[string]$o.ReceiveSegmentCoalescing} | ConvertTo-Json -Compress";
        var r = await CommandRunner.RunPowerShellAsync(script, TimeSpan.FromSeconds(40), ct);
        try
        {
            var json = r.Output[r.Output.IndexOf('{')..(r.Output.LastIndexOf('}') + 1)];
            using var doc = JsonDocument.Parse(json);
            string P(string n) => doc.RootElement.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : "?";
            return new TcpSettings { AutoTuning = P("AutoTuning"), Congestion = P("Congestion"), Ecn = P("Ecn"), Rss = P("Rss"), Rsc = P("Rsc") };
        }
        catch { return new TcpSettings(); }
    }

    // Restaura apenas parâmetros TCP fora do padrão recomendado pela Microsoft (auto-tuning normal, RSS
    // ativado).
    public async Task<string> ApplyRecommendedTcpAsync(IProgress<string>? progress = null)
    {
        var current = await GetTcpSettingsAsync();
        var changes = new List<string>();
        if (!current.AutoTuningOk && current.AutoTuning != "?")
        {
            var r = await CommandRunner.RunElevatedAsync("netsh.exe", "int tcp set global autotuninglevel=normal", live: progress);
            if (r.Success)
            {
                changes.Add("Auto-tuning da janela de recepção → normal");
                ChangeTracker.Current.Record(new ChangeRecord { Category = "Internet", Description = $"TCP auto-tuning: {current.AutoTuning} → Normal", Kind = ChangeKind.TcpGlobal, Data = new() { ["param"] = "autotuninglevel", ["oldValue"] = current.AutoTuning.ToLowerInvariant() } });
            }
        }
        if (!current.RssOk && current.Rss != "?")
        {
            var r = await CommandRunner.RunElevatedAsync("netsh.exe", "int tcp set global rss=enabled", live: progress);
            if (r.Success)
            {
                changes.Add("Receive-Side Scaling → ativado");
                ChangeTracker.Current.Record(new ChangeRecord { Category = "Internet", Description = "TCP RSS: Disabled → Enabled", Kind = ChangeKind.TcpGlobal, Data = new() { ["param"] = "rss", ["oldValue"] = "disabled" } });
            }
        }
        return changes.Count == 0 ? "Os parâmetros TCP já estão nos valores recomendados. Nenhuma alteração necessária." : string.Join("\n", changes);
    }

    public Task<CommandResult> ResetWinsockAsync(IProgress<string>? progress = null)
    {
        ChangeTracker.Current.Record(new ChangeRecord { Category = "Internet", Description = "Catálogo Winsock redefinido (requer reinicialização)", Kind = ChangeKind.Informational });
        return CommandRunner.RunElevatedAsync("netsh.exe", "winsock reset", live: progress);
    }

    public Task<CommandResult> RestartAdapterAsync(AdapterInfo adapter, IProgress<string>? progress = null) =>
        CommandRunner.RunPowerShellElevatedAsync($"Restart-NetAdapter -Name '{adapter.Name.Replace("'", "''")}' -Confirm:$false -ErrorAction Stop", TimeSpan.FromMinutes(1), live: progress);
}

// Consulta DNS mínima via UDP para medir o tempo de resposta de um servidor específico.
public static class DnsProbe
{
    public static async Task<double?> QueryAsync(IPAddress server, string domain, int timeoutMs, CancellationToken ct = default)
    {
        try
        {
            using var udp = new UdpClient(server.AddressFamily);
            var id = (ushort)Random.Shared.Next(1, ushort.MaxValue);
            var query = Build(id, domain);
            var sw = Stopwatch.StartNew();
            await udp.SendAsync(query, query.Length, new IPEndPoint(server, 53));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            var resp = await udp.ReceiveAsync(cts.Token);
            sw.Stop();
            return resp.Buffer.Length >= 2 && resp.Buffer[0] == id >> 8 && resp.Buffer[1] == (id & 0xFF) ? sw.Elapsed.TotalMilliseconds : null;
        }
        catch { return null; }
    }

    private static byte[] Build(ushort id, string domain)
    {
        var bytes = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0, 0 };
        foreach (var label in domain.Split('.'))
        {
            bytes.Add((byte)label.Length);
            bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
        }
        bytes.AddRange(new byte[] { 0, 0, 1, 0, 1 });
        return bytes.ToArray();
    }
}

// Conexões TCP por processo (GetExtendedTcpTable) e, quando executado como administrador, banda real por
// processo via estatísticas estendidas TCP (EStats, IPv4).
public sealed class ConnectionMonitor
{
    private readonly Dictionary<string, (ulong inB, ulong outB)> _prev = new();
    private readonly HashSet<string> _enabled = new();
    private DateTime _prevTime = DateTime.MinValue;

    private record struct Row(uint State, uint LocalAddr, uint LocalPort, uint RemoteAddr, uint RemotePort, int Pid, bool V6);

    public List<ProcessNetUsage> Sample()
    {
        var rows = ReadTable(Native.AF_INET).Concat(ReadTable(Native.AF_INET6)).ToList();
        var now = DateTime.Now;
        var secs = _prevTime == DateTime.MinValue ? 0 : (now - _prevTime).TotalSeconds;
        _prevTime = now;

        var bw = new Dictionary<int, (double down, double up)>();
        bool estatsOk = AdminHelper.IsAdmin;
        if (estatsOk)
        {
            var seen = new HashSet<string>();
            foreach (var r in rows.Where(r => !r.V6 && r.State == 5))
            {
                var key = $"{r.LocalAddr}:{r.LocalPort}-{r.RemoteAddr}:{r.RemotePort}";
                seen.Add(key);
                var row = new Native.MIB_TCPROW { State = r.State, LocalAddr = r.LocalAddr, LocalPort = r.LocalPort, RemoteAddr = r.RemoteAddr, RemotePort = r.RemotePort };
                if (!_enabled.Contains(key))
                {
                    var rw = Marshal.AllocHGlobal(1);
                    try
                    {
                        Marshal.WriteByte(rw, 1);
                        if (Native.SetPerTcpConnectionEStats(ref row, Native.TcpConnectionEstatsData, rw, 0, 1, 0) == 0) _enabled.Add(key);
                    }
                    finally { Marshal.FreeHGlobal(rw); }
                }
                var rod = Marshal.AllocHGlobal(128);
                try
                {
                    if (Native.GetPerTcpConnectionEStats(ref row, Native.TcpConnectionEstatsData, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, 0, rod, 0, 96) != 0) continue;
                    var outB = (ulong)Marshal.ReadInt64(rod, 0);
                    var inB = (ulong)Marshal.ReadInt64(rod, 16);
                    if (_prev.TryGetValue(key, out var p) && secs > 0)
                    {
                        var d = inB >= p.inB ? (inB - p.inB) / secs : 0;
                        var u = outB >= p.outB ? (outB - p.outB) / secs : 0;
                        bw.TryGetValue(r.Pid, out var acc);
                        bw[r.Pid] = (acc.down + d, acc.up + u);
                    }
                    _prev[key] = (inB, outB);
                }
                finally { Marshal.FreeHGlobal(rod); }
            }
            foreach (var k in _prev.Keys.Where(k => !seen.Contains(k)).ToList()) { _prev.Remove(k); _enabled.Remove(k); }
        }

        return rows.GroupBy(r => r.Pid).Where(g => g.Key > 4).Select(g =>
        {
            string name;
            try { name = Process.GetProcessById(g.Key).ProcessName; } catch { name = $"PID {g.Key}"; }
            bw.TryGetValue(g.Key, out var b);
            return new ProcessNetUsage
            {
                Pid = g.Key, Name = name, Connections = g.Count(), Established = g.Count(r => r.State == 5),
                DownBps = estatsOk ? b.down : null, UpBps = estatsOk ? b.up : null,
            };
        })
        .OrderByDescending(p => (p.DownBps ?? 0) + (p.UpBps ?? 0)).ThenByDescending(p => p.Established).ToList();
    }

    private static IEnumerable<Row> ReadTable(int af)
    {
        int size = 0;
        Native.GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, Native.TCP_TABLE_OWNER_PID_ALL, 0);
        if (size == 0) return Array.Empty<Row>();
        var buf = Marshal.AllocHGlobal(size);
        var list = new List<Row>();
        try
        {
            if (Native.GetExtendedTcpTable(buf, ref size, false, af, Native.TCP_TABLE_OWNER_PID_ALL, 0) != 0) return list;
            int n = Marshal.ReadInt32(buf);
            if (af == Native.AF_INET)
            {
                for (int i = 0; i < n; i++)
                {
                    var p = buf + 4 + i * 24;
                    list.Add(new Row((uint)Marshal.ReadInt32(p), (uint)Marshal.ReadInt32(p, 4), (uint)Marshal.ReadInt32(p, 8),
                        (uint)Marshal.ReadInt32(p, 12), (uint)Marshal.ReadInt32(p, 16), Marshal.ReadInt32(p, 20), false));
                }
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    var p = buf + 4 + i * 56;
                    list.Add(new Row((uint)Marshal.ReadInt32(p, 48), 0, 0, 0, 0, Marshal.ReadInt32(p, 52), true));
                }
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list;
    }
}
