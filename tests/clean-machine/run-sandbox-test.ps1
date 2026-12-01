# SPDX-License-Identifier: MIT
# Clean-machine lifecycle test, host side. Release gate: see README.md in this folder.
#
# Builds a test kit under artifacts\clean-machine (the installer from dist, the in-sandbox scripts,
# and VB-CABLE from -VbCableZip), starts a disposable Windows Sandbox with `wsb start` (no window),
# runs kit\guard-test.ps1 as SYSTEM, then kit\run-test.ps1. With -Visible it first opens the Sandbox
# window (`wsb connect`) so a signed-in session exists and the test runs as that user, as staff
# install. No networking, no microphone or camera from the host, no clipboard. Exits 0 only when the
# report's RESULT line says every check passed, and always stops the sandbox.
param(
    [Parameter(Mandatory)][string]$VbCableZip,
    [string]$Installer,
    [string]$VbCableSha256 = 'b950e39f01af1d04ea623c8f6d8eb9b6ea5c477c637295fabf20631c85116bfb',
    # The published 1.2.0 installer (whose uninstall could get stuck), for the upgrade phase. Without
    # it that phase is skipped and the RESULT line says so.
    [string]$PreviousInstaller,
    [string]$PreviousInstallerSha256 = 'fb3fc7cf0686623d678e02f63c57d067023331c00df2730b3c3a7835c4e0e7d3',
    [int]$TimeoutMinutes = 90,
    [switch]$Visible
)
# 'Continue': readiness probes are expected to fail until the sandbox is up, and Windows PowerShell
# turns a native command's stderr into a terminating error under 'Stop'. Real failures throw explicitly.
$ErrorActionPreference = 'Continue'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$work = Join-Path $repo 'artifacts\clean-machine'
$kit = Join-Path $work 'kit'
$out = Join-Path $work 'out'

if (-not (Get-Command wsb -ErrorAction SilentlyContinue)) { throw 'Windows Sandbox is not enabled (see README.md).' }
if (-not $Installer) {
    $Installer = Get-ChildItem (Join-Path $repo 'dist\NoiseCancellingStack-Setup-*.exe') -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $Installer -or -not (Test-Path $Installer)) { throw 'No installer found; build one with scripts\build.ps1 or pass -Installer.' }
$zipHash = (Get-FileHash $VbCableZip -Algorithm SHA256).Hash.ToLowerInvariant()
if ($VbCableSha256 -and $zipHash -ne $VbCableSha256.ToLowerInvariant()) {
    throw "VB-CABLE archive hash $zipHash does not match the expected $VbCableSha256 (pass -VbCableSha256 for a different pack)."
}

