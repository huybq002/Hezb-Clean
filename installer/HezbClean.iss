; Inno Setup script for Hezb Cleaner.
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

#define AppName "Hezb Cleaner"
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

; User data (%LOCALAPPDATA%\HezbClean) is removed in [Code] (CurUninstallStepChanged).

[Code]
const
  StillRunningMessage =
    'Hezb Cleaner could not be closed. Close it from Task Manager (HezbClean.App, HezbClean.Elevated), then try again.';

function DirHasEntries(const Dir: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(Dir + '\*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
        begin
          Result := True;
          Exit;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

// Deletes everything in Dir except the entry named Keep.
procedure DeleteAllExcept(const Dir, Keep: String);
var
  FindRec: TFindRec;
begin
  if FindFirst(Dir + '\*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') and (CompareText(FindRec.Name, Keep) <> 0) then
        begin
          if FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then
            DelTree(Dir + '\' + FindRec.Name, True, True, True)
          else
            DeleteFile(Dir + '\' + FindRec.Name);
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

// The app, its hidden admin helper (runs DISM during a Windows cleanup) and the link
// launcher all load the runtime DLLs from the install folder. Windows then refuses to
// replace or delete them ("DeleteFile failed; code 5"), and the Restart Manager cannot
// close the windowless elevated helper. Find anything running from the install folder
// and stop it (with its child processes, e.g. DISM) before files are replaced or removed.

// Text for a single-quoted PowerShell string.
function PsQuote(const Value: String): String;
begin
  Result := Value;
  StringChangeEx(Result, '''', '''''', True);
end;

function InstallFolderProcessFilter: String;
begin
  // A plain prefix comparison: no wildcards, so [ ] or ' in the path are safe. A process whose
  // path cannot be read (the elevated helper seen from a non-elevated setup) is matched by name.
  Result :=
    '$d = ''' + PsQuote(AddBackslash(ExpandConstant('{app}'))) + '''; ' +
    'Get-Process | Where-Object { ($_.Path -and $_.Path.StartsWith($d, [StringComparison]::OrdinalIgnoreCase)) -or ' +
    '(-not $_.Path -and (''HezbClean.App'', ''HezbClean.Elevated'', ''HezbClean.Link'') -contains $_.ProcessName) }';
end;

function PowerShellExe: String;
begin
  Result := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
end;

function HezbCleanIsRunning: Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(
    PowerShellExe,
    '-NoProfile -NonInteractive -Command "if (@(' + InstallFolderProcessFilter + ').Count -gt 0) { exit 0 } else { exit 1 }"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

procedure StopHezbClean;
var
  ResultCode: Integer;
begin
  Exec(
    PowerShellExe,
    '-NoProfile -NonInteractive -Command "' + InstallFolderProcessFilter + ' | ForEach-Object { taskkill /F /T /PID $_.Id | Out-Null }"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  // Give Windows a moment to release the file handles.
  Sleep(1500);
end;

function NotClosedMessage: String;
begin
  Result := StillRunningMessage;
  if not IsAdmin then
    Result := Result + #13#10 + #13#10 +
      'A cleanup running as administrator can only be stopped by an administrator: let it finish first.';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';

  if not DirExists(ExpandConstant('{app}')) then
    Exit;

  if not HezbCleanIsRunning then
    Exit;

  if not WizardSilent then
  begin
    if MsgBox(
      'Hezb Cleaner is running (it may be in the middle of a cleanup).' + #13#10 + #13#10 +
      'Setup has to close it to update the files. A cleanup in progress will be stopped.' + #13#10 + #13#10 +
      'Close it and continue?',
      mbConfirmation, MB_YESNO) = IDNO then
    begin
      Result := 'Close Hezb Cleaner (and wait for any cleanup to finish), then run Setup again.';
      Exit;
    end;
  end;

  StopHezbClean;

  if HezbCleanIsRunning then
    Result := NotClosedMessage;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Root, Moved: String;
  KeepMoved: Boolean;
begin
  // Before files are removed: stop anything still running from the install folder
  // (the user already confirmed the uninstall).
  if CurUninstallStep = usUninstall then
  begin
    if HezbCleanIsRunning then
    begin
      StopHezbClean;
      if HezbCleanIsRunning and not UninstallSilent then
        MsgBox(NotClosedMessage, mbError, MB_OK);
    end;
    Exit;
  end;

  if CurUninstallStep <> usPostUninstall then
    Exit;

  // User data. The "moved" folder holds files the user relocated with the app, so it is
  // only deleted when the user agrees, and never on a silent uninstall.
  Root := ExpandConstant('{localappdata}\HezbClean');
  if not DirExists(Root) then
    Exit;

  Moved := Root + '\moved';
  KeepMoved := False;
  if DirHasEntries(Moved) then
  begin
    KeepMoved := UninstallSilent or
      (MsgBox(
        'Hezb Cleaner also stores folders you moved with the app in:' + #13#10 + Moved + #13#10 + #13#10 +
        'Delete them too? Choose No to keep these files.',
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDNO);
  end;

  if KeepMoved then
    DeleteAllExcept(Root, 'moved')
  else
    DelTree(Root, True, True, True);
end;
