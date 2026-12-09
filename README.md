# Windows Boost Pro

App para otimizar, diagnosticar e fazer manutenção no Windows 10/11, feito em C# com .NET 8 e WPF.

Comecei esse projeto porque queria entender melhor como o Windows funciona por dentro (serviços, registro,
rede, inicialização) e ter uma ferramenta que mostrasse o que está fazendo, em vez de apertar um botão
"otimizar" e torcer pra dar certo.

## O que ele faz

- Painel com CPU, RAM, disco, rede e temperatura em tempo real
- Limpeza de arquivos temporários, cache e logs antigos, item por item (Documentos, Downloads e Área de
  Trabalho nunca entram)
- Programas de inicialização, serviços do Windows e processos
- Internet: ping, perda de pacotes, troca de DNS com teste de velocidade de cada servidor, reset de Winsock/IP
  e teste de velocidade
- Disco e sistema: otimização (TRIM/desfragmentação), CHKDSK, SFC e DISM
- Privacidade e segurança: mostra o status do Defender, Firewall, UAC etc. (só leitura)
- Modo jogo: plano de energia, Modo de Jogo do Windows e fecha programas em segundo plano
- Relatórios de antes e depois (HTML/PDF)

## Algumas regras que segui

- Nada é aplicado sem o usuário ver e confirmar.
- Toda alteração fica salva com o valor anterior e um backup `.reg`, então dá pra desfazer uma por uma ou
  tudo de uma vez (Relatórios > Alterações).
- Cria ponto de restauração antes de mudanças maiores.
- Não desativa Defender, Firewall, UAC, Windows Update nem serviços essenciais
  (lista em `WindowsServicesManager.ProtectedServices`).
- Não tem "limpador de RAM" milagroso nem tweak de rede sem motivo.
- Abre sem administrador e só pede o UAC quando a função precisa.

## Estrutura

```
src/
  WindowsBoostPro.Core/   lógica (serviços, acesso ao Windows, registro, WMI, rede...)
  WindowsBoostPro.App/    interface WPF (MVVM, telas, temas)
installer/portable/       instalação portátil (Instalar.cmd)
installer/                instalador Inno Setup (só serve assinado)
build.ps1                 script de build/publicação
```

Os dados do app (logs, backups, relatórios) ficam em `%LOCALAPPDATA%\WindowsBoostPro\`.

## Como rodar

Precisa do Windows 10 (1809+) ou 11 e do .NET 8 SDK.

```powershell
dotnet build WindowsBoostPro.sln -c Release
dotnet run --project src\WindowsBoostPro.App
```

## Como instalar

Baixe o `WindowsBoostPro-<versão>-Portatil.zip` na página de
[Releases](https://github.com/Kakuritsuk/WindowsBoostPro/releases), extraia e rode o `Instalar.cmd`.
Para desinstalar, use "Aplicativos instalados" do Windows ou o `uninstall.ps1` da pasta do programa.

Para gerar a partir do código:

```powershell
.\build.ps1
```

Gera `dist\WindowsBoostPro-Portatil.zip` (e a mesma coisa descompactada em `dist\WindowsBoostPro-Portatil`).
É só extrair e rodar o `Instalar.cmd`: ele copia o app para `%LOCALAPPDATA%\Programs\WindowsBoostPro`, cria os
atalhos e registra em Aplicativos instalados, sem precisar de administrador.

O instalador do Inno Setup (`.\build.ps1 -Installer`) é bloqueado pelo Controle Inteligente de Aplicativos do
Windows 11 enquanto não for assinado, por isso a versão portátil é a recomendada. Mesmo assim, como o app
ainda não é assinado, cada build novo pode ser barrado por esse recurso até o Windows reconhecer o arquivo.
Mais detalhes em `docs/INSTALADOR.md`.

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org).

Os arquivos das versões publicadas são gerados pelo GitHub Actions (`.github/workflows/release.yml`) a partir
deste repositório e só são assinados depois de aprovação manual.

| Papel | Quem |
|---|---|
| Autor e mantenedor | [Kakuritsuk](https://github.com/Kakuritsuk) |
| Revisor (contribuições de fora passam por revisão antes do merge) | [Kakuritsuk](https://github.com/Kakuritsuk) |
| Aprovador das assinaturas | [Kakuritsuk](https://github.com/Kakuritsuk) |

## Privacidade

This program will not transfer any information to other networked systems unless specifically requested by
the user or the person installing or operating it.

Na prática, o app só acessa a internet quando você usa uma função de rede: teste de velocidade
(speed.cloudflare.com), diagnóstico (msftconnecttest.com e ping para 1.1.1.1), comparação de DNS (consultas
aos servidores Cloudflare, Google e Quad9) e verificação de atualização, que vem desligada até você informar
um endereço. Os botões "pesquisar na web" só abrem o navegador. Nenhum dado de uso é coletado.

O Intel PresentMon, incluído na pasta `Tools` (licença MIT), roda só no computador e não acessa a internet.

## Limitações

- FPS: o Windows não tem uma API simples pra isso, então uso o Intel PresentMon (licença MIT), que já vem na pasta `Tools`.
- Temperatura: só aparece o que o firmware expõe (zona térmica ACPI).
- Banda por processo, tempo de boot e lista de pontos de restauração precisam de administrador.
- O teste de velocidade mede a conexão, não aumenta a velocidade da internet.

## Próximos passos

- Testes automatizados para a parte de Core
- Melhorar o suporte a temperatura de CPU/GPU
- Versão em inglês
