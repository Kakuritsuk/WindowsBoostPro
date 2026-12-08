# Desinstalação do Windows Boost Pro (instalação portátil)
param([switch]$Silent)
$dest = Join-Path $env:LOCALAPPDATA "Programs\WindowsBoostPro"

if (-not $Silent) {
    Add-Type -AssemblyName PresentationFramework
    $msg = "Desinstalar o Windows Boost Pro?`n`nAs alterações feitas pelo app continuam no sistema. Para revertê-las, cancele e use Relatórios > 'Desfazer todas' antes.`n`nSeus dados (histórico, backups .reg e logs) ficam em %LOCALAPPDATA%\WindowsBoostPro."
    if ([System.Windows.MessageBox]::Show($msg, "Windows Boost Pro", "YesNo", "Question") -ne "Yes") { exit 1 }
}

Get-Process WindowsBoostPro -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dest*" } | ForEach-Object { $_.Kill(); $_.WaitForExit(5000) | Out-Null }

Remove-Item (Join-Path ([Environment]::GetFolderPath("Programs")) "Windows Boost Pro.lnk") -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath("Desktop")) "Windows Boost Pro.lnk") -Force -ErrorAction SilentlyContinue
Remove-Item "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WindowsBoostPro" -Recurse -Force -ErrorAction SilentlyContinue
# Entrada de inicialização automática criada pelo app (se o usuário ativou)
Remove-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name WindowsBoostPro -ErrorAction SilentlyContinue

# Remove a pasta do programa (o script está dentro dela: apaga em segundo plano)
Start-Process cmd.exe -ArgumentList "/c timeout /t 2 >nul & rmdir /s /q `"$dest`"" -WindowStyle Hidden
if (-not $Silent) { [System.Windows.MessageBox]::Show("Windows Boost Pro removido.", "Windows Boost Pro") | Out-Null }
