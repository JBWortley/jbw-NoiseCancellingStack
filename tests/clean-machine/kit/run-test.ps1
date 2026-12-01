# SPDX-License-Identifier: MIT
# Clean-machine lifecycle test of Noise Cancelling Stack. Runs INSIDE Windows Sandbox (a disposable
# VM) as SYSTEM, started by the host's run-sandbox-test.ps1 through `wsb exec`. Nothing here touches
# the host. VB-CABLE gives the sandbox one virtual microphone and one virtual speaker.
#
# Phases (what staff actually do, with the emphasis on uninstalling and reinstalling safely):
#   1 coworker path: fresh install, Equalizer APO's Device Selector ticks the mic AND the speaker
#   2 repair twice
#   3 uninstall
#   4 reinstall (Equalizer APO already present, so no Device Selector)
#   5 Device Selector afterwards: untick mic and speaker, then repair
#   6 uninstall            -> the endpoints must be back to the clean baseline
#   7 reinstall            -> the released mic is attached by the manager itself
#   8 uninstall            -> the endpoints must be exactly as before phase 7
# Choosing microphones (1.3.0):
#   9 install with the mic unticked (setup's /EXCLUDEMICROPHONES, the page's code path) -> untouched
#  10 tick it in the tray icon (its own --toggle-microphone code) -> the watcher filters it
#  11 untick it in the tray icon -> the watcher gives it back exactly its own settings
#  12 tick it in the Device Selector -> repair filters it and the tray shows it ticked; untick it in
#     the tray -> Equalizer APO stays (the Device Selector's), noise suppression skips it by GUID
#  13 uninstall; Device Selector unticks everything -> the endpoints must match the clean baseline
#  14 Equalizer APO's own Benchmark proves the per-device condition parses and works in 1.4.2
# Upgrade from a stuck 1.2.0 (when kit\NoiseCancellingStack-Setup-1.2.0.exe is present):
#  15 install 1.2.0; another program changes a mic value; 1.2.0's uninstall stops ("Safe rollback
#     is incomplete") -> install this version over it -> filtered; uninstall -> back as before 15
# Every phase writes a registry export and a dump to C:\out, and PASS/FAIL lines to report.txt.
$ErrorActionPreference = 'Continue'
$out = 'C:\out'
$kit = 'C:\kit'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$report = Join-Path $out 'report.txt'
$script:failures = New-Object System.Collections.Generic.List[string]
$script:step = 0
$script:phase = 0

$script:passed = 0
$script:lostLines = 0
$script:transcript = New-Object System.Collections.Generic.List[string]
# The host reads report.txt while this writes it through the mapped folder; a write that collides
# with a read fails. Retry, count anything still lost, and decide the RESULT from memory.
function Write-Report([string]$path, [string]$text) {
  for ($i = 0; $i -lt 200; $i++) { try { [System.IO.File]::AppendAllText($path, $text); return $true } catch { Start-Sleep -Milliseconds 50 } }
  $false
}
function Say([string]$text) {
  $line = "[{0:HH:mm:ss}] {1}" -f (Get-Date), $text
  $script:transcript.Add($line)
  if (-not (Write-Report $report ($line + "`r`n"))) { $script:lostLines++ }
  Write-Host $line
}
function Check([bool]$ok, [string]$what) {
  if ($ok) { $script:passed++; Say "  PASS  $what" } else { Say "  FAIL  phase $($script:phase): $what"; $script:failures.Add("phase $($script:phase): $what") }
}

$mm = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio'
$Sfx = '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5'
$Mfx = '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},6'
$Efx = '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7'
$MfxModes = '{d3993a3f-99c2-4402-b5ec-a92a0367664b},6'
$ConnName = '{a45c254e-df1c-4efd-8020-67d146a850e0},2'
$DevName = '{b3f8fa53-0004-438e-9003-51a46e139bfc},6'
$Raw = '{8943b373-388c-4395-b557-bc6dbaffafdb},2'
$EqApoPreMix = '{EACD2258-FCAC-4FF4-B36D-419E924A6D79}'
$EqApoPostMix = '{EC1CC9CE-FAED-4822-828A-82A81A6F018F}'
$EchoCanceller = '{6F0DE50F-5FE3-47EA-BA01-D9AAB0788EF7}'
$slotNames = @{ $Sfx = 'SFX'; $Mfx = 'MFX'; $Efx = 'EFX'; '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},1' = 'LFX'; '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},2' = 'GFX'; $MfxModes = 'MFXmodes' }
$eqConfig = 'C:\Program Files\EqualizerAPO\config\config.txt'
$appDir = 'C:\Program Files\NoiseCancellingStack'
$statePath = 'C:\ProgramData\NoiseCancellingStack\state.json'

function Find-Endpoint([string]$flow) {
  Get-ChildItem "$mm\$flow" -ErrorAction SilentlyContinue | Where-Object { (Get-ItemProperty $_.PSPath).DeviceState -eq 1 } | ForEach-Object {
    $p = Get-Item "$($_.PSPath)\Properties" -ErrorAction SilentlyContinue
    $name = "$($p.GetValue($ConnName)) ($($p.GetValue($DevName)))"
    if ($name -match 'CABLE') { [pscustomobject]@{ Id = $_.PSChildName; Path = $_.PSPath; Flow = $flow } }
  } | Select-Object -First 1
}
function Get-Value($ep, [string]$sub, [string]$name) { $k = Get-Item "$($ep.Path)\$sub" -ErrorAction SilentlyContinue; if ($k) { $k.GetValue($name) } }
function Get-Name($ep) { Get-Value $ep 'Properties' $ConnName }
function Get-RawFlag($ep) { $v = Get-Value $ep 'Properties' $Raw; if ($v -is [byte[]] -and $v.Length -gt 8) { [int]$v[8] } else { -1 } }
function Format-Value($v) { if ($null -eq $v) { '<none>' } elseif ($v -is [byte[]]) { [BitConverter]::ToString($v) } elseif ($v -is [array]) { $v -join ';' } else { "$v" } }

# Every value under an endpoint's Properties or FxProperties, as text, for exact comparisons.
function Get-Values($ep, [string]$sub) {
  $table = @{}
  $k = Get-Item "$($ep.Path)\$sub" -ErrorAction SilentlyContinue
  if ($k) { foreach ($n in $k.GetValueNames()) { $table[$n] = Format-Value $k.GetValue($n) } }
  $table
}
function Compare-Values([hashtable]$before, [hashtable]$after) {
  $diff = @()
  foreach ($n in (@($before.Keys) + @($after.Keys) | Sort-Object -Unique)) {
    if ($before[$n] -ne $after[$n]) {
      $short = { param($v) if ($v -and $v.Length -gt 90) { $v.Substring(0, 40) + "...($($v.Length) chars)..." + $v.Substring($v.Length - 40) } else { $v } }
      $diff += "$n : '$(& $short $before[$n])' -> '$(& $short $after[$n])'"
    }
  }
  $diff
}
function Has-EqApo($ep) {
  $fx = Get-Values $ep 'FxProperties'
  [bool]($fx.Values | Where-Object { $_ -match [regex]::Escape($EqApoPreMix) -or $_ -match [regex]::Escape($EqApoPostMix) })
}
function Has-EchoCanceller($ep) { [bool]((Get-Values $ep 'FxProperties').Values | Where-Object { $_ -match [regex]::Escape($EchoCanceller) }) }

