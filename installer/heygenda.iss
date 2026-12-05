; Hey Genda setup. Compile with Inno Setup 6 (ISCC.exe).

; Two builds from one script (completion spec v1.1 §8.2): prod (default) and dev (ISCC /DDev). The dev setup has its own
; AppId, name, folder and output file, so it installs next to prod and never upgrades or removes it.
#define MyAppVersion "1.3.0"
#define MyAppExeName "HeyGenda.exe"
#ifdef Dev
  #define MyAppName "Hey Genda Dev"
  #define MyAppId "{{3C7D9B52-0E61-4A1F-B8C4-6D2E9F1A7B30}"
  #define MyOutput "HeyGenda-dev-setup"
  #define MyLinkScheme "alondra1-dev"
  #define MySource "..\artifacts\win-x64-dev"
  ; The app's data folder under Local AppData (HeyGenda.Core BuildEnvironment.DataFolder).
  #define MyDataFolder "alondra1-dev"
#else
  #define MyAppName "Hey Genda"
  ; Keep this id: it is what lets a newer setup upgrade an existing Hey Genda installation in place.
  #define MyAppId "{{8F4C2A91-6B1E-4D77-9C3A-1E5B7A0D4F22}"
  #define MyOutput "HeyGenda-setup"
  #define MyLinkScheme "heygenda"
  #define MySource "..\artifacts\win-x64"
  #define MyDataFolder "heygenda"
