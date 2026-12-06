; =====================================================================
;  GearScope installer (Inno Setup 6) - built by build\build.ps1
;  One click: installs the app, the PawnIO sensor driver if missing,
;  registers the admin task (no UAC prompt at each start) and the
;  start-with-Windows task, then launches the app.
;  The uninstaller removes everything GearScope installed
;  ("GearScope.exe --uninstall": tasks, PawnIO when it was not on
;  the PC before, settings and history, plus the Rainmeter skins and
;  Rainmeter that versions before 1.0.10 could install).
;  The app was called PeriphMonitor up to 1.0.11. The AppId is the same,
;  so this setup replaces that install: its folder, shortcuts, tasks and
;  process go; its settings folder is moved by the app at its first start.
;  The app's own updates run it with /SILENT, and /RELAUNCH=0 when the
;  user quit the app (it then stays closed).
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
; not the PeriphMonitor folder and Start menu group of the install it replaces
UsePreviousAppDir=no
UsePreviousGroup=no
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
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
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[CustomMessages]
en.Pawn=Installing the PawnIO sensor driver (CPU temperature, fans)...
fr.Pawn=Installation du pilote de capteurs PawnIO (température CPU, ventilateurs)...
en.Tasks=Setting up the automatic start...
fr.Tasks=Configuration du démarrage automatique...
en.Launch=Launch GearScope
fr.Launch=Lancer GearScope
en.Desktop=Create a shortcut on the desktop
fr.Desktop=Créer un raccourci sur le bureau
en.DeleteSetup=Delete this installer file when I click Finish
fr.DeleteSetup=Supprimer ce fichier d'installation quand je clique sur Terminer
en.UninstallName=Uninstall GearScope
fr.UninstallName=Désinstaller GearScope
en.Cleanup=Removing everything GearScope installed...
fr.Cleanup=Suppression de tout ce que GearScope a installé...
en.Where=GearScope runs in the background. You will find it in the notification area: the ^ arrow next to the clock, at the bottom right of the screen. Click its icon to open it.%n%nTo uninstall it: Settings > Uninstall in the app, the Start menu folder, or Windows Settings > Apps.
fr.Where=GearScope tourne en arrière-plan. Tu le retrouves dans la zone de notification : la flèche ^ à côté de l'horloge, en bas à droite de l'écran. Clique sur son icône pour l'ouvrir.%n%nPour le désinstaller : Paramètres > Désinstaller dans l'app, le dossier du menu Démarrer, ou Paramètres Windows > Applications.

[InstallDelete]
; update from a version before 1.0.10: the Rainmeter setup is no longer shipped
Type: files; Name: "{app}\redist\Rainmeter-*.exe"
; update from PeriphMonitor (up to 1.0.11): its program folder, Start menu folder and desktop shortcut
Type: filesandordirs; Name: "{autopf}\PeriphMonitor"
Type: filesandordirs; Name: "{autoprograms}\PeriphMonitor"
Type: files; Name: "{autodesktop}\PeriphMonitor.lnk"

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
; Finish page, all ticked by default (the shortcut is made by CreateDesktopIcon, the command does nothing).
; A silent update leaves the desktop as it is (a PeriphMonitor shortcut is replaced in CurStepChanged).
Filename: "{sys}\cmd.exe"; Parameters: "/c exit"; Description: "{cm:Desktop}"; Flags: postinstall runhidden skipifsilent; AfterInstall: CreateDesktopIcon
Filename: "{sys}\schtasks.exe"; Parameters: "/run /tn ""GearScope"""; Description: "{cm:Launch}"; Flags: postinstall runhidden nowait; Check: Relaunch
Filename: "{cmd}"; Parameters: "/c for /l %i in (1,1,30) do @(ping -n 2 127.0.0.1 >nul & del /f /q ""{srcexe}"" >nul 2>&1 & if not exist ""{srcexe}"" exit)"; Description: "{cm:DeleteSetup}"; Flags: postinstall runhidden nowait; Check: not WizardSilent

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im GearScope.exe"; Flags: runhidden; RunOnceId: "KillApp"
Filename: "{app}\GearScope.exe"; Parameters: "--uninstall"; StatusMsg: "{cm:Cleanup}"; Flags: runhidden waituntilterminated; RunOnceId: "Cleanup"

[UninstallDelete]
Type: files; Name: "{autodesktop}\{#AppName}.lnk"
Type: filesandordirs; Name: "{app}"
Type: filesandordirs; Name: "{userappdata}\GearScope"
Type: filesandordirs; Name: "{userappdata}\PeriphMonitor"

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

{ /RELAUNCH=0: an update installed after the user quit the app, which stays closed }
function Relaunch: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|1}') <> '0';
end;

var
  HadOldDesktopIcon: Boolean;

procedure CurStepChanged(CurStep: TSetupStep);
var
  rc: Integer;
  pawn: String;
begin
  { update: stop the running app (and PeriphMonitor, its old name) so its files can be replaced }
  if CurStep = ssInstall then
  begin
    HadOldDesktopIcon := FileExists(ExpandConstant('{autodesktop}\PeriphMonitor.lnk'));
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im GearScope.exe', '', SW_HIDE, ewWaitUntilTerminated, rc);
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im PeriphMonitor.exe', '', SW_HIDE, ewWaitUntilTerminated, rc);
  end;
  if CurStep = ssPostInstall then
  begin
    { what PeriphMonitor remembered for its uninstaller (PawnIO installed by it) moves to the new key }
    if RegQueryStringValue(HKLM, 'SOFTWARE\PeriphMonitor', 'InstalledPawnIO', pawn) then
      RegWriteStringValue(HKLM, 'SOFTWARE\GearScope', 'InstalledPawnIO', pawn);
    RegDeleteKeyIncludingSubkeys(HKLM, 'SOFTWARE\PeriphMonitor');
    if HadOldDesktopIcon then CreateDesktopIcon;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  { last page: where to find the app }
  if CurPageID = wpFinished then
  begin
    WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10 + ExpandConstant('{cm:Where}');
    WizardForm.AdjustLabelHeight(WizardForm.FinishedLabel);
    WizardForm.RunList.Top := WizardForm.FinishedLabel.Top + WizardForm.FinishedLabel.Height + ScaleY(14);
  end;
end;
