; Inno Setup script for Hezb Clean.
; Build with installer\build-installer.ps1, which publishes the app first and
; passes AppVersion / PublishDir / OutputDir on the ISCC command line.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\release\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\release\installer"
#endif

#define AppName "Hezb Clean"
#define AppExe "HezbClean.App.exe"
#define AppPublisher "Hezb"

[Setup]
; Keep AppId stable across versions so upgrades replace the installed copy.
AppId={{6F2C8E0B-3D1A-4C8E-9B7F-2A5D4E1C9B63}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Per-machine by default; the user may choose a per-user install instead.
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename=HezbClean-Setup-{#AppVersion}
SetupIconFile=..\src\HezbClean.App\Assets\hezb.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
; Close a running copy before files are replaced (upgrade / uninstall).
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Self-contained folder publish shared by three programs: the app, the elevated
; admin helper and the Link Guard launcher (HezbClean.Link.exe). One copy of the
; .NET runtime serves all of them, instead of one per single-file exe.
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Remove the Link Guard browser registration (HKCU) so Windows stops offering
; a browser that no longer exists.
Filename: "{app}\{#AppExe}"; Parameters: "--unregister-link-guard"; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterLinkGuard"

; User data (%LOCALAPPDATA%\HezbClean: settings, logs, reports, moved folders)
; is intentionally kept on uninstall: it may hold folders the user relocated.
