# Public release checklist

This file records the deliberate steps for making the repository public. It is not an instruction to publish automatically.

## Every release (release gate)

- [ ] `scripts\build.ps1` passes: native tests, managed tests, installer build.
- [ ] Run `tests\clean-machine\run-sandbox-test.ps1 -VbCableZip <pack> -PreviousInstaller <1.2.0 setup> -Visible` against that installer and get `RESULT: ALL … CHECKS PASSED` with no phase skipped.
  - It covers: setup as SYSTEM refusing cleanly; a fresh install with the Device Selector ticking a mic and a speaker; repairs; several uninstall and reinstall cycles; Device Selector ticks and unticks.
  - It also covers the microphone choice from setup and the tray, Equalizer APO's own Benchmark parsing the per-device condition, and an upgrade over a stuck 1.2.0.
  - Endpoints are compared against the clean baseline. Unit tests cannot replace this run; 1.2.0 shipped without it.
- [ ] Commit the final docs, then run `scripts\build.ps1 -SourceBundleOnly`. This regenerates the source archives and `SHA256SUMS.txt` from the committed tree and keeps the installer that passed, byte for byte.
- [ ] Tag the commit, publish the assets, verify GitHub's digests against `SHA256SUMS.txt`, and confirm CI passes on the commit and the tag.

Untested so far: Windows 10, Windows on Arm (setup refuses it by design), NVIDIA Broadcast detection on a machine that has it, and SYSTEM deployments with Equalizer APO already installed.

## Suggested GitHub metadata

- Description: `Offline system-wide 16/48 kHz microphone noise suppression for Windows.`
- Website: leave blank unless a project site is created.
- Topics: `windows`, `audio`, `microphone`, `noise-suppression`, `rnnoise`, `webrtc`, `equalizer-apo`, `offline`

## Before changing visibility

- [ ] Review the entire README as a first-time user.
- [ ] Confirm the owner name and copyright line in `LICENSE`.
- [ ] Confirm MIT is the intended license for all project-authored contributions.
- [ ] Review `LICENSING.md` and `THIRD-PARTY-NOTICES.md`; obtain legal advice if the distribution context requires it.
- [ ] Search every tracked revision for credentials, recordings, registry exports, endpoint GUIDs, machine names, and signing keys.
- [ ] Confirm `local-migration`, `vendor`, `artifacts`, and `dist` remain ignored.
- [ ] Run the test suite and a complete release build from a clean checkout.
- [ ] Confirm native tests, the VST smoke host, dependency audit, and generated payload hash all pass.
- [ ] Run canary installs on clean Windows 10 and Windows 11 systems, including the Equalizer-APO-absent path.
- [ ] Decide whether to obtain an Authenticode certificate; if unsigned, retain the conspicuous SmartScreen warning.
- [ ] Confirm GitHub private vulnerability reporting is enabled.
- [ ] Review issue templates, contribution guidance, and the security policy.

## Proposed first public release

- [ ] Merge the reviewed `public-release-prep` branch locally.
- [ ] Push the reviewed commit only after explicit approval.
- [ ] Change repository visibility only after explicit approval.
- [ ] Build and publish v1.1.0 with the installer, project source, Equalizer APO, RNNoise, WebRTC, and Abseil corresponding source, and `SHA256SUMS.txt`.
- [ ] Verify GitHub's uploaded asset digests against the local manifest.
- [ ] Confirm CI passes on the public commit and tag.
- [ ] Test the public download instructions while signed out of GitHub.

Do not rewrite or replace existing release assets. Publish v1.1.0 as a new release after clean-machine canary testing.