function Dump-Endpoints([string]$label) {
  Say "== endpoints: $label"
  foreach ($flow in 'Capture', 'Render') {
    Get-ChildItem "$mm\$flow" -ErrorAction SilentlyContinue | ForEach-Object {
      $ep = [pscustomobject]@{ Path = $_.PSPath }
      $state = (Get-ItemProperty $_.PSPath).DeviceState
      $fx = Get-Item "$($_.PSPath)\FxProperties" -ErrorAction SilentlyContinue
      $slots = if ($fx) { ($fx.GetValueNames() | Where-Object { $slotNames.ContainsKey($_) } | ForEach-Object { "$($slotNames[$_])=$(Format-Value $fx.GetValue($_))" }) -join ' ' } else { '(no FxProperties)' }
      Say ("  {0} {1} state={2} name='{3} ({4})' raw={5} {6}" -f $flow, $_.PSChildName, $state, (Get-Name $ep), (Get-Value $ep 'Properties' $DevName), (Get-RawFlag $ep), $slots)
    }
  }
}

function Dump-Product([string]$label) {
  Say "== product: $label"
  Say ("  uninstall entries: " + ((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
    Where-Object { $_.DisplayName -match 'Noise Cancelling|Equalizer' } | ForEach-Object { "$($_.DisplayName) $($_.DisplayVersion)" }) -join '; '))
  if (Test-Path $eqConfig) { Say '  config.txt:'; Get-Content $eqConfig | ForEach-Object { Say "    $_" } } else { Say '  config.txt: missing' }
  Say ("  tasks: " + ((Get-ScheduledTask -TaskPath '\Noise Cancelling Stack\' -ErrorAction SilentlyContinue | ForEach-Object { "$($_.TaskName)=$($_.State)" }) -join '; '))
  Say ("  processes: " + ((Get-Process NoiseCancellingStack.*, DeviceSelector -ErrorAction SilentlyContinue | ForEach-Object { $_.ProcessName }) -join ', '))
  Say ("  files: " + ((Get-ChildItem $appDir -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName.Replace("$appDir\", '') }) -join ', '))
  Say ("  echo canceller COM class: " + (Test-Path "Registry::HKEY_CLASSES_ROOT\CLSID\$EchoCanceller"))
  $settings = Get-ItemProperty 'HKLM:\SOFTWARE\NoiseCancellingStack' -ErrorAction SilentlyContinue
  Say ("  HKLM\SOFTWARE\NoiseCancellingStack: " + $(if ($settings) { ($settings.PSObject.Properties | Where-Object { $_.Name -notlike 'PS*' } | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ' ' } else { 'absent' }))
  if (Test-Path $statePath) { Copy-Item $statePath (Join-Path $out ("{0}-state.json" -f $label)) -Force; Say '  state.json copied' } else { Say '  state.json: absent' }
  if (Test-Path 'C:\ProgramData\NoiseCancellingStack\logs') {
    New-Item -ItemType Directory -Force -Path "$out\manager-logs" | Out-Null
    Copy-Item 'C:\ProgramData\NoiseCancellingStack\logs\*' "$out\manager-logs" -Force -ErrorAction SilentlyContinue
  }
}

function Snapshot([string]$label) {
  $name = '{0:00}-{1}' -f $script:step, $label
  $script:step++
  & reg.exe export 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio' (Join-Path $out "$name.reg") /y | Out-Null
  Dump-Endpoints $name
  Dump-Product $name
}

function Read-State { if (Test-Path $statePath) { try { Get-Content $statePath -Raw | ConvertFrom-Json } catch { $null } } }

# No value anywhere may still name the echo canceller, and no speaker may ever be renamed.
function Check-NoLeftoversAnywhere([bool]$productInstalled) {
  foreach ($flow in 'Capture', 'Render') {
    Get-ChildItem "$mm\$flow" -ErrorAction SilentlyContinue | ForEach-Object {
      $ep = [pscustomobject]@{ Path = $_.PSPath }
      if ($flow -eq 'Render') {
        Check (-not (Has-EchoCanceller $ep)) "speaker $($_.PSChildName) has no echo canceller value"
        Check (-not ((Get-Name $ep) -match 'FILTERED')) "speaker $($_.PSChildName) is not renamed FILTERED"
      } elseif (-not $productInstalled) {
        Check (-not (Has-EchoCanceller $ep)) "microphone $($_.PSChildName) has no echo canceller value left"
        Check (-not ((Get-Name $ep) -match 'FILTERED')) "microphone $($_.PSChildName) has no FILTERED label left"
      }
    }
  }
}

function Check-Filtered($mic, [string]$how) {
  $name = Get-Name $mic
  Check ($name -like '* FILTERED') "microphone is labelled FILTERED ('$name')"
  if ($script:baselineRaw -eq 255) { Check ((Get-RawFlag $mic) -eq 0) 'microphone no longer advertises raw capture' }
  else { Check ((Get-RawFlag $mic) -eq $script:baselineRaw) "raw capture left as the driver set it (driver value: $($script:baselineRaw))" }
  Check ((Format-Value (Get-Value $mic 'FxProperties' $Sfx)) -match [regex]::Escape($EqApoPreMix)) 'Equalizer APO is attached to the microphone (SFX)'
  $mfx = Format-Value (Get-Value $mic 'FxProperties' $Mfx)
  Check ($mfx -match [regex]::Escape($EchoCanceller)) "echo canceller attached to the microphone (MFX=$mfx)"
  $state = Read-State
  $record = @($state.Endpoints | Where-Object { $_.EndpointId -ieq $mic.Id }) | Select-Object -First 1
  Check ($null -ne $record) 'the journal tracks the microphone'
  if ($record) {
    $external = [bool]$record.EchoCancellerOnly
    Check ($external -eq ($how -eq 'external')) "journal record type is $how (EchoCancellerOnly=$external)"
  }
}

function Check-ProductGone {
  Check (-not (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -match 'Noise Cancelling' })) 'no Noise Cancelling Stack uninstall entry'
  $left = @(Get-ChildItem $appDir -Recurse -File -ErrorAction SilentlyContinue)
  Check ($left.Count -eq 0) "no program files left ($($left.Count): $(($left | ForEach-Object Name) -join ', '))"
  Check (-not (Get-ScheduledTask -TaskPath '\Noise Cancelling Stack\' -ErrorAction SilentlyContinue)) 'no scheduled tasks left'
  Check (-not (Get-Process NoiseCancellingStack.* -ErrorAction SilentlyContinue)) 'no product processes left'
  Check (-not (Test-Path "Registry::HKEY_CLASSES_ROOT\CLSID\$EchoCanceller")) 'echo canceller COM class unregistered'
  Check (-not (Test-Path 'HKLM:\SOFTWARE\NoiseCancellingStack\UserControl')) 'tray switch key removed'
  $config = if (Test-Path $eqConfig) { Get-Content $eqConfig -Raw } else { '' }
  Check (-not ($config -match 'NoiseCancellingStack')) 'Equalizer APO config no longer includes the managed file'
  Check (Test-Path 'HKLM:\SOFTWARE\EqualizerAPO') 'Equalizer APO itself is left installed (never removed automatically)'
}

function Check-ConfigInstalled {
  $config = if (Test-Path $eqConfig) { Get-Content $eqConfig -Raw } else { '' }
  Check ($config -match 'NoiseCancellingStack') 'Equalizer APO config includes the managed file'
  Check (-not ($config -match 'Preamp:\s*-6')) 'Equalizer APO demo preamp (-6 dB) is not active'
  Check (-not ($config -match 'Include:\s*example\.txt')) 'Equalizer APO demo bass boost is not active'
}

# Equalizer APO's Device Selector, driven with UI Automation inside the sandbox. mode 'tick' ticks
# the first capture and the first playback device (what the coworker did); 'untick' unticks all.
# It presses OK on the device list, OK on the test dialog and info box, and No on "Reboot now?".
# It never presses Yes. If it cannot reach the device list within 90 s it closes the Device Selector
# without changes, so setup continues and the report shows the step was not exercised.
$dsDriver = {
  param([string]$mode, [string]$log)
  Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
  Add-Type -Namespace NcsTest -Name User32 -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
'@
  [void][NcsTest.User32]::SetProcessDPIAware()   # UI Automation rectangles are in physical pixels
  $AE = [System.Windows.Automation.AutomationElement]
  $CT = [System.Windows.Automation.ControlType]
  function L($t) { Add-Content $log ("[{0:HH:mm:ss}] [{1}] {2}" -f (Get-Date), $mode, $t) }
  function ByType($el, $type) { $el.FindAll([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $type))) }
  function Press($w, [string[]]$names) {
    foreach ($b in @(ByType $w $CT::Button)) {
      if ($names -contains $b.Current.Name -and $b.Current.IsEnabled) {
        try { $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); L "pressed '$($b.Current.Name)' in '$($w.Current.Name)'"; return $true } catch { L "could not press '$($b.Current.Name)': $($_.Exception.Message)" }
      }
    }
    $false
  }
  $deadline = (Get-Date).AddMinutes(6)
  $firstSeen = $null; $handled = $false; $attempts = 0
  while ((Get-Date) -lt $deadline) {
    $procs = @(Get-Process DeviceSelector -ErrorAction SilentlyContinue)
    if (-not $procs) { if ($firstSeen) { L 'Device Selector closed'; return }; Start-Sleep -Milliseconds 500; continue }
    if (-not $firstSeen) { $firstSeen = Get-Date; L 'Device Selector started' }
    foreach ($proc in $procs) {
      $windows = @($AE::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $proc.Id))))
      foreach ($w in $windows) {
        $title = $w.Current.Name
        if ($title -like '*Device Selector*') {
          if ($handled) { continue }
          $attempts++
          # Rows in display order: each group header, then the checkbox cell of each device row.
          $rows = New-Object System.Collections.ArrayList
          $group = $null
          foreach ($item in @(ByType $w $CT::TreeItem)) {
            $name = $item.Current.Name
            if ($name -match '^(Playback|Capture) devices$') { $group = $Matches[1]; [void]$rows.Add([pscustomobject]@{ Group = $group; Header = $true; Name = $name; Toggle = $null; Item = $item }); continue }
            $toggle = $null
            try { $toggle = $item.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern) } catch { }
            if ($toggle -and $group) { [void]$rows.Add([pscustomobject]@{ Group = $group; Header = $false; Name = $name; Toggle = $toggle; Item = $item }) }
          }
          $isOn = { param($row) $row.Toggle.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On }
          $targets = @()
          if ($mode -eq 'tick') {
            foreach ($g in 'Playback', 'Capture') {
              $first = @($rows | Where-Object { -not $_.Header -and $_.Group -eq $g }) | Select-Object -First 1
              if ($first -and -not (& $isOn $first)) { $targets += $first }
            }
          } else {
            $targets = @($rows | Where-Object { -not $_.Header -and (& $isOn $_) })
          }
          if ($targets.Count -eq 0) {
            if ($attempts -ge 15) {
              L "NOTHING TO $($mode.ToUpper()) among rows: $((@($rows) | ForEach-Object { $_.Name }) -join ' | ')"
              $handled = Press $w @('OK', 'Cancel', 'Close')
            }
            continue
          }
          # Qt's UI Automation toggle on a list cell only selects the row, and the list cannot take
          # keyboard focus through UI Automation, so click the checkbox the way a person does, with
          # the mouse inside the sandbox. The checkbox sits at the left of the row's first cell; try
          # a few offsets and stop as soon as UI Automation reports the new check state.
          $want = if ($mode -eq 'tick') { [System.Windows.Automation.ToggleState]::On } else { [System.Windows.Automation.ToggleState]::Off }
          foreach ($t in $targets) {
            $rect = $t.Item.Current.BoundingRectangle
            $y = [int]($rect.Top + $rect.Height / 2)
            $done = $false
            foreach ($dx in 9, 13, 5, 17, 22, 28, 34) {
              $x = [int]($rect.Left + $dx)
              [void][NcsTest.User32]::SetCursorPos($x, $y)
              [NcsTest.User32]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
              Start-Sleep -Milliseconds 60
              [NcsTest.User32]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
              Start-Sleep -Milliseconds 650   # longer than the double-click time
              $state = $t.Toggle.Current.ToggleState
              if ($state -eq $want) { L "$mode $($t.Group) '$($t.Name)': clicked at +$dx,$([int]($rect.Height / 2)) in $rect, now $state"; $done = $true; break }
            }
            if (-not $done) { L "$mode $($t.Group) '$($t.Name)': no click in $rect changed it (state $($t.Toggle.Current.ToggleState))" }
          }
          Start-Sleep -Milliseconds 800
          $handled = Press $w @('OK')
          if (-not $handled) { L 'OK is still disabled after the key presses; retrying' }
        } elseif ($title -eq 'Reboot') {
          Press $w @('No') | Out-Null
        } else {
          Press $w @('OK', 'Close') | Out-Null
        }
      }
    }
    if (-not $handled -and $firstSeen -and ([int]((Get-Date) - $firstSeen).TotalSeconds) % 20 -lt 2) {
      foreach ($proc in $procs) {
        $all = @($AE::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $proc.Id))))
        L "process $($proc.Id) ($($proc.MainWindowTitle)) has $($all.Count) top-level window(s): $((@($all) | ForEach-Object { "'$($_.Current.Name)' [$($_.Current.ClassName)] buttons: $((@(ByType $_ $CT::Button) | ForEach-Object { $_.Current.Name + $(if ($_.Current.IsEnabled) { '' } else { '(disabled)' }) }) -join '/')" }) -join '; ')"
      }
    }
    if (-not $handled -and $firstSeen -and ((Get-Date) - $firstSeen).TotalSeconds -gt 90) {
      try {
        Add-Type -AssemblyName System.Drawing
        $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        $bmp = New-Object System.Drawing.Bitmap($bounds.Width, $bounds.Height)
        $g = [System.Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
        $bmp.Save((Join-Path (Split-Path $log) "device-selector-$mode-timeout.png")); $g.Dispose(); $bmp.Dispose()
        L "saved device-selector-$mode-timeout.png"
      } catch { L "screenshot failed: $($_.Exception.Message)" }
      L 'DEVICE LIST NOT REACHABLE: closing the Device Selector without changes'
      Get-Process DeviceSelector -ErrorAction SilentlyContinue | Stop-Process -Force
      return
    }
    Start-Sleep -Milliseconds 700
  }
  L 'TIMEOUT: closing the Device Selector'
  Get-Process DeviceSelector -ErrorAction SilentlyContinue | Stop-Process -Force
}

function Run-Setup([string]$log, [string]$dsMode, [string[]]$extra = @(), [string]$setup = (Join-Path $kit 'NoiseCancellingStack-Setup.exe')) {
  $job = if ($dsMode) { Start-Job -ScriptBlock $dsDriver -ArgumentList $dsMode, (Join-Path $out 'device-selector.txt') }
  $p = Start-Process $setup -ArgumentList (@('/SILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$log") + $extra) -PassThru
  $null = $p.Handle   # keep the handle so ExitCode is available
  # Wait for setup itself only: the tray icon it starts keeps running, and Start-Process -Wait
  # would wait for it too.
  if (-not $p.WaitForExit(20 * 60 * 1000)) { Say 'setup did not finish within 20 minutes' }
  if ($job) { Wait-Job $job -Timeout 60 | Out-Null; Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue }
  $manager = Select-String -LiteralPath $log -Pattern 'Microphone manager install finished with exit code (-?\d+)' -ErrorAction SilentlyContinue | Select-Object -Last 1
  $managerCode = if ($manager) { [int]$manager.Matches[0].Groups[1].Value } else { $null }
  Say "setup exit code: $($p.ExitCode), manager install exit code: $managerCode"
  Check ($p.ExitCode -eq 0) 'setup exit code 0'
  # 1.2.0 did not log the manager's exit code; its setups are checked by their effects instead.
  if ($setup -like '*NoiseCancellingStack-Setup.exe') { Check ($managerCode -eq 0 -or $managerCode -eq 2) "manager install succeeded (exit code $managerCode)" }
}

function Run-Uninstall([string]$log, [bool]$expectStop = $false) {
  $u = Get-ChildItem "$appDir\unins*.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
  if (-not $u) { Check $false 'uninstaller present'; return }
  $p = Start-Process $u.FullName -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$log" -PassThru
  $null = $p.Handle
  # The uninstaller relaunches itself from a temporary copy (_iu*.tmp or _unins.tmp) and waits for
  # it. Never wait forever: a dialog nobody answers must fail the phase, not hang the run.
  if (-not $p.WaitForExit(10 * 60 * 1000)) { Say 'uninstaller still running after 10 minutes' }
  $deadline = (Get-Date).AddMinutes(10)
  do { Start-Sleep -Seconds 2; $busy = @(Get-Process | Where-Object { $_.ProcessName -like '_iu*' -or $_.ProcessName -like '_unins*' -or $_.ProcessName -like 'unins*' }) } while ($busy -and (Get-Date) -lt $deadline)
  Start-Sleep -Seconds 3
  if ($expectStop) { return }   # 1.2.0: checked by its effects (the product stays installed)
  $manager = Select-String -LiteralPath $log -Pattern 'Microphone manager uninstall finished with exit code (-?\d+)' -ErrorAction SilentlyContinue | Select-Object -Last 1
  $managerCode = if ($manager) { [int]$manager.Matches[0].Groups[1].Value } else { $null }
  Say "manager uninstall exit code: $managerCode"
  Check ($managerCode -eq 0 -or $managerCode -eq 2) "manager rollback finished (exit code $managerCode)"
}

# --- Microphone choice (1.3.0) ------------------------------------------------------------------
$settingsKey = 'HKLM:\SOFTWARE\NoiseCancellingStack'
$controlKey = 'HKLM:\SOFTWARE\NoiseCancellingStack\UserControl'
$managedConfig = 'C:\Program Files\EqualizerAPO\config\NoiseCancellingStack.txt'
$trayExe = "$appDir\NoiseCancellingStack.Tray.exe"
function Read-IdList([string]$key, [string]$name) {
  $k = Get-Item $key -ErrorAction SilentlyContinue
  if (-not $k) { return $null }
  $v = $k.GetValue($name)
  if ($null -eq $v) { return $null }
  @($v | ForEach-Object { "$_".ToLowerInvariant() } | Where-Object { $_ } | Sort-Object -Unique)
}
function Same-List($a, $b) { ((@($a) | Sort-Object) -join ';') -eq ((@($b) | Sort-Object) -join ';') }
function Wait-Applied([string[]]$expected, [string]$what) {
  $deadline = (Get-Date).AddMinutes(3)
  do { Start-Sleep -Seconds 2; $applied = Read-IdList $settingsKey 'AppliedExcludedMicrophones' } while (-not (Same-List $applied $expected) -and (Get-Date) -lt $deadline)
  Check (Same-List $applied $expected) "$what applied within 3 minutes (applied: '$(@($applied) -join ';')')"
  Start-Sleep -Seconds 8   # the repair ends with a Windows Audio restart; let it settle
}
# Runs the tray icon's own code: --list-microphones writes what its Microphones menu shows.
function Tray-State($mic, [string]$label) {
  $file = Join-Path $out "tray-$label.txt"
  $p = Start-Process $trayExe -ArgumentList '--list-microphones', $file -PassThru
  $null = $p.Handle; [void]$p.WaitForExit(30000)
  $lines = @(if (Test-Path $file) { Get-Content $file -Encoding UTF8 })
  foreach ($l in $lines) { Say "    tray: $l" }
  $line = $lines | Where-Object { $_.Split("`t")[0] -ieq $mic.Id } | Select-Object -First 1
  Check ($null -ne $line) "the tray icon lists the microphone under its endpoint ID ($($mic.Id))"
  if ($line) { $line.Split("`t")[1] } else { $null }
}
function Tray-Toggle($mic) {
  $p = Start-Process $trayExe -ArgumentList '--toggle-microphone', $mic.Id -PassThru
  $null = $p.Handle; [void]$p.WaitForExit(30000)
  Check ($p.ExitCode -eq 0) "the tray icon recorded the click (exit code $($p.ExitCode))"
}
function Check-LeftUnfiltered($mic, [bool]$eqApoKept, [string]$label) {
  Check ((Get-Name $mic) -eq $script:baselineName) "$label`: name is its own ('$(Get-Name $mic)')"
  Check ((Get-RawFlag $mic) -eq $script:baselineRaw) "$label`: raw capture is the driver's"
  Check (-not (Has-EchoCanceller $mic)) "$label`: no echo canceller"
  Check ((Has-EqApo $mic) -eq $eqApoKept) "$label`: Equalizer APO $(if ($eqApoKept) { 'kept (the Device Selector''s)' } else { 'not attached' })"
  $state = Read-State
  Check (-not (@($state.Endpoints | Where-Object { $_.EndpointId -ieq $mic.Id }))) "$label`: the journal owns nothing on it"
  Check (@($state.ReleasedEndpoints) -icontains $mic.Id) "$label`: the journal records it as left unfiltered"
  $managed = if (Test-Path $managedConfig) { Get-Content $managedConfig -Raw } else { '' }
  Check ($managed -match [regex]::Escape("tolower(deviceGuid) != `"$($mic.Id.ToLowerInvariant())`"")) "$label`: noise suppression skips it by endpoint GUID"
}
function Check-NotSkipped($mic, [string]$label) {
  $managed = if (Test-Path $managedConfig) { Get-Content $managedConfig -Raw } else { '' }
  Check (-not ($managed -match 'deviceGuid')) "$label`: noise suppression skips no microphone"
}

function Run-Repair([string]$label) {
  $p = Start-Process "$appDir\NoiseCancellingStack.Manager.exe" -ArgumentList 'repair', '--quiet' -PassThru
  $null = $p.Handle
  $p.WaitForExit()
  Say "$label exit code: $($p.ExitCode)"
  Check ($p.ExitCode -eq 0) "$label exit code 0 (no conflicts or warnings)"
}

function Get-EndpointValues {
  $mic = Find-Endpoint 'Capture'; $spk = Find-Endpoint 'Render'
  @{ MicProps = Get-Values $mic 'Properties'; MicFx = Get-Values $mic 'FxProperties'; SpkProps = Get-Values $spk 'Properties'; SpkFx = Get-Values $spk 'FxProperties' }
}

# Properties: Windows itself keeps a few up to date (formats, timestamps), so only the two we own
# (name, raw capture) must match. FxProperties must match exactly, with one exception when
# $eqApoLeftoversAllowed: Equalizer APO's Device Selector, when it takes itself off a device, leaves
# the processing-mode lists it wrote (SFX/MFX/EFX modes = the default mode only) although the slot
# they belong to is empty again. Those are inert and not ours (the never-touched speaker shows the
# same), so they are reported, not failed. The microphone's MFX mode list is ours and stays strict.
$DefaultMode = '{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}'
$modeSlots = @{ '{d3993a3f-99c2-4402-b5ec-a92a0367664b},5' = $Sfx; '{d3993a3f-99c2-4402-b5ec-a92a0367664b},6' = $Mfx; '{d3993a3f-99c2-4402-b5ec-a92a0367664b},7' = $Efx }
function Check-SameAs([hashtable]$reference, [string]$label, [bool]$eqApoLeftoversAllowed = $false) {
  $now = Get-EndpointValues
  foreach ($part in 'MicProps', 'MicFx', 'SpkProps', 'SpkFx') {
    $before = $reference[$part]; $after = $now[$part]
    $diff = @(Compare-Values $before $after)
    if ($part -like '*Props') {
      foreach ($d in $diff) { Say "    $part differs (Windows-maintained unless named below): $d" }
      $ours = @($diff | Where-Object { $_.StartsWith($ConnName) -or $_.StartsWith($Raw) })
      Check ($ours.Count -eq 0) "$label`: $part name and raw capture match"
      continue
    }
    $leftovers = @(); $real = @()
    foreach ($n in (@($before.Keys) + @($after.Keys) | Sort-Object -Unique)) {
      if ($before[$n] -eq $after[$n]) { continue }
      $inert = $eqApoLeftoversAllowed -and $modeSlots.ContainsKey($n) -and -not $before.ContainsKey($n) -and
        $after[$n] -eq $DefaultMode -and -not $after.ContainsKey($modeSlots[$n]) -and -not ($part -eq 'MicFx' -and $n -eq $MfxModes)
      if ($inert) { $leftovers += $n } else { $real += "$n : '$($before[$n])' -> '$($after[$n])'" }
    }
    foreach ($d in $real) { Say "    $part differs: $d" }
    $note = if ($leftovers) { " (Equalizer APO's Device Selector left $($leftovers.Count) inert mode list(s): $($leftovers -join ', '))" } else { '' }
    Check ($real.Count -eq 0) "$label`: $part match exactly$note"
  }
}

# ---------------------------------------------------------------------------------------------
Say "Windows $((Get-CimInstance Win32_OperatingSystem).Version), $env:PROCESSOR_ARCHITECTURE, running as $([Security.Principal.WindowsIdentity]::GetCurrent().Name)"

# --- 0. VB-CABLE: one virtual microphone and one virtual speaker -----------------------------
Say '== phase 0: install VB-CABLE'
$vb = Start-Process (Join-Path $kit 'vbcable\VBCABLE_Setup_x64.exe') -ArgumentList '-i', '-h' -PassThru
if (-not $vb.WaitForExit(180000)) { Say 'VB-CABLE setup still running after 3 minutes; continuing' }
$deadline = (Get-Date).AddMinutes(3)
do { Start-Sleep -Seconds 3; $mic = Find-Endpoint 'Capture'; $spk = Find-Endpoint 'Render' } while ((-not $mic -or -not $spk) -and (Get-Date) -lt $deadline)
Get-Process VBCABLE_Setup_x64 -ErrorAction SilentlyContinue | Stop-Process -Force
Check ($null -ne $mic) "virtual microphone present ($($mic.Id))"
Check ($null -ne $spk) "virtual speaker present ($($spk.Id))"
if (-not $mic -or -not $spk) { Snapshot 'no-devices'; Say 'RESULT: ABORTED, no audio devices in the sandbox'; Say 'DONE'; return }
$script:baselineRaw = Get-RawFlag $mic
$script:baselineName = Get-Name $mic
$baseline = Get-EndpointValues
Snapshot 'baseline'

# --- 1. The coworker path: fresh install, mic and speaker ticked in the Device Selector -------
$script:phase = 1
Say '== phase 1: fresh install, Device Selector ticks the microphone and the speaker'
Run-Setup "$out\setup-1.log" 'tick'
Snapshot 'after-install'
Check (Has-EqApo $spk) 'the Device Selector ticked the speaker (Equalizer APO on it)'
Check-Filtered $mic 'external'
Check-ConfigInstalled
Check-NoLeftoversAnywhere $true

# --- 2. Repair twice -------------------------------------------------------------------------
$script:phase = 2
Say '== phase 2: repair twice'
Run-Repair 'repair 1'
Run-Repair 'repair 2'
Check-Filtered $mic 'external'

# --- 3. Uninstall ----------------------------------------------------------------------------
$script:phase = 3
Say '== phase 3: uninstall'
Run-Uninstall "$out\uninstall-3.log"
Snapshot 'after-uninstall'
Check-ProductGone
Check-NoLeftoversAnywhere $false
Check ((Get-Name $mic) -eq $script:baselineName) "microphone name restored ('$(Get-Name $mic)')"
Check ((Get-RawFlag $mic) -eq $script:baselineRaw) 'microphone raw capture restored'
Check (Has-EqApo $mic) 'the Device Selector''s own Equalizer APO attachment is left in place'

# --- 4. Reinstall (Equalizer APO present: no Device Selector) --------------------------------
$script:phase = 4
Say '== phase 4: reinstall'
Run-Setup "$out\setup-4.log" $null
Snapshot 'after-reinstall'
Check-Filtered $mic 'external'
Check-ConfigInstalled
Check-NoLeftoversAnywhere $true

# --- 5. Device Selector afterwards: untick everything, then repair ---------------------------
$script:phase = 5
Say '== phase 5: untick the microphone and the speaker in the Device Selector, then repair'
$job = Start-Job -ScriptBlock $dsDriver -ArgumentList 'untick', (Join-Path $out 'device-selector.txt')
# From its own folder, as its Start menu shortcut does: it loads its Qt plugins from the relative
# path "qt" (main.cpp: QCoreApplication::addLibraryPath("qt")).
$ds = Start-Process 'C:\Program Files\EqualizerAPO\DeviceSelector.exe' -WorkingDirectory 'C:\Program Files\EqualizerAPO' -PassThru
if (-not $ds.WaitForExit(8 * 60 * 1000)) { Say 'Device Selector still open after 8 minutes'; $ds | Stop-Process -Force }
Wait-Job $job -Timeout 30 | Out-Null; Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 5
Check (-not (Has-EqApo $mic)) 'the Device Selector took Equalizer APO off the microphone'
Check (-not (Has-EqApo $spk)) 'the Device Selector took Equalizer APO off the speaker'
Run-Repair 'repair after untick'
Snapshot 'after-untick-repair'
$state = Read-State
Check (@($state.ReleasedEndpoints) -icontains $mic.Id) 'the journal records the microphone as released'
Check (@(Read-IdList $controlKey 'ExcludedMicrophones') -icontains $mic.Id) 'the untick shows in the microphone choice (setup and the tray show it unticked)'
Check (-not (@($state.Endpoints | Where-Object { $_.EndpointId -ieq $mic.Id }))) 'no record left for the released microphone'
Check ((Get-Name $mic) -eq $script:baselineName) 'released microphone lost the FILTERED label'
Check ((Get-RawFlag $mic) -eq $script:baselineRaw) 'released microphone raw capture restored'
Check (-not (Has-EchoCanceller $mic)) 'released microphone lost the echo canceller'
Run-Repair 'second repair after untick'
Check ((Get-Name $mic) -eq $script:baselineName) 'repair does not filter the released microphone again'

# --- 6. Uninstall: everything back to the clean baseline -------------------------------------
$script:phase = 6
Say '== phase 6: uninstall'
Run-Uninstall "$out\uninstall-6.log"
Snapshot 'after-uninstall-2'
Check-ProductGone
Check-NoLeftoversAnywhere $false
Check-SameAs $baseline 'after untick and uninstall, compared with the clean baseline' $true
$beforeManaged = Get-EndpointValues

# --- 7. Reinstall: the released microphone is filtered again by the manager itself -----------
$script:phase = 7
Say '== phase 7: reinstall (explicit install re-attaches the released microphone)'
Run-Setup "$out\setup-7.log" $null
Snapshot 'after-reinstall-2'
Check-Filtered $mic 'managed'
Check-ConfigInstalled
Check-NoLeftoversAnywhere $true
Check (-not (Has-EqApo $spk)) 'the speaker stays without Equalizer APO (speakers are never touched)'
Run-Repair 'repair after reinstall'

# --- 8. Uninstall: exactly as before phase 7 -------------------------------------------------
$script:phase = 8
Say '== phase 8: uninstall'
Run-Uninstall "$out\uninstall-8.log"
Snapshot 'after-final-uninstall'
Check-ProductGone
Check-NoLeftoversAnywhere $false
Check-SameAs $beforeManaged 'after final uninstall, compared with just before the reinstall'
Check-SameAs $baseline 'after final uninstall, compared with the clean baseline' $true

# Presses OK on message boxes of setups and uninstallers (1.2.0 used plain MsgBox, which
# /SUPPRESSMSGBOXES does not suppress) and logs their text. Never presses Yes, Retry or Cancel.
# Inno Setup's uninstaller runs as _unins.tmp, and UI Automation shows its message box's text and
# OK button as panes that support no Invoke pattern, so OK is found by name and clicked inside the
# sandbox when it cannot be invoked.
$boxPresser = {
  param([string]$log, [int]$minutes)
  Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
  Add-Type -Namespace NcsBox -Name User32 -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
'@
  [void][NcsBox.User32]::SetProcessDPIAware()
  $AE = [System.Windows.Automation.AutomationElement]
  $deadline = (Get-Date).AddMinutes($minutes)
  while ((Get-Date) -lt $deadline) {
    foreach ($w in @($AE::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition))) {
      try {
        if ($w.Current.ClassName -ne '#32770') { continue }
        $proc = Get-Process -Id $w.Current.ProcessId -ErrorAction SilentlyContinue
        if (-not $proc -or $proc.ProcessName -notmatch '^(_iu|_unins|unins|NoiseCancellingStack-Setup|is-)') { continue }
        $all = @($w.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition))
        $ok = $all | Where-Object { $_.Current.Name -eq 'OK' } | Select-Object -First 1
        if (-not $ok) { continue }
        $texts = @($all | Where-Object { $_.Current.Name -and $_.Current.Name -ne 'OK' } | ForEach-Object { $_.Current.Name }) -join ' | '
        Add-Content $log ("[{0:HH:mm:ss}] {1}: '{2}': {3}" -f (Get-Date), $proc.ProcessName, $w.Current.Name, $texts)
        try { $ok.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() } catch {
          $r = $ok.Current.BoundingRectangle
          [void][NcsBox.User32]::SetCursorPos([int]($r.Left + $r.Width / 2), [int]($r.Top + $r.Height / 2))
          [NcsBox.User32]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 80
          [NcsBox.User32]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
        }
        Start-Sleep -Seconds 2
      } catch { }
    }
    Start-Sleep -Milliseconds 700
  }
}
function With-BoxPresser([scriptblock]$action) {
  $job = Start-Job -ScriptBlock $boxPresser -ArgumentList (Join-Path $out 'message-boxes.txt'), 25
  try { & $action } finally { Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue }
}

# --- 9. Install with the microphone unticked on setup's page -----------------------------------
$script:phase = 9
Say '== phase 9: install with the microphone unticked (setup''s microphone page, via /EXCLUDEMICROPHONES)'
$beforeChoice = Get-EndpointValues
Run-Setup "$out\setup-9.log" $null @("/EXCLUDEMICROPHONES=$($mic.Id)")
Snapshot 'after-install-mic-unticked'
Check-ConfigInstalled
Check-LeftUnfiltered $mic $false 'unticked in setup'
Check-SameAs $beforeChoice 'unticked in setup, compared with before the install'
Check (Same-List (Read-IdList $controlKey 'ExcludedMicrophones') @($mic.Id.ToLowerInvariant())) 'setup recorded the choice where the tray icon reads it'
Check ((Tray-State $mic 'phase-9') -eq 'unfiltered') 'the tray icon shows the microphone unticked'
$script:gatedManaged = if (Test-Path $managedConfig) { Get-Content $managedConfig -Raw } else { '' }

# --- 10. Tick it in the tray icon ---------------------------------------------------------------
$script:phase = 10
Say '== phase 10: tick the microphone in the tray icon'
$usersMayWrite = [bool]((Get-Acl $controlKey).Access | Where-Object { "$($_.IdentityReference)" -match 'Users$' -and (([int]$_.RegistryRights) -band 2) -ne 0 })
Check $usersMayWrite 'standard users may write the choice (the tray icon runs unelevated)'
Tray-Toggle $mic
Wait-Applied @() 'the tray tick'
Snapshot 'after-tray-tick'
Check-Filtered $mic 'managed'
Check-NotSkipped $mic 'ticked in the tray'
Check ((Tray-State $mic 'phase-10') -eq 'filtered') 'the tray icon shows the microphone ticked'
Check ([bool](Select-String -Path 'C:\ProgramData\NoiseCancellingStack\logs\*' -Pattern 'Applying the microphone choice from the tray icon' -SimpleMatch -ErrorAction SilentlyContinue)) 'the watcher applied it (its log says so)'

# --- 11. Untick it in the tray icon -------------------------------------------------------------
$script:phase = 11
Say '== phase 11: untick the microphone in the tray icon'
Tray-Toggle $mic
Wait-Applied @($mic.Id.ToLowerInvariant()) 'the tray untick'
Snapshot 'after-tray-untick'
Check-LeftUnfiltered $mic $false 'unticked in the tray'
Check-SameAs $beforeChoice 'unticked in the tray, compared with before phase 9'
Check ((Tray-State $mic 'phase-11') -eq 'unfiltered') 'the tray icon shows the microphone unticked'
Run-Repair 'repair after the tray untick'
Check-LeftUnfiltered $mic $false 'after a repair'

# --- 12. Device Selector tick, then tray untick of that Device Selector microphone ----------------
$script:phase = 12
Say '== phase 12: tick the microphone in the Device Selector, repair, then untick it in the tray icon'
$job = Start-Job -ScriptBlock $dsDriver -ArgumentList 'tick', (Join-Path $out 'device-selector.txt')
$ds = Start-Process 'C:\Program Files\EqualizerAPO\DeviceSelector.exe' -WorkingDirectory 'C:\Program Files\EqualizerAPO' -PassThru
if (-not $ds.WaitForExit(8 * 60 * 1000)) { Say 'Device Selector still open after 8 minutes'; $ds | Stop-Process -Force }
Wait-Job $job -Timeout 30 | Out-Null; Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 5
Check (Has-EqApo $mic) 'the Device Selector put Equalizer APO on the microphone'
Run-Repair 'repair after the Device Selector tick'
Snapshot 'after-ds-tick-repair'
Check-Filtered $mic 'external'
Check (Same-List (Read-IdList $controlKey 'ExcludedMicrophones') @()) 'the Device Selector tick shows in the microphone choice'
Check ((Tray-State $mic 'phase-12-ticked') -eq 'filtered') 'the tray icon shows the microphone ticked'
Tray-Toggle $mic
Wait-Applied @($mic.Id.ToLowerInvariant()) 'the tray untick of a Device Selector microphone'
Snapshot 'after-tray-untick-ds-mic'
Check-LeftUnfiltered $mic $true 'Device Selector microphone unticked in the tray'
$script:gatedManaged = if (Test-Path $managedConfig) { Get-Content $managedConfig -Raw } else { $script:gatedManaged }
Run-Repair 'repair after that untick'
Check-LeftUnfiltered $mic $true 'after a repair (Equalizer APO still there is not a new tick)'

# --- 13. Uninstall; the Device Selector unticks everything; compare with the clean baseline -----
$script:phase = 13
Say '== phase 13: uninstall, then untick everything in the Device Selector'
Run-Uninstall "$out\uninstall-13.log"
Snapshot 'after-uninstall-3'
Check-ProductGone
Check-NoLeftoversAnywhere $false
$applied = (Get-Item $settingsKey -ErrorAction SilentlyContinue)
Check (-not ($applied -and $null -ne $applied.GetValue('AppliedExcludedMicrophones'))) 'the applied microphone choice is removed'
Check ((Get-Name $mic) -eq $script:baselineName) "microphone name restored ('$(Get-Name $mic)')"
Check ((Get-RawFlag $mic) -eq $script:baselineRaw) 'microphone raw capture restored'
$job = Start-Job -ScriptBlock $dsDriver -ArgumentList 'untick', (Join-Path $out 'device-selector.txt')
$ds = Start-Process 'C:\Program Files\EqualizerAPO\DeviceSelector.exe' -WorkingDirectory 'C:\Program Files\EqualizerAPO' -PassThru
if (-not $ds.WaitForExit(8 * 60 * 1000)) { Say 'Device Selector still open after 8 minutes'; $ds | Stop-Process -Force }
Wait-Job $job -Timeout 30 | Out-Null; Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 5
Snapshot 'after-ds-untick-2'
Check-SameAs $baseline 'after choosing microphones, uninstalling and a Device Selector untick, compared with the clean baseline' $true

# --- 14. Equalizer APO's own Benchmark: the per-device condition parses and works ----------------
$script:phase = 14
Say '== phase 14: Equalizer APO Benchmark runs the per-device condition'
$bench = 'C:\Program Files\EqualizerAPO\Benchmark.exe'
if (-not (Test-Path $bench)) { Check $false 'Equalizer APO Benchmark.exe present' } else {
  Copy-Item $eqConfig "$out\config-before-benchmark.txt" -Force
  function Bench([string]$config, [string]$guid, [string]$name) {
    [System.IO.File]::WriteAllText($eqConfig, $config)
    $wav = Join-Path $out "bench-$name.wav"
    $p = Start-Process $bench -ArgumentList '-l', '1', '-r', '48000', '-c', '1', '-o', $wav, '--guid', $guid -PassThru -WindowStyle Hidden -RedirectStandardError "$wav.err.txt" -RedirectStandardOutput "$wav.out.txt"
    $null = $p.Handle
    if (-not $p.WaitForExit(120000)) { $p | Stop-Process -Force }
    $log = "$(Get-Content "$wav.err.txt" -Raw -ErrorAction SilentlyContinue)$(Get-Content "$wav.out.txt" -Raw -ErrorAction SilentlyContinue)"
    Say "    benchmark $name (guid $guid): exit $($p.ExitCode)"
    [pscustomobject]@{ Hash = $(if (Test-Path $wav) { (Get-FileHash $wav).Hash } else { $null }); Log = $log }
  }
  $id = $mic.Id.ToLowerInvariant()
  $other = '{00000000-1111-2222-3333-444444444444}'
  # Benchmark runs a playback stage, so this condition tests stage != "capture"; the device part
  # is exactly what the managed file writes for each microphone left unfiltered.
  $gate = "If: (stage != `"capture`") and (tolower(deviceGuid) != `"$id`")`r`nPreamp: -30 dB`r`nEndIf:`r`n"
  $plain = Bench "# nothing`r`n" $other 'plain'
  $skipped = Bench $gate $mic.Id.ToUpperInvariant() 'skipped'
  $processed = Bench $gate $other 'processed'
  Check ($null -ne $plain.Hash) 'Benchmark wrote its output'
  Check ($skipped.Hash -eq $plain.Hash) 'the condition skips the microphone left unfiltered (GUID given in upper case)'
  Check ($null -ne $processed.Hash -and $processed.Hash -ne $plain.Hash) 'the condition still processes every other device'
  Check (-not ("$($skipped.Log)$($processed.Log)" -match '(?i)error')) 'Equalizer APO evaluated the condition without errors'
  if ($script:gatedManaged -match 'deviceGuid') {
    $real = Bench $script:gatedManaged $mic.Id 'managed-file'
    foreach ($l in ($real.Log -split "`r?`n" | Where-Object { $_ })) { Say "    $l" }
    Check (-not ($real.Log -match '(?i)error')) 'Equalizer APO loads the managed file with a microphone skipped without errors'
  } else { Check $false 'a managed file with a microphone skipped was captured in phase 9 or 12' }
  Copy-Item "$out\config-before-benchmark.txt" $eqConfig -Force
}

# --- 15. Upgrade from a 1.2.0 whose uninstall got stuck --------------------------------------
$old = Join-Path $kit 'NoiseCancellingStack-Setup-1.2.0.exe'
$script:skipNote = ''
if (-not (Test-Path $old)) {
  Say '== phase 15 SKIPPED: kit\NoiseCancellingStack-Setup-1.2.0.exe was not provided (-PreviousInstaller)'
  $script:skipNote = ' (phase 15 skipped: no 1.2.0 installer)'
} else {
  $script:phase = 15
  Say '== phase 15: install 1.2.0, let its uninstall get stuck, install this version over it, uninstall'
  $before120 = Get-EndpointValues
  # FxProperties grants set-value but not create-subkey, so reg.exe and Set-ItemProperty (which ask
  # for full write access) are refused. Open it for exactly query and set value, as the manager does.
  $micFxPath = "SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\$($mic.Id)\FxProperties"
  function Set-MicFx([string]$name, [string]$value) {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    try {
      $k = $base.OpenSubKey($micFxPath, [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [System.Security.AccessControl.RegistryRights]'QueryValues, SetValue')
      if ($value) { $k.SetValue($name, $value, [Microsoft.Win32.RegistryValueKind]::String) } else { $k.DeleteValue($name, $false) }
      $k.Dispose()
      Say "    set $name to '$value'"
    } catch { Say "    could not change $name`: $($_.Exception.Message)" } finally { $base.Dispose() }
  }
  With-BoxPresser { Run-Setup "$out\setup-15-1.2.0.log" $null @() $old }
  Snapshot 'after-1.2.0-install'
  Check ((Get-Name $mic) -like '* FILTERED') '1.2.0 filters the microphone'
  # Another program changes one of the microphone's effect values after installation, as a driver
  # update or audio tool does. 1.2.0's uninstall then refuses to finish.
  $foreign = '{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}'
  Set-MicFx $Efx $foreign
  Check ((Get-Value $mic 'FxProperties' $Efx) -eq $foreign) 'the other program''s change is in place (the precondition for the stuck uninstall)'
  With-BoxPresser { Run-Uninstall "$out\uninstall-15-1.2.0.log" $true }
  Snapshot 'after-1.2.0-uninstall-stuck'
  Check (Test-Path "$appDir\NoiseCancellingStack.Manager.exe") '1.2.0''s uninstall stopped and kept the product (the reported dead end)'
  $boxes = if (Test-Path "$out\message-boxes.txt") { Get-Content "$out\message-boxes.txt" -Raw } else { '' }
  Check ($boxes -match 'Safe rollback is incomplete') '1.2.0 showed "Safe rollback is incomplete"'
  Run-Setup "$out\setup-15-upgrade.log" $null
  Snapshot 'after-upgrade-over-stuck-1.2.0'
  Check-Filtered $mic 'managed'
  Check-ConfigInstalled
  Check ((Get-Value $mic 'FxProperties' $Efx) -eq $foreign) 'the other program''s value is left as it is'
  Run-Repair 'repair after the upgrade'
  Run-Uninstall "$out\uninstall-15.log"
  Snapshot 'after-uninstall-after-upgrade'
  Check-ProductGone
  Check-NoLeftoversAnywhere $false
  Check ((Get-Value $mic 'FxProperties' $Efx) -eq $foreign) 'uninstall leaves the other program''s value as it is'
  Set-MicFx $Efx ''
  Check ($null -eq (Get-Value $mic 'FxProperties' $Efx)) 'the other program''s value was removed again'
  Check-SameAs $before120 'after the upgrade and uninstall (other program''s value then removed), compared with before 1.2.0' $true
}

Copy-Item 'C:\ProgramData\NoiseCancellingStack\logs\*' "$out\manager-logs" -Force -ErrorAction SilentlyContinue
Copy-Item 'C:\ProgramData\NoiseCancellingStack\backups' "$out\backups" -Recurse -Force -ErrorAction SilentlyContinue
Say ''
# The verdict comes from memory, plus the SYSTEM guard phase's own result file; a lost report line can
# never hide a failure.
$guardFile = Join-Path $out 'guard-result.txt'
$guard = if (Test-Path $guardFile) { Get-Content $guardFile } else { @('GUARD MISSING') }
$guardPassed = 0
foreach ($g in $guard) {
  if ($g -match '^PASSED (\d+)$') { $guardPassed = [int]$Matches[1] }
  elseif ($g -like 'FAIL *') { $script:failures.Add($g.Substring(5)) }
  elseif ($g -eq 'GUARD MISSING') { $script:failures.Add('phase G: guard result file missing') }
}
$total = $script:passed + $guardPassed
if ($script:lostLines -gt 0) { $script:failures.Add("$($script:lostLines) report line(s) could not be written; see report-full.txt") }
[void](Write-Report (Join-Path $out 'report-full.txt') (($script:transcript -join "`r`n") + "`r`n"))
if ($script:failures.Count -eq 0) { Say "RESULT: ALL $total CHECKS PASSED$($script:skipNote)" } else { Say "RESULT: $($script:failures.Count) CHECK(S) FAILED, $total passed$($script:skipNote)"; $script:failures | ForEach-Object { Say "  - $_" } }
Say 'DONE'
