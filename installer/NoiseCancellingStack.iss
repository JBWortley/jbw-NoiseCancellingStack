; SPDX-License-Identifier: MIT
; The bootstrapper bundles exact, checksum-pinned upstream payloads prepared by scripts/build.ps1.
#ifndef AppVersion
  #define AppVersion "1.2.1"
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
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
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
ChangesEnvironment=no
ChangesAssociations=no

[Files]
Source: "..\artifacts\publish\{#ManagerExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\payload\rnnoise_mono.dll"; DestDir: "{app}\plugins"; Flags: ignoreversion
Source: "..\artifacts\payload\webrtc_apm_16k.dll"; DestDir: "{app}\plugins"; Flags: ignoreversion
; The echo canceller is a COM APO: setup registers it (DllRegisterServer) and uninstall unregisters it
; after the manager has restored every endpoint. The manager attaches it only on Windows 11.
Source: "..\artifacts\payload\ncs_aec_apo.dll"; DestDir: "{app}\apo"; Flags: ignoreversion regserver
; Tray icon: runs unelevated per user; it only writes the filtering switch the SYSTEM watcher applies.
Source: "..\artifacts\payload\{#TrayExe}"; DestDir: "{app}"; Flags: ignoreversion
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
    { Equalizer APO's own installer always opens its Device Selector, even when run silently. Its
      choices do not matter here: the manager attaches every microphone itself and never processes
      speakers, so say so before the window appears. }
    SuppressibleMsgBox(
      'Equalizer APO, the audio engine Noise Cancelling Stack uses, is installed next, and it opens ' +
      'its own "Device Selector" window.' + #13#10#13#10 +
      'You do not need to select anything there. Noise Cancelling Stack filters every microphone ' +
      'automatically afterwards. Leave your speakers and headphones unticked, then close the window ' +
      'with OK and answer its follow-up questions.',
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
  end;

  if Version <> RequiredApoVersion then
  begin
    Result := Format(
      'This installer requires Equalizer APO %s, but version %s is installed. ' +
      'It will not downgrade or overwrite a different audio-engine version.', [RequiredApoVersion, Version]);
  end;
end;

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
      'install --quiet',
      ExpandConstant('{app}'),
      SW_HIDE,
      ewWaitUntilTerminated,
      ResultCode) then
    begin
      MsgBox(
        'The microphone manager could not start. Use the Repair shortcut after setup and consult the local logs.',
        mbError,
        MB_OK);
    end
    else if (ResultCode <> 0) and (ResultCode <> 2) then
    begin
      MsgBox(
        Format('Microphone setup failed with exit code %d. Use the Repair shortcut and consult the local logs.', [ResultCode]),
        mbError,
        MB_OK);
    end
    else if ResultCode = 2 then
    begin
      MsgBox(
        'Noise cancellation was installed, but one or more endpoints were skipped safely. ' +
        'Open Logs and backups from the Start menu for details.',
        mbInformation,
        MB_OK);
    end;

    { The replacements are in place and the manager has restarted Windows Audio, so the old
      copies are normally unloaded now; any still loaded are removed by a later run. }
    for Index := 0 to GetArrayLength(MovedAside) - 1 do
      DeleteFile(MovedAside[Index]);
    SetArrayLength(MovedPayloads, 0);
    SetArrayLength(MovedAside, 0);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    if FileExists(ExpandConstant('{app}\{#ManagerExe}')) then
    begin
      if not Exec(
        ExpandConstant('{app}\{#ManagerExe}'),
        'uninstall --quiet',
        ExpandConstant('{app}'),
        SW_HIDE,
        ewWaitUntilTerminated,
        ResultCode) then
      begin
        MsgBox('Safe microphone rollback could not start. Uninstall has been cancelled.', mbError, MB_OK);
        Abort;
      end;

      if ResultCode = 1 then
      begin
        MsgBox('Safe microphone rollback failed. Uninstall has been cancelled; consult the local logs.', mbError, MB_OK);
        Abort;
      end;

      { 3: one of our own values could not be restored (for example access was denied). Keep the
        manager installed so the recovery journal and repair command remain usable. }
      if ResultCode = 3 then
      begin
        MsgBox(
          'A microphone setting could not be restored, so uninstall has been cancelled to keep the ' +
          'recovery tools available. Run "Repair all microphones" from the Start menu, then try again; ' +
          'details are under "Logs and backups".',
          mbError,
          MB_OK);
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
    end;
  end;
end;
