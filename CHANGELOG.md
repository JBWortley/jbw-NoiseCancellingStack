# Changelog

## 1.3.0 (2026-12-01, pre-release)

Verified on a clean Windows 11 machine (Windows Sandbox, `tests\clean-machine`): all 284 checks passed. They cover every 1.2.1 phase, plus:
- installing with a microphone unticked, which leaves its values byte-for-byte untouched;
- ticking and unticking it with the tray icon's own code, applied by the watcher;
- a Device Selector tick followed by a tray untick;
- Equalizer APO's own Benchmark evaluating the per-device condition;
- installing over a published 1.2.0 whose uninstall had stopped with "Safe rollback is incomplete".

After every uninstall, the endpoints matched their earlier state exactly.

- Added: choose which microphones are filtered.
  - **Setup** has a Microphones page listing the connected microphones, all ticked by default.
  - **The tray icon** has a Microphones menu with the same ticks. It needs no administrator rights: the background watcher applies a change within seconds and restarts Windows Audio once.
  - **An unticked microphone** gets back exactly its own settings (effects, name, raw capture).
  - **One that Equalizer APO's Device Selector attached** keeps Equalizer APO, because that attachment is the Device Selector's. Noise suppression skips it by its endpoint ID, using Equalizer APO's `deviceGuid` condition.
  - **Microphones connected later** are filtered at the next restart.
  - **The choice is stored** in `HKLM\SOFTWARE\NoiseCancellingStack\UserControl\ExcludedMicrophones`, and the applied list in `AppliedExcludedMicrophones`.
- Equalizer APO's Device Selector edits the same choice. Unticking a filtered microphone there shows it unticked in setup and the tray. Ticking it there again filters it.
- Fixed: after a microphone was unticked in Equalizer APO's Device Selector, the next setup left it unfiltered, and only a second setup filtered it. One run now always ends in the chosen state.
- A silent setup keeps the recorded choice. `/EXCLUDEMICROPHONES={id};{id}` sets it for a deployment.
- Install, repair and uninstall wait up to two minutes for another operation (such as the watcher applying a tray choice) instead of failing at once.
- `Microphone status` lists the microphones chosen to stay unfiltered.

## 1.2.1 (2026-12-01, pre-release)

Verified on a clean Windows 11 machine (Windows Sandbox, `tests\clean-machine`): all 134 checks passed for the staff path, Equalizer APO's Device Selector tick and untick, and three uninstall/reinstall cycles. After the final uninstall, the endpoints matched their state before the reinstall exactly.

- Fixed: a microphone ticked in Equalizer APO's Device Selector, which Equalizer APO's own installer always opens, was not labelled FILTERED, kept advertising raw capture (so Chromium-based call apps bypassed its filters), and got echo cancellation only in some cases. Such microphones are now tracked like every other filtered microphone. The record never owns an Equalizer APO value and is released if Equalizer APO is taken off the microphone.
- Fixed: Equalizer APO's untouched demo configuration (−6 dB preamp, bass-boost include, flat graphic EQ) stayed active beside the managed block. It made microphones quieter and changed any speaker ticked in the Device Selector. Setup now replaces it, after backing it up, and keeps a configuration the user edited.
- Fixed: uninstall was cancelled whenever another program, typically Equalizer APO's Device Selector, had changed a microphone setting after installation. It now leaves those settings as they are, reports them, removes any remaining reference to the echo canceller, archives the journal with the backups, and finishes. It stops (exit code 3) only if one of this product's own values cannot be restored.
- Uninstall also stops, keeping the repair tools and journal, when the manager crashes or returns a code it never uses; previously only exit code 1 stopped it.
- Setup refuses (exit code 7, nothing changed) to install Equalizer APO from session 0, such as a SYSTEM deployment through Intune or SCCM. Equalizer APO's installer cannot run there: its Device Selector closes at once, and its update checker waits forever on an error box nobody can see. With Equalizer APO already installed, its installer never runs and the check does not apply.
- Setup and uninstall write the manager's exit code to their `/LOG` file, and every dialog except the interactive NVIDIA Broadcast question honours `/SUPPRESSMSGBOXES`, so an unattended deployment never waits on a hidden message box.
- Setup explains Equalizer APO's Device Selector before it opens: tick nothing and click Cancel (its OK button stays disabled until something is ticked, which led people to tick devices just to close it), and keep speakers unticked.
- Equalizer APO's Device Selector is respected after installation, with no conflict reported:
  - Reinstalling Equalizer APO on a managed microphone hands that attachment to it, and the microphone stays filtered.
  - Unticking a microphone leaves it unfiltered on later repairs.
  - Ticking it again, or running the installer again, filters it again.
