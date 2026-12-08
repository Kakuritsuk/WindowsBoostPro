; Instalador do Windows Boost Pro — Inno Setup 6
; Gerado por build.ps1 -Installer (ou: ISCC.exe /DAppSource=..\dist\app WindowsBoostPro.iss)

#define AppName "Windows Boost Pro"
#define AppVersion "1.0.0"
#define AppPublisher "Windows Boost Pro"
#define AppExe "WindowsBoostPro.exe"
#ifndef AppSource
  #define AppSource "..\dist\app"
#endif

[Setup]
AppId={{8F3B5E2A-6C1D-4B7A-9E42-1D2C3B4A5F60}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\Windows Boost Pro
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputBaseFilename=WindowsBoostPro-Setup-{#AppVersion}
SetupIconFile=..\src\WindowsBoostPro.App\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
PrivilegesRequired=admin
CloseApplications=yes

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "Criar atalho na Área de Trabalho"; GroupDescription: "Atalhos:"

[Files]
Source: "{#AppSource}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Abrir o {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Remove a entrada de inicialização automática criada pelo próprio app (se existir)
Filename: "reg.exe"; Parameters: "delete ""HKCU\Software\Microsoft\Windows\CurrentVersion\Run"" /v WindowsBoostPro /f"; Flags: runhidden; RunOnceId: "RemoveRunKey"

[Code]
function InitializeUninstall(): Boolean;
begin
  Result := True;
  MsgBox('As alterações feitas pelo Windows Boost Pro continuam no sistema após a desinstalação.' + #13#10 +
         'Para revertê-las, use Relatórios > "Desfazer todas" ANTES de desinstalar.' + #13#10 +
         'Seus dados (histórico, backups .reg e logs) ficam em %LOCALAPPDATA%\WindowsBoostPro.', mbInformation, MB_OK);
end;
