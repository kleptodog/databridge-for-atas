; DataBridge for ATAS v{#AppVersion} — Per-user Inno Setup 6 installer script
; Framework-dependent: checks for Microsoft ASP.NET Core Runtime 10 (x64)
; and never bundles .NET runtime binaries.

#define AppName "DataBridge for ATAS"
#ifndef AppVersion
  #define AppVersion "1.0.1"
#endif
#define AppPublisher "DataBridge for ATAS"
#define StageDir "..\dist\stage"

[Setup]
AppId={{7A9B4C3E-2D51-4F8A-9E62-1B8D4F5C0A77}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=DataBridge-for-ATAS-Setup-{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
InfoBeforeFile=..\docs\INSTALLER_INFO_BEFORE.txt
InfoAfterFile=..\docs\INSTALLER_INFO_AFTER.txt
LicenseFile=..\LICENSE
UninstallDisplayIcon={app}\DataBridge.Host.exe
DisableProgramGroupPage=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[InstallDelete]
; v1.0.0 shipped these publish artifacts. Never sweep the user's install directory.
Type: files; Name: "{app}\DataBridge.Host.pdb"; Check: IsDataBridgeUpgrade
Type: files; Name: "{app}\DataBridge.McpProxy.pdb"; Check: IsDataBridgeUpgrade
Type: files; Name: "{app}\DataBridge.Host.staticwebassets.endpoints.json"; Check: IsDataBridgeUpgrade
Type: files; Name: "{app}\web.config"; Check: IsLegacyWebConfig

[Files]
Source: "{#StageDir}\app\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml,*.dbg,*.log,*.tmp,web.config,*staticwebassets*,ATAS.*.dll,OFT.*.dll,Utils.Common.dll,System.Drawing.Common.dll"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#StageDir}\readers\DataBridge.AtasReader.dll"; DestDir: "{app}\readers"; Flags: ignoreversion
Source: "{#StageDir}\readers\DataBridge.AtasReaderX.dll"; DestDir: "{app}\readers"; Flags: ignoreversion
Source: "{#StageDir}\docs\*"; DestDir: "{app}\docs"; Excludes: "*.pdb,*.tmp,*.log"; Flags: ignoreversion recursesubdirs createallsubdirs

; Install only the matching reader DLL(s) into detected ATAS platform indicator folders.
Source: "{#StageDir}\readers\DataBridge.AtasReader.dll"; DestDir: "{userappdata}\ATAS\Indicators"; Check: HasAtasClassic; BeforeInstall: BackupClassicReader; Flags: ignoreversion
Source: "{#StageDir}\readers\DataBridge.AtasReaderX.dll"; DestDir: "{userappdata}\ATAS X\Indicators"; Check: HasAtasX; BeforeInstall: BackupXReader; Flags: ignoreversion

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "DataBridgeForAtas"; ValueData: """{app}\DataBridge.Host.exe"""; Flags: uninsdeletevalue

[Icons]
Name: "{group}\DataBridge for ATAS - Status & Setup Check"; Filename: "{app}\DataBridge.McpProxy.exe"; Parameters: "--check --pause"
Name: "{group}\DataBridge for ATAS - Connection Guide"; Filename: "{app}\docs\CONNECTION_GUIDE.html"
Name: "{group}\DataBridge for ATAS - User Guide"; Filename: "{app}\docs\USER_GUIDE.html"
Name: "{group}\Uninstall DataBridge for ATAS"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\DataBridge.Host.exe"; Parameters: "--init"; Flags: runhidden waituntilterminated
Filename: "{app}\DataBridge.Host.exe"; Flags: runhidden nowait postinstall skipifsilent; Description: "Start DataBridge for ATAS background host"
Filename: "{app}\docs\CONNECTION_GUIDE.html"; Flags: shellexec postinstall skipifsilent; Description: "Open Connection Guide (copy-paste setup prompt for your AI app)"
Filename: "{app}\DataBridge.McpProxy.exe"; Parameters: "--check --pause"; Flags: nowait postinstall skipifsilent; Description: "Run Status & Setup Check now"
Filename: "{app}\docs"; Flags: shellexec nowait postinstall skipifsilent unchecked; Description: "Open docs folder in Windows Explorer (guides and checklist)"

[UninstallRun]
Filename: "{app}\DataBridge.Host.exe"; Parameters: "--stop"; Flags: runhidden waituntilterminated; RunOnceId: "StopDataBridgeHost"

[UninstallDelete]
; Remove ONLY our exact reader DLLs — never touch other indicators.
Type: files; Name: "{userappdata}\ATAS\Indicators\DataBridge.AtasReader.dll"
Type: files; Name: "{userappdata}\ATAS X\Indicators\DataBridge.AtasReaderX.dll"
; Remove runtime config, locks, bridge descriptors and logs; preserve history\ by default.
Type: files; Name: "{localappdata}\DataBridge\ATAS\config.json"
Type: files; Name: "{localappdata}\DataBridge\ATAS\host.lock"
Type: filesandordirs; Name: "{localappdata}\DataBridge\ATAS\bridges"
Type: filesandordirs; Name: "{localappdata}\DataBridge\ATAS\logs"

[Code]
var
  PrereqPage: TWizardPage;
  PrereqStatusLabel: TNewStaticText;
  DownloadBtn: TNewButton;
  RecheckBtn: TNewButton;

function IsDataBridgeUpgrade(): Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\DataBridge.Host.exe')) and
            FileExists(ExpandConstant('{app}\DataBridge.McpProxy.exe'));
end;

function IsLegacyWebConfig(): Boolean;
var
  ConfigPath: String;
begin
  Result := False;
  ConfigPath := ExpandConstant('{app}\web.config');
  if IsDataBridgeUpgrade() and FileExists(ConfigPath) then
    { Only remove the unmodified win-x64 web.config published by v1.0.0. }
    Result := CompareText(GetSHA256OfFile(ConfigPath),
      '56845a3453d91012481d481b4084139f4039ecc458b8325a2e6a6d6810ebeb0e') = 0;
end;

function HasDotNetSharedFx10(const FrameworkName: String): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
  FindRec: TFindRec;
  RegPath, DirPath: String;
begin
  Result := False;
  RegPath := 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\' + FrameworkName;
  if RegGetValueNames(HKLM64, RegPath, Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if Pos('10.', Names[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
  DirPath := ExpandConstant('{commonpf64}\dotnet\shared\' + FrameworkName + '\10.*');
  if FindFirst(DirPath, FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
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

function HasRequiredRuntimes(): Boolean;
begin
  Result := HasDotNetSharedFx10('Microsoft.AspNetCore.App') and HasDotNetSharedFx10('Microsoft.NETCore.App');
end;

function HasAtasClassic(): Boolean;
begin
  Result := DirExists(ExpandConstant('{userappdata}\ATAS\Indicators'));
end;

function HasAtasX(): Boolean;
begin
  Result := DirExists(ExpandConstant('{userappdata}\ATAS X\Indicators'));
end;

procedure BackupFileIfPresent(const TargetFile, BackupDir: String);
var
  Stamp, Dest: String;
begin
  if FileExists(TargetFile) then
  begin
    ForceDirectories(BackupDir);
    Stamp := GetDateTimeString('yyyymmdd_hhnnss', #0, #0);
    Dest := AddBackslash(BackupDir) + ChangeFileExt(ExtractFileName(TargetFile), '') + '_' + Stamp + '.dll';
    CopyFile(TargetFile, Dest, False);
  end;
end;

procedure BackupClassicReader();
begin
  BackupFileIfPresent(
    ExpandConstant('{userappdata}\ATAS\Indicators\DataBridge.AtasReader.dll'),
    ExpandConstant('{userappdata}\ATAS\Indicators\Backup'));
end;

procedure BackupXReader();
begin
  BackupFileIfPresent(
    ExpandConstant('{userappdata}\ATAS X\Indicators\DataBridge.AtasReaderX.dll'),
    ExpandConstant('{userappdata}\ATAS X\Indicators\Backup'));
end;

function IsAtasRunning(): Boolean;
var
  WbemLocator, WMIService, Processes: Variant;
begin
  Result := False;
  try
    WbemLocator := CreateOleObject('WbemScripting.SWbemLocator');
    WMIService := WbemLocator.ConnectServer('', 'root\CIMV2');
    Processes := WMIService.ExecQuery(
      'SELECT Name FROM Win32_Process WHERE Name = "OFT.Platform.exe" OR Name = "OFT.PlatformX.exe" OR Name = "ATAS.exe" OR Name = "ATAS X.exe"');
    if Processes.Count > 0 then
      Result := True;
  except
    Result := False;
  end;
end;

procedure UpdatePrereqPageState();
var
  AspOk, NetOk: Boolean;
  Msg: String;
begin
  AspOk := HasDotNetSharedFx10('Microsoft.AspNetCore.App');
  NetOk := HasDotNetSharedFx10('Microsoft.NETCore.App');
  if AspOk and NetOk then
  begin
    Msg := 'All required Microsoft .NET 10 runtimes were detected.' + #13#10 +
           '  - Microsoft ASP.NET Core Runtime 10 (x64): Installed' + #13#10 +
           '  - Microsoft .NET Runtime 10 (x64): Installed' + #13#10 + #13#10 +
           'Click Next to continue.';
    if WizardForm.CurPageID = PrereqPage.ID then
      WizardForm.NextButton.Enabled := True;
  end
  else
  begin
    Msg := 'Missing required Microsoft runtime(s). DataBridge for ATAS does not bundle .NET so Microsoft keeps it updated.' + #13#10 + #13#10;
    if AspOk then
      Msg := Msg + '  - Microsoft ASP.NET Core Runtime 10 (x64): Installed' + #13#10
    else
      Msg := Msg + '  - Microsoft ASP.NET Core Runtime 10 (x64): NOT FOUND' + #13#10;
    if NetOk then
      Msg := Msg + '  - Microsoft .NET Runtime 10 (x64): Installed' + #13#10 + #13#10
    else
      Msg := Msg + '  - Microsoft .NET Runtime 10 (x64): NOT FOUND' + #13#10 + #13#10;
    Msg := Msg + 'Click "Download from Microsoft" below, install the "ASP.NET Core Runtime 10.0" Windows x64 installer (this includes the base .NET 10 runtime), then click "Re-check".' + #13#10 + #13#10 +
           'No .NET SDK, Python, or Node.js is required.';
    if WizardForm.CurPageID = PrereqPage.ID then
      WizardForm.NextButton.Enabled := False;
  end;
  PrereqStatusLabel.Caption := Msg;
end;

procedure OnDownloadClick(Sender: TObject);
var
  ErrorCode: Integer;
begin
  ShellExec('open', 'https://dotnet.microsoft.com/en-us/download/dotnet/10.0', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

procedure OnRecheckClick(Sender: TObject);
begin
  UpdatePrereqPageState();
end;

procedure InitializeWizard();
begin
  PrereqPage := CreateCustomPage(wpInfoBefore,
    'Required Microsoft .NET 10 Runtime',
    'Checking for Microsoft ASP.NET Core Runtime 10 (Windows x64).');

  PrereqStatusLabel := TNewStaticText.Create(PrereqPage);
  PrereqStatusLabel.Parent := PrereqPage.Surface;
  PrereqStatusLabel.Left := 0;
  PrereqStatusLabel.Top := 0;
  PrereqStatusLabel.Width := PrereqPage.SurfaceWidth;
  PrereqStatusLabel.Height := 160;
  PrereqStatusLabel.WordWrap := True;
  PrereqStatusLabel.AutoSize := False;

  DownloadBtn := TNewButton.Create(PrereqPage);
  DownloadBtn.Parent := PrereqPage.Surface;
  DownloadBtn.Left := 0;
  DownloadBtn.Top := 172;
  DownloadBtn.Width := 190;
  DownloadBtn.Caption := 'Download from Microsoft';
  DownloadBtn.OnClick := @OnDownloadClick;

  RecheckBtn := TNewButton.Create(PrereqPage);
  RecheckBtn.Parent := PrereqPage.Surface;
  RecheckBtn.Left := 204;
  RecheckBtn.Top := 172;
  RecheckBtn.Width := 110;
  RecheckBtn.Caption := 'Re-check';
  RecheckBtn.OnClick := @OnRecheckClick;

  UpdatePrereqPageState();
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if (PageID = PrereqPage.ID) and HasRequiredRuntimes() then
    Result := True;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = PrereqPage.ID then
    UpdatePrereqPageState();
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = PrereqPage.ID then
  begin
    UpdatePrereqPageState();
    if not HasRequiredRuntimes() then
    begin
      MsgBox('Please install Microsoft ASP.NET Core Runtime 10 (Windows x64) and click Re-check before continuing.', mbError, MB_OK);
      Result := False;
    end;
  end;
  if (CurPageID = wpReady) and IsAtasRunning() then
  begin
    if MsgBox('ATAS appears to be running. Please close ATAS Classic and ATAS X before installing or upgrading the reader DLL.' + #13#10 + #13#10 +
              'Click OK to continue anyway (if the DLL is locked, installation will fail), or Cancel to close ATAS first.',
              mbConfirmation, MB_OKCANCEL) <> IDOK then
      Result := False;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExistingHost: String;
  ResultCode: Integer;
begin
  Result := '';
  ExistingHost := ExpandConstant('{app}\DataBridge.Host.exe');
  if FileExists(ExistingHost) then
    Exec(ExistingHost, '--stop', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and (not HasAtasClassic()) and (not HasAtasX()) then
  begin
    MsgBox('No ATAS Classic or ATAS X Indicators folder was detected yet.' + #13#10 + #13#10 +
           'Copy the matching reader DLL from:' + #13#10 +
           ExpandConstant('{app}\readers\') + #13#10 +
           'into your ATAS Indicators folder once ATAS is installed.',
           mbInformation, MB_OK);
  end;
end;