- Virtual microphones of NVIDIA Broadcast, RTX Voice and Krisp are left alone.
- An unreadable journal no longer blocks install, repair or uninstall. It is set aside with the backups, and uninstall still sweeps echo-canceller references and FILTERED names.
- The uninstaller removes leftover echo-canceller references itself, even if the manager is missing. Restarts Windows Audio when it removed any. Deletes files still loaded at the next restart.
- Setup refuses Windows on Arm, whose audio engine cannot load the x64 effects. Allows one setup at a time. Turns off the update check of an Equalizer APO it installed. Accepts later Equalizer APO 1.4 releases instead of requiring exactly 1.4.2.
- Setup warns before installing when it finds NVIDIA Broadcast (its uninstall entry, its program, or its virtual microphone). The stack also filters Broadcast's virtual microphone, so running both can process speech more than once: double suppression, metallic speech, lost quiet syllables, and added latency. Setup can be cancelled at the warning; a silent setup only logs it. The README's "Running alongside NVIDIA Broadcast" section explains the options, including turning **Filter microphones** off from the tray icon.

## 1.2.0 (2026-11-26, pre-release)

- Added Windows 11 acoustic echo cancellation: a project-built capture mode effect (MFX) runs WebRTC AEC3 against the speaker reference that Windows supplies, before Equalizer APO's noise suppression.
- The echo canceller is attached automatically only on Windows 11 (build 22000+), only to modern endpoints whose MFX slot, MFX mode list, and composite MFX list are unused, and never to headset, handset, or combined hands-free microphones. Existing driver effects are never displaced.
- It is registered for the default processing mode only, matching Equalizer APO, so it never makes a new processing mode (such as Communications) available.
- Echo cancellation adds a fixed latency of about 9 ms at 48 kHz (8 ms at 16 kHz), reported to Windows. On failure it switches to delayed dry audio so the latency never changes mid-stream.
- WebRTC's ~80 Hz high-pass filter applies while echo cancellation is attached, and 48 kHz streams are attenuated above about 19 kHz.
- `DisableEchoCancellation` (HKLM\SOFTWARE\NoiseCancellingStack, DWORD 1) turns it into unchanged pass-through without uninstalling.
- Upgrades add echo cancellation to already-managed microphones through a write-ahead journal entry; older journals remain valid.
- Microphones where Equalizer APO was attached before the stack was installed also receive the echo canceller when Equalizer APO occupies only their SFX slot. They are journaled as echo-canceller-only records that own just the MFX value and MFX mode list, so uninstall never touches their Equalizer APO setup.
- Filtered microphones are renamed `… FILTERED` and no longer advertise raw capture, so Chromium-based call apps (Teams, Discord, browsers, Electron apps such as WD Studio), which request raw streams that skip all system effects, receive the filtered signal. A new SYSTEM watcher task keeps raw capture disabled when Windows rebuilds a microphone after a replug or boot. Both values are journaled and restored on uninstall.
- Added a tray icon (`NoiseCancellingStack.Tray.exe`, plain Win32, unelevated) with **Filter microphones**, **Start with Windows**, and **Close**. Turning filtering off swaps the managed Equalizer APO include for a pass-through file, makes the echo canceller pass audio through, and restores the microphones' names and raw capture; turning it on reverses that. The icon writes one user-writable switch and the SYSTEM watcher applies it, then restarts Windows Audio once.
- Setup moves loaded payload DLLs aside before copying their replacements, so upgrading while microphones are in use no longer depends on Windows Audio releasing the files; the old copies are deleted once unloaded.
- Repair validates the echo canceller's SHA-256 digest and synthetic self-test before any mutation, on every Windows version.
- Applications keep their own echo cancellation; the stack does not advertise its effect to them. If speech is clipped during double talk, disable one layer.

## 1.1.0 (unreleased)

- Added a hardware-vendor-agnostic WebRTC APM noise-suppression path for exactly 16 kHz capture streams, including Logitech C920 and Bluetooth hands-free use cases.
- Kept exactly 48 kHz streams on RNNoise and all other sample rates on unchanged pass-through.
- Added a fixed 10 ms delay to the 16 kHz processor so arbitrary host block sizes remain ordered and failure can switch to delayed dry audio safely.
- Added pre-mutation checksum and synthetic self-test validation for both native payloads, plus hidden SYSTEM startup repair using the existing one-minute boot trigger.
- Added pinned WebRTC, Abseil, Meson, Ninja, FST, license, patent, and corresponding-source packaging.
- Upgrade repairs now stamp the durable state journal with the installed product version.
- Explicit installer runs now restart Windows Audio even when only plug-in payloads changed; unchanged manual and scheduled repairs remain non-disruptive.
- Applications with their own filtering can cause double suppression; disable one layer if speech sounds metallic, pumps, or loses quiet syllables.

## 1.0.1 (unreleased)

- Prepared the repository for public review with a use-case-focused README and contribution guidance.
- Licensed project-authored code under MIT with an explicit attribution notice.
- Separated the project's MIT license from the bundled GPL-2.0 and GPL-3.0 component obligations.
- Added SPDX identifiers and commentary around elevated, transactional, and rollback-sensitive code.
- Added no functional audio, endpoint-registration, or rollback behavior changes.

## 1.0.0

- First redistributable offline installer.
- Capture-only RNNoise v1.10 filtering at 48 kHz through Equalizer APO 1.4.2.
- Automatic registration of all known capture endpoints with original APO chaining.
- Write-ahead state, full backups, conflict-aware uninstall, and startup repair.
- Pinned upstream hashes and corresponding-source release assets.
