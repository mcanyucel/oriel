; Oriel installer (Inno Setup 6.6+). Build it with installer\build.ps1: that publishes the app (Native AOT)
; and passes AppVersion (from src\Oriel.App\Oriel.App.csproj) and PublishDir.
;
; Installs per user by default (no admin prompt); the first page offers "install for all users" instead.
; scrcpy is not bundled: if it isn't found, the last page offers to install it with winget.
; Uninstalling keeps the config (%APPDATA%\Oriel) and logs (%LOCALAPPDATA%\Oriel).

#define AppName "Oriel"
#define AppExe "Oriel.exe"
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish"
#endif

[Setup]
; Never change AppId: it is how upgrades and the uninstaller find an existing install.
AppId={{5EB5A3AC-F9FC-4CF4-8B2A-4D128F3CB979}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Mustafa Can Yucel
AppPublisherURL=https://github.com/mcanyucel/oriel
AppSupportURL=https://github.com/mcanyucel/oriel/issues
AppUpdatesURL=https://github.com/mcanyucel/oriel/releases
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\artifacts
OutputBaseFilename=Oriel-{#AppVersion}-setup
SetupIconFile=..\src\Oriel.App\Assets\oriel.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern dynamic
WizardSmallImageFile=wizard-55.png,wizard-69.png,wizard-83.png,wizard-110.png,wizard-138.png
WizardSmallImageFileDynamicDark=wizard-55.png,wizard-69.png,wizard-83.png,wizard-110.png,wizard-138.png
WizardImageFile=wizard-panel-164.png,wizard-panel-328.png
WizardImageFileDynamicDark=wizard-panel-164.png,wizard-panel-328.png
Compression=lzma2/ultra64
SolidCompression=yes
; Upgrading or uninstalling while Oriel runs: ask to close it first. The app holds this mutex
; (SingleInstance.MutexName); the uninstaller only checks the mutex, not files in use. An update runs Setup silently,
; where that question would cancel it, so Oriel lets go of the mutex first (SingleInstance.Release).
AppMutex=Oriel.Running
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
; Native parts of Avalonia (Skia, HarfBuzz, ANGLE) that AOT can't link into the exe.
Source: "{#PublishDir}\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; Shown on the last page only when scrcpy is missing. The console window stays open if winget fails.
Filename: "{cmd}"; Parameters: "/c winget install --id Genymobile.scrcpy --exact --accept-source-agreements --accept-package-agreements || pause"; \
  Description: "Install scrcpy with winget (Oriel needs it)"; Flags: postinstall waituntilterminated skipifsilent; Check: NeedsScrcpy
; No skipifsilent: a silent install is Oriel updating itself, and Oriel has to open again afterwards.
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: postinstall nowait

[Code]
// Same places the app looks (ToolLocator) apart from a path in the config, which a fresh install doesn't have.
function NeedsScrcpy: Boolean;
begin
  Result := (FileSearch('scrcpy.exe', GetEnv('PATH')) = '') and
            not FileExists(ExpandConstant('{localappdata}\Microsoft\WinGet\Links\scrcpy.exe'));
end;
