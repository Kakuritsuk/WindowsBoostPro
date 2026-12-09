<#
.SYNOPSIS
  Compila, (opcionalmente) assina e empacota o Windows Boost Pro.

.EXAMPLE
  .\build.ps1                                   # publica e monta a versão portátil (padrão)
  .\build.ps1 -Installer                        # gera o instalador (Inno Setup 6); só funciona assinado
  .\build.ps1 -Installer -CertThumbprint ABC123 # publica, assina exe/instalador e gera o instalador

.NOTES
  Em PCs com o "Controle Inteligente de Aplicativos" (Windows 11) ligado, o instalador do Inno Setup
  sem assinatura é bloqueado (ele extrai um .tmp não assinado). A versão portátil não tem esse problema. Para distribuir, assine com um certificado de assinatura de código de uma CA confiável
  (ex.: Azure Trusted Signing, DigiCert, Sectigo). Veja docs\INSTALADOR.md.
#>
param(
    [switch]$Installer,
    [switch]$Portable,
    [string]$CertThumbprint = "",
    [string]$TimestampUrl = "http://timestamp.digicert.com",
    [switch]$FrameworkDependent,
    [string]$OutName = "app"
)
$ErrorActionPreference = "Stop"
if (-not $Installer) { $Portable = $true }
$root = $PSScriptRoot
$dist = Join-Path $root "dist"
$appOut = Join-Path $dist $OutName
if (Get-Process WindowsBoostPro -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$appOut*" }) {
    throw "O Windows Boost Pro está aberto a partir de $appOut. Feche-o ou use -OutName outra_pasta."
}

Write-Host "==> Limpando saída anterior" -ForegroundColor Cyan
Remove-Item $appOut -Recurse -Force -ErrorAction SilentlyContinue

$selfContained = if ($FrameworkDependent) { "false" } else { "true" }
Write-Host "==> Publicando (self-contained=$selfContained, arquivo único, win-x64)" -ForegroundColor Cyan
dotnet publish "$root\src\WindowsBoostPro.App\WindowsBoostPro.App.csproj" `
    -c Release -r win-x64 --self-contained $selfContained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=$selfContained `
    -p:DebugType=none -o $appOut
if ($LASTEXITCODE -ne 0) { throw "Falha na publicação." }

function Sign-File([string]$file) {
    if (-not $CertThumbprint) { return }
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
        Where-Object FullName -match 'x64' | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { throw "signtool.exe não encontrado (instale o Windows SDK)." }
    Write-Host "==> Assinando $file" -ForegroundColor Cyan
    & $signtool.FullName sign /sha1 $CertThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $file
    if ($LASTEXITCODE -ne 0) { throw "Falha ao assinar $file" }
}
Sign-File (Join-Path $appOut "WindowsBoostPro.exe")

if ($Installer) {
    if (-not $CertThumbprint) {
        Write-Warning "Instalador sem assinatura: o Controle Inteligente de Aplicativos do Windows 11 bloqueia. Prefira a versão portátil (.\build.ps1)."
    }
    $iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw "Inno Setup 6 não encontrado. Instale com: winget install JRSoftware.InnoSetup" }
    Write-Host "==> Gerando instalador" -ForegroundColor Cyan
    & $iscc "/DAppSource=$appOut" "/O$dist" "$root\installer\WindowsBoostPro.iss"
    if ($LASTEXITCODE -ne 0) { throw "Falha ao gerar o instalador." }
    Get-ChildItem $dist -Filter "WindowsBoostPro-Setup-*.exe" | ForEach-Object { Sign-File $_.FullName }
}

if ($Portable) {
    Write-Host "==> Montando pacote portátil (não depende de instalador assinado)" -ForegroundColor Cyan
    # Monta em pasta temporária: a pasta de distribuição pode estar em uso (app aberto a partir dela)
    $port = Join-Path $env:TEMP "WindowsBoostPro-Portatil_$(Get-Random)"
    New-Item -ItemType Directory $port -Force | Out-Null
    Copy-Item "$appOut\*" $port -Recurse -Force
    foreach ($f in "install.ps1", "uninstall.ps1", "Instalar.cmd") {
        $text = [IO.File]::ReadAllText("$root\installer\portable\$f")
        $enc = if ($f -like "*.ps1") { New-Object Text.UTF8Encoding $true } else { New-Object Text.UTF8Encoding $false }
        [IO.File]::WriteAllText((Join-Path $port $f), $text, $enc)
    }
    $zip = Join-Path $dist "WindowsBoostPro-Portatil.zip"
    Compress-Archive -Path "$port\*" -DestinationPath $zip -Force
    # Cópia descompactada, pronta para rodar o Instalar.cmd
    $portDir = Join-Path $dist "WindowsBoostPro-Portatil"
    Remove-Item $portDir -Recurse -Force -ErrorAction SilentlyContinue
    Copy-Item $port $portDir -Recurse -Force
    Remove-Item $port -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "    $zip"
}

Write-Host "==> Concluído. Saída em $dist" -ForegroundColor Green
