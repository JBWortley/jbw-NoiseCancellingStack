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
- **7.** Reinstall. Uninstall forgot the untick, so the manager filters the microphone itself this time.
- **8.** Uninstall.
  - Checks: the endpoints match the state just before phase 7 exactly, and match the clean baseline.

**Choosing microphones (1.3.0):**
- **9.** Install with the microphone unticked, through `/EXCLUDEMICROPHONES`, the same code path as setup's Microphones page.
  - Checks: the microphone is untouched, and its values match those from before the install exactly. The choice is recorded where the tray icon reads it. Noise suppression skips the microphone by its GUID.
- **10.** Tick it in the tray icon. This runs the tray's own code through its `--toggle-microphone` hook.
  - Checks: standard users may write the choice, the watcher applies it within 3 minutes, and the microphone is filtered. The tray's own listing (`--list-microphones`) shows it ticked under the right endpoint ID.
- **11.** Untick it in the tray icon.
  - Checks: the microphone's values match those from before phase 9 exactly, and a repair leaves it alone.
- **12.** Tick it in the Device Selector, then repair.
  - Checks: the microphone is filtered and the tray shows it ticked.
  - Then it is unticked in the tray. Checks: Equalizer APO stays on it (that attachment is the Device Selector's), our values are gone, noise suppression skips it, and a repair does not take it back.
- **13.** Uninstall, then untick everything in the Device Selector.
  - Checks: the endpoints match the clean baseline.
- **14.** Equalizer APO's own `Benchmark.exe` runs the per-device condition the managed file uses.
  - Checks: an excluded device is skipped (GUID given in upper case), every other device is processed, and Equalizer APO reports no parse error, including for the real managed file. A parse error would make Equalizer APO skip filtering for every microphone, so this check guards against that.

**Upgrade from a stuck 1.2.0 (with `-PreviousInstaller`):**
- **15.** Install the published 1.2.0. Then another program changes a microphone effect value. 1.2.0's uninstall stops with "Safe rollback is incomplete", the dead end staff hit.
  - Then this version is installed over it. Checks: the microphone is filtered and the other program's value is kept.
  - Then repair and uninstall. Checks: the endpoints match their state before 1.2.0, once the other program's value is removed.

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
4. Download `NoiseCancellingStack-Setup-1.2.0.exe` from the v1.2.0 release, for phase 15. The script checks it against the published SHA-256.
5. Run the test from a normal PowerShell:
   ```powershell
   .\tests\clean-machine\run-sandbox-test.ps1 -VbCableZip C:\path\to\VBCABLE_Driver_Pack45.zip -PreviousInstaller C:\path\to\NoiseCancellingStack-Setup-1.2.0.exe -Visible
   ```

`-Visible` is required for phases 1 to 15. Equalizer APO's installer only works in a signed-in session, and the sandbox has one only once its window is connected. Without `-PreviousInstaller`, phase 15 is skipped and the `RESULT:` line says so. A release needs it.

**While it runs:**
- A Sandbox window is open for about 15 to 25 minutes.
- The mouse clicks happen inside the sandbox only. Leave the window alone until it closes.

Without `-Visible`, only phase G produces a meaningful result.