#endif

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppName}
VersionInfoVersion=1.3.0.0
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion=1.3.0.0
VersionInfoDescription=Hey Genda setup
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableWelcomePage=no
DisableProgramGroupPage=yes
DisableDirPage=no
OutputDir=..\artifacts
OutputBaseFilename={#MyOutput}
SetupLogging=no
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
; Hey Genda artwork: side panel on Welcome/Finish, bird in the page header. One file per DPI scale (100-250%); regenerate with branding\make-branding.ps1.
WizardImageFile=branding\wizard-164.bmp,branding\wizard-205.bmp,branding\wizard-246.bmp,branding\wizard-287.bmp,branding\wizard-328.bmp,branding\wizard-369.bmp,branding\wizard-410.bmp
WizardSmallImageFile=branding\small-55.bmp,branding\small-69.bmp,branding\small-82.bmp,branding\small-96.bmp,branding\small-110.bmp,branding\small-124.bmp,branding\small-138.bmp
WizardImageAlphaFormat=none
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=..\src\HeyGenda.App\Assets\heygenda.ico
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=yes
ChangesAssociations=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[InstallDelete]
; Hey Genda rename (AL1-SPEC-0017, D-021): an upgrade in place removes the binaries and shortcuts of the old name.
Type: files; Name: "{app}\Alondra1.exe"
Type: files; Name: "{app}\Alondra1.*.dll"
Type: files; Name: "{app}\Alondra1.*.json"
Type: files; Name: "{autoprograms}\Alondra1.lnk"
Type: files; Name: "{autoprograms}\Alondra1 Dev.lnk"
Type: files; Name: "{autodesktop}\Alondra1.lnk"
Type: files; Name: "{autodesktop}\Alondra1 Dev.lnk"

[Files]
Source: "{#MySource}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,*.xml"

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "{#MyAppName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; The app's own link scheme for the current user (shared-list invitations: the Web join page's "Open in the Windows
; app" button). Dev and production use different schemes, so each opens only its own app. Removed on uninstall.
Root: HKCU; Subkey: "Software\Classes\{#MyLinkScheme}"; ValueType: string; ValueName: ""; ValueData: "URL:{#MyAppName} link"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\{#MyLinkScheme}"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\{#MyLinkScheme}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"",0"
Root: HKCU; Subkey: "Software\Classes\{#MyLinkScheme}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch Hey Genda"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Settings, Personal mail, tasks, and credentials live in {localappdata}\heygenda and are kept on uninstall.

[Messages]
WelcomeLabel1=Welcome to Hey Genda
WelcomeLabel2=Hey Genda is your personal to-do app: tasks, lists and daily plans, local first. Mail and Notes are optional.%n%nThis will install [name/ver] on your computer. Your settings and data stay in their own folder and are kept across updates.
FinishedHeadingLabel=Hey Genda is ready
FinishedLabelNoIcons=Setup has installed [name] on your computer.
FinishedLabel=Setup has installed [name] on your computer. Open it from the Start menu or the shortcut.

[Code]
// Hey Genda palette (TColor is $00BBGGRR): text #2A2940, muted #5F5E7A, accent #55569E,
// chrome #F6F4FA, and #FBF9FE to match the top of the side image.
const
  HeyGendaText   = $0040292A;
  HeyGendaMuted  = $007A5E5F;
  HeyGendaAccent = $009E5655;
  HeyGendaChrome = $00FAF4F6;
  HeyGendaPage   = $00FEF9FB;

// ---------- Choose your features (Todo-first desktop spec INST-01, INST-02) ----------
// To-do is always installed and on. Mail and Notes are off unless chosen here or with the silent option
//   /MODULES=mail | notes | mail,notes | todo      (empty or absent: To-do only; any other name stops setup, exit code 1)
// The choice is handed to the app in {localappdata}\<data folder>\installer-features.json for this Windows user and
// read once at its next start. The page and the option apply only to a profile that never chose: an update, repair or
// reinstall over existing Hey Genda data keeps the choices made there (change them in Settings > Features).
var
  FeaturesPage: TInputOptionWizardPage;
  ModulesMail, ModulesNotes: Boolean;

function DataFile(const Name: String): String;
begin
  Result := ExpandConstant('{localappdata}\{#MyDataFolder}\') + Name;
end;

// A profile that already chose, or that holds data of an earlier version (the app migrates that one itself).
function ProfileHasChoices: Boolean;
begin
  Result := FileExists(DataFile('features.json')) or FileExists(DataFile('config.json'))
    or FileExists(DataFile('todo.db')) or FileExists(DataFile('personal.db'));
end;

// Reads /MODULES=. False when it names something unknown.
function ParseModules(Value: String): Boolean;
var
  Part: String;
  Comma: Integer;
begin
  Result := True;
  ModulesMail := False;
  ModulesNotes := False;
  Value := Lowercase(Value);
  while Value <> '' do
  begin
    Comma := Pos(',', Value);
    if Comma = 0 then
    begin
      Part := Trim(Value);
      Value := '';
    end
    else
    begin
      Part := Trim(Copy(Value, 1, Comma - 1));
      Value := Copy(Value, Comma + 1, Length(Value));
    end;
    if Part = 'mail' then
      ModulesMail := True
    else if Part = 'notes' then
      ModulesNotes := True
    else if (Part <> 'todo') and (Part <> '') then
      Result := False;
  end;
end;

function InitializeSetup: Boolean;
begin
  Result := ParseModules(ExpandConstant('{param:MODULES|}'));
  if not Result then
    SuppressibleMsgBox('Unknown module in /MODULES=. Use todo, mail and notes, separated by commas.', mbError, MB_OK, IDOK);
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (FeaturesPage <> nil) and (PageID = FeaturesPage.ID) and ProfileHasChoices;
end;

function BoolJson(Value: Boolean): String;
begin
  if Value then
    Result := 'true'
  else
    Result := 'false';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Mail, Notes: Boolean;
begin
  // Written only when the installation is done (cancelling changes nothing) and only for a profile that never chose.
  if (CurStep <> ssPostInstall) or ProfileHasChoices then
    exit;
  if WizardSilent then
  begin
    Mail := ModulesMail;
    Notes := ModulesNotes;
  end
  else
  begin
    Mail := FeaturesPage.Values[1];
    Notes := FeaturesPage.Values[2];
  end;
  ForceDirectories(ExpandConstant('{localappdata}\{#MyDataFolder}'));
  SaveStringToFile(DataFile('installer-features.json'),
    '{"schemaVersion":1,"modules":{"todo":true,"mail":' + BoolJson(Mail) + ',"notes":' + BoolJson(Notes) + '},"origin":"installer"}', False);
end;

procedure InitializeWizard;
begin
  FeaturesPage := CreateInputOptionPage(wpSelectDir, 'Choose your features',
    'To-do is always included. Add optional tools if you want them.',
    'Hey Genda is ready for your tasks. Add optional tools if you want to use more of Hey Genda on this computer. You can change these anytime in Settings.',
    False, False);
  FeaturesPage.Add('To-do (always included): organize your tasks, lists and daily plans.');
  FeaturesPage.Add('Mail: manage your email from Hey Genda.');
  FeaturesPage.Add('Notes: create and organize standalone notes.');
  FeaturesPage.Values[0] := True;
  FeaturesPage.CheckListBox.ItemEnabled[0] := False;
  // Unchecked on a new installation; preselected only by an explicit /MODULES= option.
  FeaturesPage.Values[1] := ModulesMail;
  FeaturesPage.Values[2] := ModulesNotes;

  WizardForm.Color := HeyGendaChrome;
  WizardForm.WelcomePage.Color := HeyGendaPage;
  WizardForm.FinishedPage.Color := HeyGendaPage;
  WizardForm.MainPanel.Color := clWhite;

  WizardForm.WelcomeLabel1.Font.Color := HeyGendaText;
  WizardForm.WelcomeLabel2.Font.Color := HeyGendaMuted;
  WizardForm.FinishedHeadingLabel.Font.Color := HeyGendaText;
  WizardForm.FinishedLabel.Font.Color := HeyGendaMuted;

  WizardForm.PageNameLabel.Font.Color := HeyGendaText;
  WizardForm.PageDescriptionLabel.Font.Color := HeyGendaMuted;
  WizardForm.SelectDirLabel.Font.Color := HeyGendaText;
  WizardForm.ReadyLabel.Font.Color := HeyGendaText;
  WizardForm.StatusLabel.Font.Color := HeyGendaAccent;
  WizardForm.FilenameLabel.Font.Color := HeyGendaMuted;
end;
