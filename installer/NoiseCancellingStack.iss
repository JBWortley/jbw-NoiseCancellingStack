; SPDX-License-Identifier: MIT
; The bootstrapper bundles exact, checksum-pinned upstream payloads prepared by scripts/build.ps1.
#ifndef AppVersion
  #define AppVersion "1.3.0"
#endif

#define AppName "Noise Cancelling Stack"
#define AppPublisher "JBWortley"
#define ManagerExe "NoiseCancellingStack.Manager.exe"
; Must match MaintenanceTask.WatcherTaskName in the manager.
#define WatcherTaskName "Noise Cancelling Stack\Keep microphones filtered"
#define TrayExe "NoiseCancellingStack.Tray.exe"

[Setup]
AppId={{7865CDB5-5F43-487D-8F4F-59FF62720A66}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription=Offline system-wide microphone noise suppression installer
DefaultDirName={autopf}\NoiseCancellingStack
DisableDirPage=yes
UsePreviousAppDir=no
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
; x64 Windows only. Windows on Arm can run x64 setup under emulation, but its Arm64 audio engine can
; never load the x64 Equalizer APO, plug-ins, or echo canceller.
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.10240
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
OutputDir=..\dist
OutputBaseFilename=NoiseCancellingStack-Setup-{#AppVersion}
LicenseFile=..\LICENSE
UninstallDisplayIcon={app}\{#ManagerExe}
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
; Two setups (or setup and uninstall) running at once would race on the same endpoints and files.
SetupMutex=NoiseCancellingStackSetup,Global\NoiseCancellingStackSetup
ChangesEnvironment=no
ChangesAssociations=no

[Files]
; uninsrestartdelete: a file still loaded at uninstall (by Windows Audio or a session) is removed at
; the next restart instead of being left behind.
Source: "..\artifacts\publish\{#ManagerExe}"; DestDir: "{app}"; Flags: ignoreversion uninsrestartdelete
Source: "..\artifacts\payload\rnnoise_mono.dll"; DestDir: "{app}\plugins"; Flags: ignoreversion uninsrestartdelete
Source: "..\artifacts\payload\webrtc_apm_16k.dll"; DestDir: "{app}\plugins"; Flags: ignoreversion uninsrestartdelete
; The echo canceller is a COM APO: setup registers it (DllRegisterServer) and uninstall unregisters it
; after the manager has restored every endpoint. The manager attaches it only on Windows 11.
Source: "..\artifacts\payload\ncs_aec_apo.dll"; DestDir: "{app}\apo"; Flags: ignoreversion regserver uninsrestartdelete
; Tray icon: runs unelevated per user; it only writes the filtering switch the SYSTEM watcher applies.
Source: "..\artifacts\payload\{#TrayExe}"; DestDir: "{app}"; Flags: ignoreversion uninsrestartdelete
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSING.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\licenses\EqualizerAPO-LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\artifacts\licenses\RNNoisePlugin-LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\artifacts\licenses\FST-LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\artifacts\licenses\WebRTCAudioProcessing-COPYING.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\artifacts\licenses\WebRTC-LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\artifacts\licenses\WebRTC-PATENTS.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\artifacts\licenses\WebRTC-Ooura-LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\artifacts\licenses\WebRTC-FFT-LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\artifacts\licenses\WebRTC-PFFFT-LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\artifacts\licenses\WebRTC-RNNoise-COPYING.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\artifacts\licenses\Abseil-LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\vendor\cache\EqualizerAPO-x64-1.4.2.exe"; Flags: dontcopy

[Icons]
Name: "{group}\Noise Cancelling Stack tray icon"; Filename: "{app}\{#TrayExe}"; WorkingDir: "{app}"
Name: "{group}\Repair all microphones"; Filename: "{app}\{#ManagerExe}"; Parameters: "repair"; WorkingDir: "{app}"
Name: "{group}\Microphone status"; Filename: "{app}\{#ManagerExe}"; Parameters: "status"; WorkingDir: "{app}"
Name: "{group}\Logs and backups"; Filename: "{commonappdata}\NoiseCancellingStack"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"

[Registry]
; Created by the tray icon itself ("Start with Windows"); removed for the installing user on uninstall.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "{#AppName}"; Flags: uninsdeletevalue dontcreatekey

[Run]
; Starts the icon for the signed-in user (not an elevated administrator account) and turns on
; "Start with Windows" unless that user turned it off before.
Filename: "{app}\{#TrayExe}"; Parameters: "--install"; Flags: nowait runasoriginaluser

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#TrayExe}"; Flags: runhidden; RunOnceId: "StopTrayIcon"

[UninstallDelete]
Type: files; Name: "{app}\*.replaced-*"
Type: files; Name: "{app}\apo\*.replaced-*"
Type: files; Name: "{app}\plugins\*.replaced-*"

[Code]
const
  RequiredApoVersion = '1.4.2';
  ApoInstallerName = 'EqualizerAPO-x64-1.4.2.exe';

var
  { Payloads moved aside this run and where they went, for cleanup or restore. }
  MovedPayloads: TArrayOfString;
  MovedAside: TArrayOfString;

{ The audio engine (audiodg) keeps every loaded payload DLL mapped, and a mapped file cannot be
  overwritten, but it can be renamed. Each existing payload is therefore moved aside just before
  files are copied; audiodg keeps running on the old image until the manager restarts Windows
  Audio, so an upgrade never fails on a file in use and adds no extra interruption. }
procedure MovePayloadAside(const Path: String);
var
  Aside: String;
  Count: Integer;
begin
  if not FileExists(Path) then
    exit;
  Aside := Path + '.replaced-' + GetDateTimeString('yyyymmddhhnnss', #0, #0);
  if RenameFile(Path, Aside) then
  begin
    Count := GetArrayLength(MovedPayloads);
    SetArrayLength(MovedPayloads, Count + 1);
    SetArrayLength(MovedAside, Count + 1);
    MovedPayloads[Count] := Path;
    MovedAside[Count] := Aside;
    Log('Moved existing payload aside: ' + Aside);
  end;
end;

{ Deletes copies left by earlier upgrades; one still loaded stays until a later run. }
procedure DeleteReplacedPayloads(const Directory: String);
var
  FindRec: TFindRec;
begin
  if FindFirst(Directory + '\*.replaced-*', FindRec) then
  begin
    try
      repeat
        DeleteFile(Directory + '\' + FindRec.Name);
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

procedure DeinitializeSetup();
var
  Index: Integer;
begin
  { If setup stopped before a replacement was copied, put the original back so no microphone is
    left pointing at a missing echo canceller or plug-in. }
  for Index := 0 to GetArrayLength(MovedPayloads) - 1 do
  begin
    if (not FileExists(MovedPayloads[Index])) and FileExists(MovedAside[Index]) then
    begin
      if RenameFile(MovedAside[Index], MovedPayloads[Index]) then
        Log('Restored payload after incomplete setup: ' + MovedPayloads[Index]);
    end;
  end;
end;

function InstalledApoVersion(): String;
begin
  if not RegQueryStringValue(
    HKLM64,
    'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\EqualizerAPO',
    'DisplayVersion',
    Result) then
  begin
    Result := '';
  end;
end;

{ The bundled 1.4.2 or a later 1.4 release (an update the user accepted). Must match
  EndpointPlanner.IsCompatibleEqualizerApoVersion in the manager. }
function IsCompatibleApoVersion(const Version: String): Boolean;
var
  Rest: String;
begin
  Result := False;
  if Copy(Version, 1, 4) <> '1.4.' then
    exit;
  Rest := Copy(Version, 5, Length(Version));
  if Pos('.', Rest) > 0 then
    Rest := Copy(Rest, 1, Pos('.', Rest) - 1);
  Result := StrToIntDef(Rest, -1) >= 2;
end;

{ Equalizer APO's installer turns on its automatic update check by default. An update the user
  accepts later is handled (1.4.x), but staff should not be prompted to change the audio engine
  under the stack, so the check is turned off for an Equalizer APO that this setup installed.
  This is the same command Equalizer APO's installer runs when its update option is unticked. }
procedure DisableEqualizerApoUpdateCheck();
var
  InstallPath: String;
  ResultCode: Integer;
begin
  if not RegQueryStringValue(HKLM64, 'SOFTWARE\EqualizerAPO', 'InstallPath', InstallPath) then
    InstallPath := ExpandConstant('{commonpf64}\EqualizerAPO');
  if FileExists(InstallPath + '\UpdateChecker.exe') then
  begin
    if Exec(InstallPath + '\UpdateChecker.exe', '-u', InstallPath, SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      Log(Format('Turned off Equalizer APO''s update check (exit code %d).', [ResultCode]))
    else
      Log('Could not run Equalizer APO''s UpdateChecker to turn off its update check.');
  end;
end;

function GetCurrentProcessId(): Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
function ProcessIdToSessionId(ProcessId: Cardinal; var SessionId: Cardinal): Integer;
  external 'ProcessIdToSessionId@kernel32.dll stdcall';

{ Session 0 hosts services and SYSTEM deployments (Intune, SCCM, PsExec -s); no user can see a
  window there. }
function RunsInServiceSession(): Boolean;
var
  SessionId: Cardinal;
begin
  Result := (ProcessIdToSessionId(GetCurrentProcessId(), SessionId) <> 0) and (SessionId = 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Version: String;
  ResultCode: Integer;
begin
  Result := '';
  Version := InstalledApoVersion();

  { Install the pinned engine only when absent. A different version is left untouched because
    silently replacing an existing system-wide audio engine is not a safe compatibility policy. }
  if Version = '' then
  begin
    { Equalizer APO's installer needs a signed-in user: its Device Selector closes at once in
      session 0, and its UpdateChecker -i cannot schedule its sign-in task for SYSTEM and then
      waits forever on an error box nobody can see (verified in Windows Sandbox). Refuse before
      changing anything instead of hanging an unattended deployment. With Equalizer APO already
      installed, setup never runs its installer and works in session 0. }
    if RunsInServiceSession() then
    begin
      Result := 'Equalizer APO is not installed, and its installer needs a signed-in user (it opens windows that ' +
        'nobody can answer in a SYSTEM or service deployment). Run this setup while signed in, or install ' +
        'Equalizer APO ' + RequiredApoVersion + ' first. Nothing was changed.';
      Log(Result);
      exit;
    end;
    { Equalizer APO's own installer always opens its Device Selector, even when run silently. Its
      choices do not matter here: the manager attaches the microphones chosen on setup's page itself
      and never processes speakers, so say so before the window appears. Its OK button stays disabled until a tick
      changes (DeviceSelector::updateButtons), so on a fresh machine Cancel is the way out; in /i
      mode Cancel still runs its device test and info box and lets its installer finish. Telling
      people to press OK made them tick devices just to enable it. }
    SuppressibleMsgBox(
      'Equalizer APO, the audio engine Noise Cancelling Stack uses, is installed next, and it opens ' +
      'its own "Device Selector" window.' + #13#10#13#10 +
      'Do not tick anything there. Click Cancel. Its OK button stays greyed out until something is ' +
      'ticked, and that is expected. Then click OK in the two small windows that follow.' + #13#10#13#10 +
      'Noise Cancelling Stack filters the microphones you chose on its Microphones page afterwards. ' +
      'Leave your speakers and headphones unticked.',
      mbInformation,
      MB_OK,
      IDOK);
    WizardForm.StatusLabel.Caption := 'Installing the pinned Equalizer APO audio engine...';
    ExtractTemporaryFile(ApoInstallerName);
    if not Exec(
      ExpandConstant('{tmp}\') + ApoInstallerName,
      '/S',
      '',
      SW_HIDE,
      ewWaitUntilTerminated,
      ResultCode) then
    begin
      Result := 'Equalizer APO could not be started. No microphone changes were made.';
      exit;
    end;

    if ResultCode <> 0 then
    begin
      Result := Format('Equalizer APO setup failed with exit code %d. No microphone changes were made.', [ResultCode]);
      exit;
    end;
    Version := InstalledApoVersion();
    DisableEqualizerApoUpdateCheck();
  end;

  if not IsCompatibleApoVersion(Version) then
  begin
    Result := Format(
      'This installer requires Equalizer APO %s or a later 1.4 release, but version %s is installed. ' +
      'It will not downgrade or overwrite a different audio-engine version.', [RequiredApoVersion, Version]);
  end;
end;

{ ===== BEGIN microphone page =====
  Lets the user choose which microphones are filtered. The choice is handed to the manager as
  --exclude-microphones=<unticked endpoint IDs>, which records it where the tray icon's Microphones
  menu reads and edits it (UserControl\ExcludedMicrophones). Unticked microphones keep exactly their
  own settings. A silent setup keeps the recorded choice unless /EXCLUDEMICROPHONES= is given. }
const
  { Must match ProductConstants in the manager. }
  MicCaptureRoot = 'SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture';
  MicConnectionNameProperty = '{a45c254e-df1c-4efd-8020-67d146a850e0},2';
  MicDeviceNameProperty = '{b3f8fa53-0004-438e-9003-51a46e139bfc},6';
  MicUserControlKey = 'SOFTWARE\NoiseCancellingStack\UserControl';
  MicSettingsKey = 'SOFTWARE\NoiseCancellingStack';
  MicExcludedValue = 'ExcludedMicrophones';
  MicAppliedExcludedValue = 'AppliedExcludedMicrophones';
  MicNoParameter = '?';

var
  MicrophonePage: TInputOptionWizardPage;
  { Endpoint IDs (lower case) of the page's rows, in order. }
  MicrophoneIds: TArrayOfString;
  { ';'-wrapped, lower-case list of the recorded choice, for Pos matching. }
  RecordedUnfiltered: String;

{ Must match EndpointPlanner.IsOtherNoiseRemovalMicrophone: the manager leaves these alone. }
function IsOtherNoiseRemovalMicrophone(const Text: String): Boolean;
var
  Lower: String;
begin
  Lower := Lowercase(Text);
  Result := (Pos('nvidia broadcast', Lower) > 0) or (Pos('rtx voice', Lower) > 0) or (Pos('krisp', Lower) > 0);
end;

{ The recorded choice, or what the last run applied if no choice was recorded yet. }
function ReadRecordedUnfiltered(): String;
var
  Value: String;
begin
  if not RegQueryMultiStringValue(HKLM64, MicUserControlKey, MicExcludedValue, Value) then
    if not RegQueryMultiStringValue(HKLM64, MicSettingsKey, MicAppliedExcludedValue, Value) then
      Value := '';
  StringChangeEx(Value, #0, ';', True);
  Result := ';' + Lowercase(Value) + ';';
end;

function IsRecordedUnfiltered(const Id: String): Boolean;
begin
  Result := Pos(';' + Lowercase(Id) + ';', RecordedUnfiltered) > 0;
end;

procedure CreateMicrophonePage();
var
  Endpoints: TArrayOfString;
  Index, Row: Integer;
  State: Cardinal;
  Connection, Device, Name: String;
begin
  RecordedUnfiltered := ReadRecordedUnfiltered();
  MicrophonePage := CreateInputOptionPage(wpLicense,
    'Microphones',
    'Choose which microphones Noise Cancelling Stack filters.',
    'Ticked microphones get noise suppression (and echo cancellation where supported). Unticked ' +
    'ones keep exactly their own Windows settings. You can change this at any time from the ' +
    'Microphones menu of the Noise Cancelling Stack tray icon. Microphones you connect later are ' +
    'filtered automatically after the next restart.',
    False, False);
  SetArrayLength(MicrophoneIds, 0);
  if not RegGetSubkeyNames(HKLM64, MicCaptureRoot, Endpoints) then
    exit;
  for Index := 0 to GetArrayLength(Endpoints) - 1 do
  begin
    { Only connected, enabled microphones (DEVICE_STATE_ACTIVE). A recorded choice for others is kept. }
    if not RegQueryDWordValue(HKLM64, MicCaptureRoot + '\' + Endpoints[Index], 'DeviceState', State) or
      ((State and $F) <> 1) then
      continue;
    if not RegQueryStringValue(HKLM64, MicCaptureRoot + '\' + Endpoints[Index] + '\Properties', MicConnectionNameProperty, Connection) then
      Connection := 'Microphone';
    if not RegQueryStringValue(HKLM64, MicCaptureRoot + '\' + Endpoints[Index] + '\Properties', MicDeviceNameProperty, Device) then
      Device := '';
    { The manager labels the microphones it filters; the tick says that here. }
    StringChangeEx(Connection, ' FILTERED', '', True);
    if IsOtherNoiseRemovalMicrophone(Connection + ' ' + Device) then
      continue;
    Name := Connection;
    if Device <> '' then
      Name := Name + ' (' + Device + ')';
    Row := MicrophonePage.Add(Name);
    SetArrayLength(MicrophoneIds, Row + 1);
    MicrophoneIds[Row] := Lowercase(Endpoints[Index]);
    MicrophonePage.Values[Row] := not IsRecordedUnfiltered(Endpoints[Index]);
  end;
  Log(Format('Microphone page lists %d microphone(s).', [GetArrayLength(MicrophoneIds)]));
end;

{ The manager's microphone argument: empty keeps the recorded choice. }
function MicrophoneArgument(): String;
var
  Parameter, List, Recorded, Id: String;
  Index: Integer;
  Shown: Boolean;
begin
  Result := '';
  Parameter := ExpandConstant('{param:EXCLUDEMICROPHONES|' + MicNoParameter + '}');
  if Parameter <> MicNoParameter then
  begin
    { For deployments and tests; the manager accepts only braced GUIDs from it. }
    StringChangeEx(Parameter, ' ', '', True);
    StringChangeEx(Parameter, '"', '', True);
    Result := '--exclude-microphones=' + Parameter;
    Log('Microphones to leave unfiltered, from /EXCLUDEMICROPHONES: ' + Parameter);
    exit;
  end;
  if WizardSilent() or (GetArrayLength(MicrophoneIds) = 0) then
    exit;

  List := '';
  for Index := 0 to GetArrayLength(MicrophoneIds) - 1 do
    if not MicrophonePage.Values[Index] then
      List := List + MicrophoneIds[Index] + ';';
  { Keep the choice for microphones not on the page (unplugged or disabled right now). }
  Recorded := Copy(RecordedUnfiltered, 2, Length(RecordedUnfiltered));
  while Pos(';', Recorded) > 0 do
  begin
    Id := Copy(Recorded, 1, Pos(';', Recorded) - 1);
    Delete(Recorded, 1, Pos(';', Recorded));
    if Id = '' then
      continue;
    Shown := False;
    for Index := 0 to GetArrayLength(MicrophoneIds) - 1 do
      if MicrophoneIds[Index] = Id then
        Shown := True;
    if not Shown then
      List := List + Id + ';';
  end;
  Result := '--exclude-microphones=' + List;
  Log('Microphones to leave unfiltered, from the microphone page: ' + List);
end;

procedure InitializeWizard();
begin
  CreateMicrophonePage();
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (MicrophonePage <> nil) and (PageID = MicrophonePage.ID) and (GetArrayLength(MicrophoneIds) = 0);
end;
{ ===== END microphone page ===== }

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  Index: Integer;
begin
  if CurStep = ssInstall then
  begin
    { The watcher runs the installed manager for the whole session; end it so the executable can
      be replaced (the manager's install step starts the new one). Absent on a first install. }
    Exec(ExpandConstant('{sys}\schtasks.exe'), '/End /TN "{#WatcherTaskName}"', '', SW_HIDE,
      ewWaitUntilTerminated, ResultCode);
    { Close running tray icons (every session) so the new one starts; [Run] launches it again. }
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#TrayExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    DeleteReplacedPayloads(ExpandConstant('{app}'));
    DeleteReplacedPayloads(ExpandConstant('{app}\apo'));
    DeleteReplacedPayloads(ExpandConstant('{app}\plugins'));
    MovePayloadAside(ExpandConstant('{app}\{#ManagerExe}'));
    MovePayloadAside(ExpandConstant('{app}\{#TrayExe}'));
    MovePayloadAside(ExpandConstant('{app}\apo\ncs_aec_apo.dll'));
    MovePayloadAside(ExpandConstant('{app}\plugins\rnnoise_mono.dll'));
    MovePayloadAside(ExpandConstant('{app}\plugins\webrtc_apm_16k.dll'));
  end;

  if CurStep = ssPostInstall then
  begin
    WizardForm.StatusLabel.Caption := 'Registering capture endpoints and installing noise suppression...';
    if not Exec(
      ExpandConstant('{app}\{#ManagerExe}'),
      Trim('install --quiet ' + MicrophoneArgument()),
      ExpandConstant('{app}'),
      SW_HIDE,
      ewWaitUntilTerminated,
      ResultCode) then
    begin
      Log('The microphone manager could not start.');
      SuppressibleMsgBox(
        'The microphone manager could not start. Use the Repair shortcut after setup and consult the local logs.',
        mbError,
        MB_OK,
        IDOK);
    end
    else
    begin
      { Logged so an unattended deployment's /LOG shows the outcome; the boxes are suppressible so
        /SUPPRESSMSGBOXES never leaves a silent install waiting on a dialog. }
      Log(Format('Microphone manager install finished with exit code %d.', [ResultCode]));
      if (ResultCode <> 0) and (ResultCode <> 2) then
        SuppressibleMsgBox(
          Format('Microphone setup failed with exit code %d. Use the Repair shortcut and consult the local logs.', [ResultCode]),
          mbError,
          MB_OK,
          IDOK)
      else if ResultCode = 2 then
        SuppressibleMsgBox(
          'Noise cancellation was installed, but one or more endpoints were skipped safely. ' +
          'Open Logs and backups from the Start menu for details.',
          mbInformation,
          MB_OK,
          IDOK);
    end;

    { The replacements are in place and the manager has restarted Windows Audio, so the old
      copies are normally unloaded now; any still loaded are removed by a later run. }
    for Index := 0 to GetArrayLength(MovedAside) - 1 do
      DeleteFile(MovedAside[Index]);
    SetArrayLength(MovedPayloads, 0);
    SetArrayLength(MovedAside, 0);
  end;
end;

{ Last line of defence before the echo canceller is unregistered and deleted: no microphone may
  keep naming its class (CLSID below, ProductConstants.EchoCancellerClsid in the manager). The
  manager does this too; this also covers a missing or failed manager. Only our own CLSID, and the
  default-mode list beside it, are removed. }
procedure RemoveEchoCancellerReferences();
var
  Endpoints: TArrayOfString;
  Index: Integer;
  FxPath, Mfx, Modes: String;
begin
  if not RegGetSubkeyNames(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture', Endpoints) then
    exit;
  for Index := 0 to GetArrayLength(Endpoints) - 1 do
  begin
    FxPath := 'SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\' + Endpoints[Index] + '\FxProperties';
    if RegQueryStringValue(HKLM64, FxPath, '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},6', Mfx) and
      (CompareText(Mfx, '{6F0DE50F-5FE3-47EA-BA01-D9AAB0788EF7}') = 0) then
    begin
      RegDeleteValue(HKLM64, FxPath, '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},6');
      if RegQueryMultiStringValue(HKLM64, FxPath, '{d3993a3f-99c2-4402-b5ec-a92a0367664b},6', Modes) and
        (CompareText(Trim(Modes), '{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}') = 0) then
        RegDeleteValue(HKLM64, FxPath, '{d3993a3f-99c2-4402-b5ec-a92a0367664b},6');
      Log('Removed a leftover echo canceller reference from capture endpoint ' + Endpoints[Index]);
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    if not FileExists(ExpandConstant('{app}\{#ManagerExe}')) then
      RemoveEchoCancellerReferences()
    else
    begin
      if not Exec(
        ExpandConstant('{app}\{#ManagerExe}'),
        'uninstall --quiet',
        ExpandConstant('{app}'),
        SW_HIDE,
        ewWaitUntilTerminated,
        ResultCode) then
      begin
        Log('Safe microphone rollback could not start; uninstall cancelled.');
        SuppressibleMsgBox('Safe microphone rollback could not start. Uninstall has been cancelled.', mbError, MB_OK, IDOK);
        Abort;
      end;
      Log(Format('Microphone manager uninstall finished with exit code %d.', [ResultCode]));

      { 1, or any code the manager never returns (a crash): nothing proves the rollback finished,
        so keep the manager and its journal for repair instead of deleting them. }
      if (ResultCode <> 0) and (ResultCode <> 2) and (ResultCode <> 3) then
      begin
        SuppressibleMsgBox(
          Format('Safe microphone rollback failed (exit code %d). Uninstall has been cancelled; consult the local logs.', [ResultCode]),
          mbError,
          MB_OK,
          IDOK);
        Abort;
      end;

      { 3: one of our own values could not be restored (for example access was denied). Keep the
        manager installed so the recovery journal and repair command remain usable. }
      if ResultCode = 3 then
      begin
        SuppressibleMsgBox(
          'A microphone setting could not be restored, so uninstall has been cancelled to keep the ' +
          'recovery tools available. Run "Repair all microphones" from the Start menu, then try again; ' +
          'details are under "Logs and backups".',
          mbError,
          MB_OK,
          IDOK);
        Abort;
      end;

      { 2: everything of ours was removed, but settings another program changed after installation
        (typically Equalizer APO's Device Selector) were left as they are. Finish the uninstall. }
      if ResultCode = 2 then
      begin
        SuppressibleMsgBox(
          'Noise Cancelling Stack is being removed. Some microphone settings that another program ' +
          'changed after installation (such as Equalizer APO''s Device Selector) were left as they are. ' +
          'Details are in C:\ProgramData\NoiseCancellingStack\logs.',
          mbInformation,
          MB_OK,
          IDOK);
      end;

      { The manager already did this; repeat it in case its sweep could not run. }
      RemoveEchoCancellerReferences();
    end;
  end;
end;

{ ===== BEGIN NVIDIA Broadcast coexistence warning =====
  NVIDIA Broadcast adds its own virtual microphone and speakers and runs its own noise and echo
  removal on them. The manager leaves that virtual microphone alone but filters the physical
  microphone feeding it, so running both can process speech more than once. This block only reads the
  registry and the file system: it warns before installation when setup is interactive, only
  logs when setup is silent, and changes nothing either way. }
const
  NvidiaBroadcastName = 'NVIDIA Broadcast';
  UninstallKeysRoot = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall';
  { Must match ProductConstants.CaptureRoot and ProductConstants.DeviceName in the manager. The
    device name is the part in parentheses of an endpoint name such as Microphone (NVIDIA Broadcast). }
  CaptureEndpointsRoot = 'SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture';
  EndpointDeviceNameProperty = '{b3f8fa53-0004-438e-9003-51a46e139bfc},6';

function NamesNvidiaBroadcast(const Text: String): Boolean;
begin
  Result := Pos(Lowercase(NvidiaBroadcastName), Lowercase(Text)) > 0;
end;

procedure AddNvidiaBroadcastEvidence(var Evidence: String; const Item: String);
begin
  if Evidence <> '' then
    Evidence := Evidence + '; ';
  Evidence := Evidence + Item;
end;

{ Uninstall entries in one registry view whose display name names NVIDIA Broadcast. NVIDIA's
  installer registers it as a subkey ending in _NVIDIABroadcast, so the key name is not relied on. }
procedure FindNvidiaBroadcastUninstallEntries(const RootKey: Integer; const View: String; var Evidence: String);
var
  Names: TArrayOfString;
  Index: Integer;
  DisplayName: String;
begin
  if not RegGetSubkeyNames(RootKey, UninstallKeysRoot, Names) then
    exit;
  for Index := 0 to GetArrayLength(Names) - 1 do
  begin
    if RegQueryStringValue(RootKey, UninstallKeysRoot + '\' + Names[Index], 'DisplayName', DisplayName) and
      NamesNvidiaBroadcast(DisplayName) then
      AddNvidiaBroadcastEvidence(Evidence, 'uninstall entry ' + Names[Index] + ' (' + DisplayName + ', ' + View + ')');
  end;
end;

{ The program in its default folder. Version 2 runs NVIDIA Broadcast.exe and version 1 ran
  NVIDIA Broadcast UI.exe. A folder left behind by an uninstall does not count on its own. }
procedure FindNvidiaBroadcastProgram(var Evidence: String);
var
  Directory: String;
begin
  Directory := ExpandConstant('{commonpf64}\NVIDIA Corporation\NVIDIA Broadcast');
  if FileExists(Directory + '\NVIDIA Broadcast.exe') or FileExists(Directory + '\NVIDIA Broadcast UI.exe') then
    AddNvidiaBroadcastEvidence(Evidence, 'program in ' + Directory);
end;

{ Broadcast's virtual microphone. Windows keeps entries for removed devices, so only an active
  or disabled endpoint (DeviceState 1 or 2) counts. }
procedure FindNvidiaBroadcastMicrophone(var Evidence: String);
var
  Endpoints: TArrayOfString;
  Index: Integer;
  State: Cardinal;
  DeviceName: String;
begin
  if not RegGetSubkeyNames(HKLM64, CaptureEndpointsRoot, Endpoints) then
    exit;
  for Index := 0 to GetArrayLength(Endpoints) - 1 do
  begin
    if RegQueryDWordValue(HKLM64, CaptureEndpointsRoot + '\' + Endpoints[Index], 'DeviceState', State) and
      ((State and 3) <> 0) and
      RegQueryStringValue(HKLM64, CaptureEndpointsRoot + '\' + Endpoints[Index] + '\Properties',
        EndpointDeviceNameProperty, DeviceName) and
      NamesNvidiaBroadcast(DeviceName) then
      AddNvidiaBroadcastEvidence(Evidence, 'virtual microphone ' + Endpoints[Index]);
  end;
end;

{ Empty when NVIDIA Broadcast is not found; otherwise what was found, for the setup log. }
function NvidiaBroadcastEvidence(): String;
var
  Evidence: String;
begin
  Evidence := '';
  FindNvidiaBroadcastUninstallEntries(HKLM64, '64-bit view', Evidence);
  FindNvidiaBroadcastUninstallEntries(HKLM32, '32-bit view', Evidence);
  FindNvidiaBroadcastProgram(Evidence);
  FindNvidiaBroadcastMicrophone(Evidence);
  Result := Evidence;
end;

function NvidiaBroadcastWarningText(): String;
begin
  Result :=
    'NVIDIA Broadcast is installed on this PC.' + #13#10#13#10 +
    'Noise Cancelling Stack filters your physical microphones, including the one NVIDIA Broadcast ' +
    'listens to. Running both can process your voice more than once, which can make speech ' +
    'sound metallic or underwater, cut off quiet syllables, and add delay.' + #13#10#13#10 +
    'Use one or the other. To keep both, turn off "Filter microphones" in the Noise Cancelling ' +
    'Stack tray icon while you use NVIDIA Broadcast.' + #13#10#13#10 +
    'Continue with setup?';
end;

{ Returns False only when the user chooses not to continue. A silent setup is never blocked. }
function ConfirmNvidiaBroadcastCoexistence(): Boolean;
var
  Evidence: String;
begin
  Result := True;
  Evidence := NvidiaBroadcastEvidence();
  if Evidence = '' then
  begin
    Log('NVIDIA Broadcast not detected.');
    exit;
  end;

  Log('NVIDIA Broadcast detected (' + Evidence + '). Running both can process speech more than once.');
  if WizardSilent() then
  begin
    Log('Silent setup: continuing without showing the NVIDIA Broadcast warning.');
    exit;
  end;

  { mbError shows the warning icon; mbCriticalError would show the error icon. }
  if MsgBox(NvidiaBroadcastWarningText(), mbError, MB_YESNO) = IDNO then
  begin
    Log('Setup cancelled by the user at the NVIDIA Broadcast warning.');
    Result := False;
  end
  else
    Log('User chose to continue setup after the NVIDIA Broadcast warning.');
end;

function InitializeSetup(): Boolean;
begin
  Result := ConfirmNvidiaBroadcastCoexistence();
end;
{ ===== END NVIDIA Broadcast coexistence warning ===== }
