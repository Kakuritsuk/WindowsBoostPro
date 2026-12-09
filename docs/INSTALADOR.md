# Gerar o instalador do Windows Boost Pro

## 1. Pré-requisitos

```powershell
winget install Microsoft.DotNet.SDK.8
winget install JRSoftware.InnoSetup
```

Opcional para assinatura: Windows SDK (traz o `signtool.exe`) e um certificado de assinatura de código.

## 2. Versão portátil (recomendada)

```powershell
.\build.ps1
```

Gera `dist\WindowsBoostPro-Portatil.zip` e a pasta `dist\WindowsBoostPro-Portatil`. Extraia e rode o
`Instalar.cmd`: instala por usuário em `%LOCALAPPDATA%\Programs\WindowsBoostPro`, sem administrador, com
atalhos e desinstalador. Não depende de um instalador assinado, mas o Controle Inteligente de Aplicativos
ainda avalia o `WindowsBoostPro.exe`: um build novo e sem assinatura pode ser bloqueado até o Windows
reconhecer aquele arquivo. Um executável que já foi liberado continua funcionando.

## 2.1 Instalador (só com assinatura)

```powershell
.\build.ps1 -Installer -CertThumbprint SEU_THUMBPRINT
```

Sem assinatura, o Controle Inteligente de Aplicativos bloqueia o instalador ("Erro 4551: Uma política de
Controle de Aplicativo bloqueou este arquivo"), porque o Inno Setup extrai um `.tmp` não assinado.

Saída em `dist\`:

- `dist\app\WindowsBoostPro.exe`: executável único, self-contained (não exige .NET instalado), ~75 MB.
- `dist\WindowsBoostPro-Setup-1.0.0.exe`: instalador (Program Files, atalhos no menu Iniciar/Área de Trabalho, desinstalador).

Variante menor (exige o .NET 8 Desktop Runtime no PC do usuário): `.\build.ps1 -Installer -FrameworkDependent`.

## 3. Assinatura de código (necessária para distribuir)

Sem assinatura, o Windows exibe "Editor desconhecido" no SmartScreen. Com o **Controle Inteligente de
Aplicativos** ligado (padrão em instalações novas do Windows 11), o programa **não executa**.

1. Obtenha um certificado de assinatura de código de uma CA confiável. Opções: Azure Trusted Signing
   (mais barato), DigiCert, Sectigo ou SSL.com. Um certificado EV ganha reputação no SmartScreen mais rápido.
2. Instale o certificado e pegue a impressão digital (thumbprint).
3. Execute:

```powershell
.\build.ps1 -Installer -CertThumbprint SEU_THUMBPRINT
```

O script assina o `.exe` e o instalador, com carimbo de tempo SHA-256.

Para Azure Trusted Signing, substitua a chamada do `signtool` em `build.ps1` pelo dlib do Trusted Signing
(`/dlib Azure.CodeSigning.Dlib.dll /dmdf metadata.json`).

## 4. Atualizações automáticas

Publique um JSON em uma URL HTTPS sua:

```json
{ "version": "1.1.0", "url": "https://seusite.com/WindowsBoostPro-Setup-1.1.0.exe", "notes": "Novidades..." }
```

Configure a URL em Configurações › Atualizações (ou `UpdateManifestUrl` em
`%LOCALAPPDATA%\WindowsBoostPro\data\settings.json`). Para gerar uma nova versão, aumente `<Version>` em
`WindowsBoostPro.App.csproj` e `AppVersion` em `installer\WindowsBoostPro.iss`.

## 5. Checklist antes de publicar

- [ ] Testar em Windows 10 22H2 e Windows 11 (usuário padrão **e** administrador).
- [ ] Testar Otimizar agora › Aplicar › Relatórios › Desfazer todas.
- [ ] Testar alteração de DNS e restauração para Automático.
- [ ] Testar Gamer Boost ativar/desativar (desktop e notebook na bateria).
- [ ] Verificar os logs em `%LOCALAPPDATA%\WindowsBoostPro\logs`.
