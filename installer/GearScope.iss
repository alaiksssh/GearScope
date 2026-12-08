; =====================================================================
;  GearScope installer (Inno Setup 6) - built by build\build.ps1
;  One click: installs the app, the PawnIO sensor driver if missing,
;  registers the admin task (no UAC prompt at each start) and the
;  start-with-Windows task, then launches the app.
;  The uninstaller removes everything GearScope installed
;  ("GearScope.exe --uninstall": tasks, PawnIO when it was not on
;  the PC before, settings and history).
;  The app's own updates run it with /SILENT, and /RELAUNCH=0 when the
;  user quit the app (it then stays closed).
;  Opened by hand, as the installers of ClipShelf, FileDeck and
;  HubStation: no page, only a small window with a progress bar, then the
;  desktop shortcut is made and GearScope starts (the user's choice of
;  2026-12-07). (Starting itself again with /SILENT is not possible: the
;  setup's own file is locked while it runs, even to a copy.)
; =====================================================================
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#define AppName "GearScope"
#define Out "..\build\out"

[Setup]
AppId={{6B1E4C2A-8F3D-4E7B-9A51-2C7D0E9F4A63}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=GearScope
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
; the AppId is the one of PeriphMonitor, the app's name up to 1.0.11: never reuse its folder and Start menu group
UsePreviousAppDir=no
UsePreviousGroup=no
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir={#Out}
OutputBaseFilename=GearScope-Setup-{#AppVersion}
SetupIconFile=..\src\GearScope\app.ico
UninstallDisplayIcon={app}\GearScope.exe
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
LZMADictionarySize=131072
LZMANumFastBytes=273
WizardStyle=modern
ShowLanguageDialog=no
LanguageDetectionMethod=uilanguage
; no Restart Manager page: the wizard shows no page, and CurStepChanged stops GearScope itself
CloseApplications=no
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[CustomMessages]
en.Pawn=Installing the PawnIO sensor driver (CPU temperature, fans)...
fr.Pawn=Installation du pilote de capteurs PawnIO (température CPU, ventilateurs)...
en.Tasks=Setting up the automatic start...
fr.Tasks=Configuration du démarrage automatique...
en.UninstallName=Uninstall GearScope
fr.UninstallName=Désinstaller GearScope
en.Cleanup=Removing everything GearScope installed...
fr.Cleanup=Suppression de tout ce que GearScope a installé...

[Files]
Source: "{#Out}\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; kept in the app folder: the uninstaller uses it to remove PawnIO again
Source: "..\redist\PawnIO_setup.exe"; DestDir: "{app}\redist"; Flags: ignoreversion

[Registry]
; remembered for the uninstaller: PawnIO was installed by this setup
Root: HKLM; Subkey: "SOFTWARE\GearScope"; ValueType: string; ValueName: "InstalledPawnIO"; ValueData: "1"; Check: NeedPawnIO
Root: HKLM; Subkey: "SOFTWARE\GearScope"; Flags: uninsdeletekey

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\GearScope.exe"
Name: "{group}\{cm:UninstallName}"; Filename: "{uninstallexe}"; IconFilename: "{app}\GearScope.exe"
Name: "{app}\{cm:UninstallName}"; Filename: "{uninstallexe}"; IconFilename: "{app}\GearScope.exe"

[Run]
Filename: "{app}\redist\PawnIO_setup.exe"; Parameters: "-install -silent"; StatusMsg: "{cm:Pawn}"; Flags: waituntilterminated; Check: NeedPawnIO
Filename: "{app}\GearScope.exe"; Parameters: "--register-task --autostart"; StatusMsg: "{cm:Tasks}"; Flags: runhidden waituntilterminated
; The shortcut is made by CreateDesktopIcon (the command does nothing), only by a hand install:
; an update leaves the desktop as it is.
Filename: "{sys}\cmd.exe"; Parameters: "/c exit"; Flags: runhidden; Check: Fresh; AfterInstall: CreateDesktopIcon
Filename: "{sys}\schtasks.exe"; Parameters: "/run /tn ""GearScope"""; Flags: runhidden nowait; Check: Relaunch

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im GearScope.exe"; Flags: runhidden; RunOnceId: "KillApp"
Filename: "{app}\GearScope.exe"; Parameters: "--uninstall"; StatusMsg: "{cm:Cleanup}"; Flags: runhidden waituntilterminated; RunOnceId: "Cleanup"

[UninstallDelete]
Type: files; Name: "{autodesktop}\{#AppName}.lnk"
Type: filesandordirs; Name: "{app}"
Type: filesandordirs; Name: "{userappdata}\GearScope"

[Code]
function NeedPawnIO: Boolean;
begin
  Result := not RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\PawnIO');
end;

procedure CreateDesktopIcon;
begin
  CreateShellLink(ExpandConstant('{autodesktop}\{#AppName}.lnk'), '{#AppName}',
    ExpandConstant('{app}\GearScope.exe'), '', ExpandConstant('{app}'), '', 0, SW_SHOWNORMAL);
end;

{ A hand install (an update runs silent) }
function Fresh: Boolean;
begin
  Result := not WizardSilent;
end;

{ Opened by hand: the wizard becomes a small window with the step and the progress bar, as the
  one-click installers of the other apps. Everything else of the wizard is hidden. }
procedure InitializeWizard;
var
  f: TWizardForm;
begin
  if WizardSilent then exit;
  f := WizardForm;
  f.StatusLabel.Parent := f;
  f.ProgressGauge.Parent := f;
  f.FilenameLabel.Visible := False;
  f.OuterNotebook.Visible := False;
  f.Bevel.Visible := False;
  f.ClientWidth := ScaleX(440);
  f.ClientHeight := ScaleY(96);
  f.StatusLabel.SetBounds(ScaleX(20), ScaleY(18), ScaleX(400), ScaleY(18));
  f.ProgressGauge.SetBounds(ScaleX(20), ScaleY(52), ScaleX(400), ScaleY(20));
  f.Position := poScreenCenter;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if WizardSilent then exit;
  WizardForm.BackButton.Visible := False;
  WizardForm.CancelButton.Visible := False;
  { Inno shows the first page even when every page is turned off: its button stays, out of
    sight, and is clicked through at once (a posted BM_CLICK; a direct call is ignored there). }
  WizardForm.NextButton.Left := -ScaleX(1000);
  if CurPageID < wpPreparing then
    PostMessage(WizardForm.NextButton.Handle, $00F5, 0, 0);
end;

{ /RELAUNCH=0: an update installed after the user quit the app, which stays closed }
function Relaunch: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|1}') <> '0';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  rc: Integer;
begin
  { update: stop the running app so its files can be replaced }
  if CurStep = ssInstall then
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im GearScope.exe', '', SW_HIDE, ewWaitUntilTerminated, rc);
end;

