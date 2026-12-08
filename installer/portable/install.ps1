# Instalação portátil do Windows Boost Pro (por usuário, sem administrador)
param([switch]$Silent)
$ErrorActionPreference = "Stop"
$src = $PSScriptRoot
$dest = Join-Path $env:LOCALAPPDATA "Programs\WindowsBoostPro"
$exeName = "WindowsBoostPro.exe"
$version = "1.0.0"

Write-Host ""
Write-Host "  Windows Boost Pro $version - instalação" -ForegroundColor Cyan
Write-Host "  Destino: $dest"
Write-Host ""

if (-not (Test-Path (Join-Path $src $exeName))) { throw "$exeName não encontrado ao lado do instalador." }

# Fecha o app se estiver aberto a partir do destino
Get-Process WindowsBoostPro -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dest*" } | ForEach-Object {
    Write-Host "  Fechando a versão aberta..." ; $_.CloseMainWindow() | Out-Null; if (-not $_.WaitForExit(5000)) { $_.Kill() }
}

New-Item -ItemType Directory -Force -Path $dest | Out-Null
Copy-Item (Join-Path $src $exeName) $dest -Force
if (Test-Path (Join-Path $src "Tools")) { Copy-Item (Join-Path $src "Tools") $dest -Recurse -Force }
Copy-Item (Join-Path $src "uninstall.ps1") $dest -Force
Write-Host "  [OK] Arquivos copiados" -ForegroundColor Green

# Atalhos
$shell = New-Object -ComObject WScript.Shell
function New-Shortcut($path) {
    $s = $shell.CreateShortcut($path)
    $s.TargetPath = Join-Path $dest $exeName
    $s.WorkingDirectory = $dest
    $s.IconLocation = (Join-Path $dest $exeName) + ",0"
    $s.Description = "Otimização e diagnóstico do Windows"
    $s.Save()
}
$startMenu = Join-Path ([Environment]::GetFolderPath("Programs")) "Windows Boost Pro.lnk"
New-Shortcut $startMenu
Write-Host "  [OK] Atalho no menu Iniciar" -ForegroundColor Green
$desktopLnk = Join-Path ([Environment]::GetFolderPath("Desktop")) "Windows Boost Pro.lnk"
$wantDesktop = $true
if (-not $Silent) { $wantDesktop = (Read-Host "  Criar atalho na Área de Trabalho? (S/n)") -notmatch '^[nN]' }
if ($wantDesktop) { New-Shortcut $desktopLnk; Write-Host "  [OK] Atalho na Área de Trabalho" -ForegroundColor Green }

# Registro em "Aplicativos instalados"
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WindowsBoostPro"
New-Item -Path $key -Force | Out-Null
$size = [int]((Get-ChildItem $dest -Recurse -File | Measure-Object Length -Sum).Sum / 1KB)
$uninst = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$dest\uninstall.ps1`""
$props = @{
    DisplayName = "Windows Boost Pro"; DisplayVersion = $version; Publisher = "Windows Boost Pro"
    DisplayIcon = "$dest\$exeName"; InstallLocation = $dest; UninstallString = $uninst; QuietUninstallString = "$uninst -Silent"
    InstallDate = (Get-Date -Format yyyyMMdd); NoModify = 1; NoRepair = 1; EstimatedSize = $size
}
foreach ($k in $props.Keys) {
    $type = if ($props[$k] -is [int]) { "DWord" } else { "String" }
    New-ItemProperty -Path $key -Name $k -Value $props[$k] -PropertyType $type -Force | Out-Null
}
Write-Host "  [OK] Registrado em Aplicativos instalados" -ForegroundColor Green
Write-Host ""
Write-Host "  Instalação concluída!" -ForegroundColor Cyan

if (-not $Silent) {
    if ((Read-Host "  Abrir o Windows Boost Pro agora? (S/n)") -notmatch '^[nN]') { Start-Process (Join-Path $dest $exeName) }
}
