; Sonicast Windows installer. Build with Build-Release.ps1, which supplies the defines below.
#ifndef AppVersion
  #error Define AppVersion, for example /DAppVersion=0.1.0-beta.1
#endif
#ifndef FileVersion
  #error Define FileVersion, for example /DFileVersion=0.1.0.1
#endif
#ifndef SourceDir
  #error Define SourceDir as the published application folder
#endif
#ifndef OutputName
  #define OutputName "Sonicast-Setup-" + AppVersion + "-x64"
#endif
#define AppName "Sonicast"
#define AppExe "Sonicast.exe"
#define RepositoryUrl "https://github.com/MahammadPiriyev/sonicast"

[Setup]
; The AppId identifies the installation for upgrades and uninstall. Never change it.
AppId={{6B348CAC-885E-4C81-B96B-565243810A73}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=MahammadPiriyev
AppCopyright=Copyright (c) 2026 MahammadPiriyev
AppPublisherURL={#RepositoryUrl}
AppSupportURL={#RepositoryUrl}/issues
AppUpdatesURL={#RepositoryUrl}/releases
VersionInfoVersion={#FileVersion}
VersionInfoProductName={#AppName}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup

; Per-user installation: no administrator rights, nothing outside the user's profile.
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableDirPage=no
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
UsePreviousTasks=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Process loopback capture needs build 20348, which in practice means Windows 11 or Server 2022.
MinVersion=10.0.20348

; The application holds this mutex while running. Setup and uninstall wait for it to be closed.
AppMutex=Local\Sonicast.Desktop.v1
SetupMutex=Local\Sonicast.Setup
RestartApplications=no

SetupIconFile={#SourcePath}..\..\src\Sonicast.Desktop\Assets\sonicast.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern dark
WizardImageFile={#SourcePath}wizard-100.bmp,{#SourcePath}wizard-200.bmp
WizardSmallImageFile={#SourcePath}wizard-small-100.png,{#SourcePath}wizard-small-200.png
DisableWelcomePage=no

OutputBaseFilename={#OutputName}
Compression=lzma2/max
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

; User settings and calibration profiles live in {localappdata}\Sonicast, outside {app}.
; Setup never writes them and uninstall deliberately leaves them in place.
