# Safety invariants

- Never touch render/playback endpoints.
- Never load any processor outside the capture stage. The echo canceller receives the speaker reference only from Windows' AEC framework; it never opens render endpoints or loopback streams itself.
- Route exactly 48 kHz exclusively to RNNoise and exactly 16 kHz exclusively to WebRTC APM.
- Keep every unsupported sample rate on unchanged pass-through.
- Keep the WebRTC processor's fixed 10 ms delay and permanent-instance delayed-dry failure path.
- Keep the echo canceller's fixed AEC3 pipeline delay (reported through GetLatency) and its delayed-dry failure path; an unsupported format or mode passes audio through unchanged.
- Never take OS locks, wait, or allocate in either real-time callback: the loopback callback only writes a lock-free ring, and only the capture callback calls WebRTC (enforced by the pinned single-thread capture and render patches and by tests).
- Attach the echo canceller only on Windows 11, only after its COM and APO registration is verified at the installed path, and only to an unused MFX slot (no MFX value, MFX mode list, or composite MFX). Never displace a driver mode effect, and skip headset, handset, and combined hands-free endpoints. If repair finds the registration gone, it detaches the echo canceller (journaled) rather than leave an MFX slot naming a class Windows cannot create.
- On a microphone where Equalizer APO was attached by an earlier installation, add the echo canceller only when Equalizer APO occupies the SFX slot and no other slot, and journal and restore only the MFX value and MFX mode list. Never modify that endpoint's Equalizer APO values or child record.
- In an endpoint's Properties key, change only its device description (to append ` FILTERED`) and RawProcessingSupported (to disable raw capture), only while noise suppression applies to it, and only after journaling both values. Restore each only while it still holds our value; a value changed by the user or a driver is released, never overwritten.
- The background watcher re-disables raw capture that the journal records as disabled and that Windows has reset to the driver's original value. Its only other actions apply the tray icon's two choices: the filtering switch (below), and a changed microphone choice, which it applies by running an ordinary repair.
  - It runs that repair only when it gets the operation lock without waiting. Otherwise the running operation applies the choice, or a later pass retries it.
  - After a failure it backs off from 1 to 60 minutes.
  - It never holds the lock while idle, and uninstall stops it before restoring anything.
- The only machine state a standard user can change is two values under `HKLM\SOFTWARE\NoiseCancellingStack\UserControl`. The key has an explicit, non-inherited ACL granting Users query, set-value and notify rights only.
  - `ExcludedMicrophones`: install and repair accept only braced-GUID entries naming capture endpoints, and leave such a microphone exactly as it was, our values restored. The list can only stop or restore filtering, never write anything else. A damaged value excludes nothing.
  - `FilteringEnabled`: the watcher reads it as a DWORD (anything but 0 means on), and acting on it only switches between the two managed include variants, the echo canceller's pass-through, and the journaled name and raw-capture values. It never touches a hand-edited include file or a value someone else changed, and it spaces audio restarts at least 3 s apart.
- The tray icon never runs elevated and never changes filtering itself.
- Register the echo canceller for the default processing mode only, so no new processing mode becomes available beside Equalizer APO's default-mode stream effect.
- Journal the MFX value and MFX mode list before writing them; restore both conflict-aware during uninstall.
- Never mutate configuration or endpoint state before all three payload hashes and both native synthetic self-tests (WebRTC APM and echo canceller) pass.
- Never replace an existing Equalizer APO version with a different version.
- Never overwrite the user's Equalizer APO configuration; use a marked include block.
- Never mutate endpoint registry values before a write-ahead state record and full registry export exist.
- Never discard existing driver APO GUIDs; preserve them as Equalizer APO child effects.
- Never restore over a value changed after installation; report a conflict instead.
- Never delete local backups automatically.
- Never uninstall Equalizer APO automatically.
- Never download code on a coworker's machine; the release installer is offline.
- Never trust a nonempty pre-existing state journal unless the protected Equalizer APO configuration proves it belongs to an earlier installation.
- Never remove the manager unless its rollback reported success (exit code 0 or 2). Exit code 1, 3, or any code it never returns (a crash) cancels the uninstall and keeps the manager and journal for repair.
- Never remove the manager while one of this product's own values could not be restored (exit code 3). A value another program changed after installation is preserved and reported, and does not block uninstall. Before the echo canceller is unregistered, remove any MFX value that still names its CLSID. Archive the journal of preserved endpoints with the backups so a later installation starts clean.
- Never let Equalizer APO's shipped demo configuration (−6 dB preamp, bass-boost include) stay active beside the managed block: replace it when it is byte-for-byte untouched, after backing it up, and keep any configuration the user edited.
- Treat microphones attached by Equalizer APO's Device Selector like every other filtered microphone (FILTERED name, raw capture off, echo canceller where eligible), through records that never own an Equalizer APO value.
- Never fight Equalizer APO's Device Selector. If it reinstalls Equalizer APO on a managed microphone, that attachment becomes its own: the record is converted to one that owns only our values, with no conflict. If it takes Equalizer APO off a microphone, restore what is still ours, record the microphone as left unfiltered in the user's choice, and do not attach it again on repair. Ticking it again in the Device Selector, the tray icon or setup filters it again, and so does setup while the choice still says to filter it.
- A microphone the user leaves unfiltered gets back every value we own. Equalizer APO attached by the Device Selector stays on it, because it is not ours. The managed noise-suppression block skips it by a `deviceGuid` condition, which the clean-machine test verifies with Equalizer APO's own Benchmark.
- Uninstall removes the microphone choice with the installation, so a later installation starts from every microphone filtered.
- Leave other noise-removal apps' virtual microphones (NVIDIA Broadcast, RTX Voice, Krisp) alone.
- Never let an unreadable journal block install, repair, or uninstall. Never trust it either: move it to the backups and continue from an empty journal.
- Install only on x64 Windows. Windows on Arm cannot load the x64 effects into its audio engine.
- Accept Equalizer APO 1.4.2 and later 1.4 releases. Turn off Equalizer APO's update check when setup installed Equalizer APO.
- Allow one setup or uninstall at a time (SetupMutex).
- Never start Equalizer APO's installer from session 0 (SYSTEM or service deployments), where its windows cannot be answered and it hangs. Refuse before changing anything.
- Never let an unattended run wait on a dialog: every message box except the interactive NVIDIA Broadcast question honours `/SUPPRESSMSGBOXES`, and the manager's exit codes go to the setup log.

Known boundary: an endpoint that denies the documented registry write is skipped and reported. The manager does not seize ownership or broaden its ACL. This is safer than forcing installation at the cost of not supporting every vendor driver.

Application-specific processing is outside this stack's control. Enabling suppression in both this system-wide stack and an application can cause double suppression; users should disable one layer if speech quality degrades. Shared-mode applications that disable system effects, WASAPI exclusive mode, and ASIO bypass the APO path. Raw-mode capture is closed on filtered microphones by no longer advertising it; between Windows rebuilding a microphone (replug, boot) and the watcher reacting, an application that opens it can still obtain a raw stream.

Known boundary: the virtual microphones of other noise-removal apps (NVIDIA Broadcast, RTX Voice, Krisp) are left alone. The physical microphone feeding them is still filtered, so speech can pass through both products' suppression. Setup detects NVIDIA Broadcast and warns (a silent setup only logs it) but changes nothing; users should run one or the other, or turn filtering off from the tray icon.
