# SPDX-License-Identifier: MIT
# Runs INSIDE the sandbox as SYSTEM (session 0), before run-test.ps1. With Equalizer APO absent,
# setup must refuse cleanly instead of hanging on Equalizer APO's invisible windows, and change nothing.
# Writes its verdict to guard-result.txt in one piece, so run-test.ps1 can count it reliably.
$out = 'C:\out'
$report = Join-Path $out 'report.txt'
$script:passed = 0
$script:failed = New-Object System.Collections.Generic.List[string]
function Write-Report([string]$path, [string]$text) {
  for ($i = 0; $i -lt 200; $i++) { try { [System.IO.File]::AppendAllText($path, $text); return } catch { Start-Sleep -Milliseconds 50 } }
}
function Say([string]$text) { Write-Report $report (("[{0:HH:mm:ss}] {1}" -f (Get-Date), $text) + "`r`n") }
function Check([bool]$ok, [string]$what) {
  if ($ok) { $script:passed++; Say "  PASS  $what" } else { $script:failed.Add("phase G: $what"); Say "  FAIL  phase G: $what" }
}

Say "== phase G: setup as $([Security.Principal.WindowsIdentity]::GetCurrent().Name) in session $((Get-Process -Id $PID).SessionId), Equalizer APO absent"
$log = Join-Path $out 'setup-system.log'
$p = Start-Process 'C:\kit\NoiseCancellingStack-Setup.exe' -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$log" -PassThru
$null = $p.Handle
$finished = $p.WaitForExit(5 * 60 * 1000)
if (-not $finished) {
  Get-Process NoiseCancellingStack-Setup*, EqualizerAPO-x64*, DeviceSelector, UpdateChecker -ErrorAction SilentlyContinue | Stop-Process -Force
}
Check $finished 'setup finished instead of hanging'
Say "setup exit code: $($p.ExitCode)"
Check ($p.ExitCode -eq 7) 'setup refused before installing (exit code 7)'
Check ([bool](Select-String -LiteralPath $log -Pattern 'needs a signed-in user' -ErrorAction SilentlyContinue)) 'the setup log says why'
Check (-not (Test-Path 'HKLM:\SOFTWARE\EqualizerAPO')) 'Equalizer APO was not installed'
Check (-not (Test-Path 'C:\Program Files\NoiseCancellingStack')) 'Noise Cancelling Stack was not installed'
Check (-not (Test-Path 'C:\ProgramData\NoiseCancellingStack\state.json')) 'no journal was written'
Write-Report (Join-Path $out 'guard-result.txt') ((@("PASSED $($script:passed)") + @($script:failed | ForEach-Object { "FAIL $_" })) -join "`r`n")
Say 'GUARD DONE'