# Fresh kit and output folders; earlier results are kept beside them.
if (Test-Path $kit) { Remove-Item $kit -Recurse -Force }
New-Item -ItemType Directory -Path (Join-Path $kit 'vbcable') -Force | Out-Null
if (Test-Path $out) { Rename-Item $out ("out-{0:yyyyMMdd-HHmmss}" -f (Get-Date)) }
New-Item -ItemType Directory -Path $out | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'kit\run-test.ps1'), (Join-Path $PSScriptRoot 'kit\guard-test.ps1') $kit
Copy-Item $Installer (Join-Path $kit 'NoiseCancellingStack-Setup.exe')
if ($PreviousInstaller) {
    $previousHash = (Get-FileHash $PreviousInstaller -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($previousHash -ne $PreviousInstallerSha256.ToLowerInvariant()) {
        throw "Previous installer hash $previousHash does not match the published 1.2.0 installer ($PreviousInstallerSha256)."
    }
    Copy-Item $PreviousInstaller (Join-Path $kit 'NoiseCancellingStack-Setup-1.2.0.exe')
}
Expand-Archive -LiteralPath $VbCableZip -DestinationPath (Join-Path $kit 'vbcable') -Force
if (-not (Test-Path (Join-Path $kit 'vbcable\VBCABLE_Setup_x64.exe'))) { throw 'VBCABLE_Setup_x64.exe is not in the VB-CABLE archive.' }
$installerHash = (Get-FileHash $Installer -Algorithm SHA256).Hash.ToLowerInvariant()
"$installerHash  $(Split-Path $Installer -Leaf)" | Set-Content (Join-Path $out 'installer.sha256')
Write-Host "testing $Installer ($installerHash)"

$config = "<Configuration><Networking>Disable</Networking><VGpu>Disable</VGpu><AudioInput>Disable</AudioInput>" +
  "<VideoInput>Disable</VideoInput><ClipboardRedirection>Disable</ClipboardRedirection><PrinterRedirection>Disable</PrinterRedirection>" +
  "<MappedFolders><MappedFolder><HostFolder>$kit</HostFolder><SandboxFolder>C:\kit</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>" +
  "<MappedFolder><HostFolder>$out</HostFolder><SandboxFolder>C:\out</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder></MappedFolders></Configuration>"

$before = @(wsb list)
wsb start -c $config
$id = $null
for ($i = 0; $i -lt 60 -and -not $id; $i++) { Start-Sleep -Seconds 2; $id = @(wsb list) | Where-Object { $_ -match '^[0-9a-f-]{36}$' -and $before -notcontains $_ } | Select-Object -First 1 }
if (-not $id) { throw 'The sandbox did not start.' }
Write-Host "sandbox $id started"

$report = Join-Path $out 'report.txt'
# Read the report without locking it: the sandbox appends to it through the mapped folder.
function Read-Report {
    if (-not (Test-Path $report)) { return @() }
    try {
        $fs = [System.IO.File]::Open($report, 'Open', 'Read', 'ReadWrite, Delete')
        try { $text = (New-Object System.IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() }
        @($text -split "`r?`n" | Where-Object { $_ -ne '' })
    } catch { @() }
}

try {
    $ready = $false
    for ($i = 0; $i -lt 100 -and -not $ready; $i++) {
        Start-Sleep -Seconds 3
        wsb exec --id $id -r System -c 'cmd.exe /c exit 0' 2>$null | Out-Null
        $ready = ($LASTEXITCODE -eq 0)
    }
    if (-not $ready) { throw 'The sandbox never accepted commands.' }
    Write-Host 'sandbox ready'

    # SYSTEM in session 0, Equalizer APO absent: setup must refuse cleanly (guard-test.ps1).
    $guard = Start-Job -ScriptBlock { param($id) wsb exec --id $id -r System -c 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\kit\guard-test.ps1' 2>&1 } -ArgumentList $id
    $deadline = (Get-Date).AddMinutes(8)
    while ((Get-Date) -lt $deadline -and -not ((Read-Report) -match 'GUARD DONE')) { Start-Sleep -Seconds 5 }
    Remove-Job $guard -Force -ErrorAction SilentlyContinue
    Read-Report | ForEach-Object { Write-Host $_ }

    # Staff install while signed in. Equalizer APO's installer only works in a user session, which
    # exists only once a remote session is connected: this opens the Sandbox window.
    if ($Visible) {
        Start-Process wsb -ArgumentList 'connect', '--id', $id
        $signedIn = $false
        for ($i = 0; $i -lt 100 -and -not $signedIn; $i++) {
            Start-Sleep -Seconds 3
            wsb exec --id $id -r ExistingLogin -c 'cmd.exe /c exit 0' 2>$null | Out-Null
            $signedIn = ($LASTEXITCODE -eq 0)
        }
        if (-not $signedIn) { throw 'No signed-in session appeared in the sandbox.' }
        Write-Host 'signed-in session ready; running the lifecycle test'
        $runAs = 'ExistingLogin'
    } else {
        $runAs = 'System'
    }

    $job = Start-Job -ScriptBlock { param($id, $runAs) wsb exec --id $id -r $runAs -c 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\kit\run-test.ps1' 2>&1 } -ArgumentList $id, $runAs
    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    $shown = @(Read-Report).Count
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 10
        $lines = @(Read-Report)
        if ($lines.Count -gt $shown) { $lines[$shown..($lines.Count - 1)] | Where-Object { $_ -match '== phase|FAIL|RESULT|ABORTED|DONE' } | ForEach-Object { Write-Host $_ } }
        $shown = $lines.Count
        if ($lines -match '] DONE$') { break }
    }
    Receive-Job $job -ErrorAction SilentlyContinue | Out-File (Join-Path $out 'wsb-exec.txt')
    Remove-Job $job -Force -ErrorAction SilentlyContinue
} finally {
    wsb stop --id $id
    Write-Host "sandbox $id stopped"
}

$result = @(Read-Report) | Where-Object { $_ -match '\] RESULT: ' } | Select-Object -Last 1
if (-not $result) { Write-Host "NO RESULT (timed out after $TimeoutMinutes minutes?). See $out"; exit 1 }
Write-Host "Results: $out"
if ($result -match 'RESULT: ALL \d+ CHECKS PASSED') { exit 0 } else { exit 1 }
