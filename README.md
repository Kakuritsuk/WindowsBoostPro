# Windows Boost Pro

Otimização, diagnóstico e manutenção do Windows 10/11 — C# / .NET 8 / WPF.
Interface escura premium (ciano/azul/roxo), 12 módulos, otimizações **reais**, **transparentes** e **reversíveis**.

## Princípios

- Nada é aplicado sem o usuário ver e confirmar. Itens **Seguros** vêm pré-marcados; **Moderados/Avançados** exigem marcação manual.
- Toda alteração de configuração é registrada com o **valor anterior** + backup `.reg` da chave → pode ser desfeita individualmente ou em lote (Relatórios › Alterações).
- Ponto de restauração do sistema antes de alterações relevantes (configurável).
- **Nunca** desativa Defender, Firewall, UAC, Windows Update ou serviços essenciais (lista protegida no código: `WindowsServicesManager.ProtectedServices`).
- Sem "limpador de RAM" falso. Sem tweaks de rede sem justificativa — só restaura padrões Microsoft quando estão alterados.
- Inicia **sem** privilégios de administrador (`asInvoker`); pede UAC apenas para a operação que precisa, ou o usuário reinicia como admin.

## Estrutura

```
WindowsBoostPro.sln
src/
  WindowsBoostPro.Core/            Lógica (sem UI) — reutilizável e testável
    Infrastructure/                CommandRunner (processos, elevação sob demanda, timeout), Logger,
                                   Native (P/Invoke), WMI, Registro, JsonStore, AppPaths
    Services/
      SystemMonitorService         CPU (GetSystemTimes), RAM, disco/GPU/temperatura (contadores WMI), rede, saúde
      SystemInfoService            Versão do Windows, hardware completo, tempo de boot (log Diagnostics-Performance)
      NetworkService               Adaptadores, ping/perda/jitter, diagnóstico, DNS (perfis + benchmark UDP),
                                   TCP, Winsock, renovar IP, reiniciar adaptador, banda por processo (EStats)
      SpeedTestService             Download/upload/latência (speed.cloudflare.com)
      CleanupService               Limpeza inteligente por categoria, item a item, com motivo; pastas pessoais protegidas
      StartupService               Inicialização via StartupApproved (mesmo mecanismo do Gerenciador de Tarefas)
      WindowsServicesManager       Serviços + recomendações justificadas + lista protegida
      ProcessService               Processos, CPU por processo, vazamentos de memória, encerramento seguro
      InstalledProgramsService     Programas instalados + último uso real (UserAssist)
      DiskService / Integrity      defrag /O (TRIM/desfrag), CHKDSK /scan → /spotfix, SFC, DISM, análise de espaço
      RestorePointService          Criar/listar pontos de restauração
      PrivacySecurityService       Defender/Firewall/UAC/SMBv1/RDP/... (somente leitura) + privacidade oficial
      GamerBoostService            Jogos (Steam/Epic/GOG/Ubisoft), Modo de Jogo, energia, restauração; FPS (PresentMon)
      OptimizationScanner          Varredura do botão OTIMIZAR AGORA, classificada por segurança
      ChangeTracker                Sistema de restauração (registro, serviços, DNS, energia, TCP)
      ReportService / History      Antes×depois, histórico, HTML e PDF (Edge headless)
      SettingsService / Update     Configurações, inicialização automática, manifesto de atualização
  WindowsBoostPro.App/             WPF (MVVM sem dependências externas)
    Themes/                        Colors.Dark/Light + Styles (todos os controles estilizados)
    Controls/                      CircularGauge, Sparkline, MetricCard, AnimatedContentControl
    ViewModels/ Views/             12 páginas + painéis compartilhados (serviços, programas, discos, integridade)
installer/WindowsBoostPro.iss      Instalador Inno Setup 6
build.ps1                          Publicação, assinatura e instalador
tools/make-icon.ps1                Gera logo/ícone
```

Dados do usuário: `%LOCALAPPDATA%\WindowsBoostPro\` (`logs`, `backups` .reg, `data` JSON, `reports`).

## Compilar e executar

Requisitos: Windows 10 1809+ / 11, .NET 8 SDK.

```powershell
dotnet build WindowsBoostPro.sln -c Release
dotnet run --project src\WindowsBoostPro.App
```

> **Controle Inteligente de Aplicativos (Windows 11):** se estiver ativado, o Windows bloqueia executáveis e DLLs
> não assinados compilados localmente ("Uma política de Controle de Aplicativo bloqueou este arquivo").
> Soluções: assinar com certificado de assinatura de código de uma CA confiável (recomendado para distribuir),
> ou testar em uma máquina/VM onde o recurso esteja desligado. Veja `docs/INSTALADOR.md`.

Modo de QA: `WindowsBoostPro.exe --capture <pasta>` percorre todas as telas e salva um PNG de cada.

## Limitações conhecidas

- **FPS**: o Windows não tem API pública simples; usamos o Intel PresentMon (gratuito) se colocado em `Tools\`.
- **Temperatura**: só a zona térmica ACPI que o firmware expõe; sensores de núcleo exigem drivers do fabricante.
- **Banda por processo**: real apenas como administrador (estatísticas TCP estendidas, IPv4); sem admin mostra conexões.
- **Impacto na inicialização / tempo de boot**: lidos do log do Windows, que exige administrador.
- **Lista de pontos de restauração**: requer administrador. A criação respeita a Proteção do Sistema estar ativa.
- **Apps em segundo plano**: global no Windows 10; no Windows 11 o controle é por app nas Configurações.
- **Teste de velocidade**: mede a capacidade disponível; o app não promete aumentar a velocidade contratada.
