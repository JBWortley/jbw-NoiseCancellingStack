# Clean-machine lifecycle test (Windows Sandbox)

This is a release gate. Run it against the built installer before every release. Unit tests cannot catch what this catches: Equalizer APO's real installer and Device Selector, the real Windows audio endpoint registry, and full uninstall/reinstall cycles on a machine that has never seen the product.

## What it checks

`run-sandbox-test.ps1` starts a disposable Windows Sandbox. The sandbox has no network and no access to your microphone, camera or clipboard. VB-CABLE gives it one virtual microphone and virtual speakers.

The test runs these phases:

- **G.** Setup runs as SYSTEM in session 0 with Equalizer APO absent. It must refuse with exit code 7, write the reason to its log, and change nothing.
- **1.** Fresh install, the path a staff member takes. Equalizer APO's Device Selector opens, and the microphone and a speaker are ticked in it with real mouse clicks inside the sandbox.
  - Checks: the microphone is labelled FILTERED, has Equalizer APO and the echo canceller, and is journaled as a Device Selector microphone. Speakers are never renamed and never get the echo canceller. Equalizer APO's demo settings are gone.
- **2.** Repair twice. Both must exit 0, with no conflicts.
- **3.** Uninstall.
  - Checks: no program files, tasks, COM class, tray switch, config include, echo-canceller value or FILTERED label is left. The Device Selector's own attachment stays.
- **4.** Reinstall, with Equalizer APO present.
- **5.** The microphone and speaker are unticked in the Device Selector, then repair runs twice.
  - Checks: the microphone is released, not fought over, and stays unfiltered.
- **6.** Uninstall.
  - Checks: the endpoints match the clean baseline.
- **7.** Reinstall. An explicit install filters the released microphone again, through the manager this time.
- **8.** Final uninstall.
  - Checks: the endpoints match the state just before phase 7 exactly, and match the clean baseline.

**Where the endpoint comparisons are strict:**
- Every FxProperties value, and the name and raw-capture Properties values, are compared exactly.
- In the clean-baseline comparisons only, one thing is reported but not failed: an SFX/MFX/EFX mode list that Equalizer APO's Device Selector left at the default mode with its effect slot empty. That leftover is Equalizer APO's own behaviour, and the never-touched speaker shows the same thing. The microphone's MFX mode list belongs to this product and is always strict.

**Output:** every phase writes a registry export, a JSON copy of the journal and a dump to `artifacts\clean-machine\out`. The verdict is the `RESULT:` line of `report.txt`. It is computed in memory, so a report line lost to a file-sharing collision cannot hide a failure.

## Running it

1. Enable Windows Sandbox once, then restart:
   ```powershell
   Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All
   ```
2. Download the VB-CABLE driver pack (`VBCABLE_Driver_Pack45.zip`) from https://vb-audio.com/Cable/. VB-CABLE is donationware and is not redistributed with this repository.
3. Build the installer with `scripts\build.ps1`.
4. Run the test from a normal PowerShell:
   ```powershell
   .\tests\clean-machine\run-sandbox-test.ps1 -VbCableZip C:\path\to\VBCABLE_Driver_Pack45.zip -Visible
   ```

`-Visible` is required for phases 1 to 8. Equalizer APO's installer only works in a signed-in session, and the sandbox has one only once its window is connected.

**While it runs:**
- A Sandbox window is open for about 5 to 10 minutes.
- The mouse clicks happen inside the sandbox only. Leave the window alone until it closes.

Without `-Visible`, only phase G produces a meaningful result.
