// SPDX-License-Identifier: MIT
using Microsoft.Win32;

namespace NoiseCancellingStack;

public sealed class InstallerEngine
{
    // This class is the transaction coordinator. File/config work happens before endpoint work,
    // while EndpointRegistry owns the finer-grained write-ahead journal for each registry change.
    private readonly InstallStateStore stateStore;
    private readonly OperationLogger logger;

    public InstallerEngine(InstallStateStore stateStore, OperationLogger logger)
    {
        this.stateStore = stateStore;
        this.logger = logger;
    }

    /// <param name="chosenExclusions">
    /// The microphones the user chose in setup to leave unfiltered (an empty list filters every
    /// microphone), or null to keep the recorded choice.
    /// </param>
    public OperationReport InstallOrRepair(
        bool createMaintenanceTask,
        bool forceAudioRestart,
        IReadOnlyList<string>? chosenExclusions = null)
    {
        ValidatePlatformAndEqualizerApo();
        var payloads = new PayloadValidator(NativeSelfTestProbe.WebRtcPlugin, NativeSelfTestProbe.EchoCanceller);
        payloads.Validate(
            ProductConstants.MonoPluginPath,
            ProductConstants.RnNoisePluginSha256,
            ProductConstants.WebRtcPluginPath,
            GeneratedPayloadHashes.WebRtcApmPluginSha256);
        payloads.ValidateEchoCanceller(ProductConstants.EchoCancellerPath, GeneratedPayloadHashes.EchoCancellerApoSha256);
        var state = LoadOrSetAside(out _);
        var configDirectory = GetEqualizerApoConfigDirectory();
        // A nonempty journal can drive elevated registry restoration. Only accept one when the
        // protected Equalizer APO config proves that a prior managed installation created it.
        if (state.Endpoints.Count > 0
            && !ConfigManager.IsTrustedManagedInstallation(
                configDirectory,
                ProductConstants.MonoPluginPath,
                ProductConstants.WebRtcPluginPath))
        {
            throw new InvalidDataException(
                "A nonempty state journal exists without its trusted managed Equalizer APO configuration. " +
                "Refusing to apply pre-staged registry data; consult the recovery backups.");
        }
        SafetyBackup.Create("install-repair", configDirectory, logger);
        FilteringControl.EnsureUserControlKey(logger);
        bool filteringEnabled;
        IReadOnlyList<string> excludedBefore;
        using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, ProductConstants.RegistryView))
        {
            // Repair keeps whatever the tray icon last applied; the watcher applies any newer choice.
            filteringEnabled = FilteringControl.ReadApplied(hklm);
            if (chosenExclusions is not null)
            {
                MicrophoneChoice.WriteDesired(hklm, chosenExclusions);
                logger.Write(chosenExclusions.Count == 0
                    ? "Setup chose every microphone for filtering."
                    : $"Setup chose {chosenExclusions.Count} microphone(s) to leave unfiltered: {string.Join(", ", chosenExclusions)}");
            }
            excludedBefore = MicrophoneChoice.ReadApplied(hklm) ?? [];
        }

        var report = new OperationReport
        {
            ConfigChanged = ConfigManager.Install(
                configDirectory,
                ProductConstants.MonoPluginPath,
                ProductConstants.WebRtcPluginPath,
                ProductConstants.BackupDirectory,
                logger,
                filteringEnabled,
                excludedBefore)
        };
        state.ConfigInstalled = true;
        state.EqualizerApoConfigPath = configDirectory;
        stateStore.Save(state);

        // Setup (an explicit install) makes every microphone match the recorded choice; a repair
        // also takes a Device Selector untick as the user's choice.
        var endpointReport = new EndpointRegistry(stateStore, logger).AttachAll(state, explicitChoice: forceAudioRestart);
        Merge(report, endpointReport);
        stateStore.Save(state);

        // The endpoint pass applies the choice (and Device Selector edits to it); the noise
        // suppression block must skip exactly the microphones it left unfiltered.
        using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, ProductConstants.RegistryView))
        {
            var excludedNow = MicrophoneChoice.ReadApplied(hklm) ?? [];
            if (!excludedNow.SequenceEqual(excludedBefore, StringComparer.Ordinal))
            {
                report.ConfigChanged |= ConfigManager.SetFiltering(
                    configDirectory,
                    ProductConstants.MonoPluginPath,
                    ProductConstants.WebRtcPluginPath,
                    filteringEnabled,
                    excludedNow,
                    logger);
            }
        }

        if (createMaintenanceTask)
        {
            try
            {
                MaintenanceTask.Create(Environment.ProcessPath ?? throw new InvalidOperationException("Process path is unavailable."), logger);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                report.Skipped++;
                report.Messages.Add($"Could not register maintenance task: {ex.Message}");
                logger.Write(report.Messages[^1]);
            }
        }

        if (ShouldRestartAudio(forceAudioRestart, report))
        {
            TryRestartAudio(report);
        }

        return report;
    }

    public OperationReport Uninstall()
    {
        var state = LoadOrSetAside(out var journalSetAside);
        var configDirectory = TryGetEqualizerApoConfigDirectory();
        if (configDirectory is not null
            && state.EqualizerApoConfigPath is not null
            && !string.Equals(
                Path.GetFullPath(configDirectory).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(state.EqualizerApoConfigPath).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
        {
            logger.Write("Ignored a stale configuration path in the state file; the current Equalizer APO registry path is authoritative.");
        }
        SafetyBackup.Create("uninstall", configDirectory, logger);
        // The watcher would otherwise re-disable raw capture that rollback has just restored.
        MaintenanceTask.StopWatcher(logger);

        var registry = new EndpointRegistry(stateStore, logger);
        var report = registry.DetachOwned(state);
        // Keep the executable, config, and task available only when one of our own values could not
        // be restored. Removing them then would strand the recovery journal.
        if (report.RollbackIncomplete)
        {
            logger.Write(
                "Rollback was incomplete, so the managed configuration and maintenance task were retained for recovery.");
            if (report.Restored > 0)
            {
                TryRestartAudio(report);
            }
            return report;
        }
        if (report.Conflicts > 0)
        {
            // Values another program changed after installation (typically Equalizer APO's Device
            // Selector) are theirs now. They were left as they are; that must not trap the user in
            // an installation they cannot remove.
            logger.Write("Settings changed by other programs were left as they are; finishing the uninstall.");
        }

        // No microphone may keep pointing at the echo canceller once its class is unregistered, and
        // none keeps a FILTERED name no record restored (an unreadable journal leaves no records).
        var swept = registry.RemoveDanglingEchoCancellerReferences(report);
        swept += registry.RemoveLeftoverFilteredLabels(report);
        if (report.RollbackIncomplete)
        {
            return report;
        }
        if (journalSetAside)
        {
            report.Messages.Add("The installation journal was unreadable; only safety sweeps were possible. See the backups.");
        }

        if (!string.IsNullOrWhiteSpace(configDirectory))
        {
            report.ConfigChanged = ConfigManager.Uninstall(
                configDirectory,
                ProductConstants.MonoPluginPath,
                ProductConstants.WebRtcPluginPath,
                logger);
        }
        state.ConfigInstalled = false;
        // The microphone choice goes with the installation (its registry values are removed below),
        // so a later installation starts from every microphone filtered.
        state.ReleasedEndpoints.Clear();
        state.ReleasedWithEqualizerApo.Clear();
        if (state.Endpoints.Count > 0)
        {
            // Records for endpoints another program took over: keep them with the backups for
            // reference, but out of the way so a later installation starts from a clean journal.
            var archived = stateStore.Archive(ProductConstants.BackupDirectory);
            logger.Write($"Archived the journal of endpoints other programs changed: {archived}");
        }
        else
        {
            stateStore.Save(state);
        }
        FilteringControl.Remove(logger);

        try
        {
            MaintenanceTask.Delete(logger);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            report.Skipped++;
            report.Messages.Add($"Could not delete maintenance task: {ex.Message}");
        }

        // Restart so Windows Audio unloads the echo canceller before setup deletes its file.
        if (report.ConfigChanged || report.Restored > 0 || swept > 0)
        {
            TryRestartAudio(report);
        }

        return report;
    }

    // A journal that cannot be read must not block install, repair or uninstall forever. It is never
    // trusted either: it is moved to the backups untouched and work continues from an empty journal.
    private InstallState LoadOrSetAside(out bool setAside)
    {
        try
        {
            setAside = false;
            return stateStore.Load();
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        {
            var archived = stateStore.Archive(ProductConstants.BackupDirectory, "unreadable");
            logger.Write($"The installation journal could not be read ({ex.Message}); moved it to {archived} and continued without it.");
            setAside = true;
            return new InstallState();
        }
    }

    public IReadOnlyList<EndpointSummary> Status() => new EndpointRegistry(stateStore, logger).List();

    internal static bool ShouldRestartAudio(bool forceAudioRestart, OperationReport report) =>
        forceAudioRestart || report.ConfigChanged || report.Attached > 0 || report.Released > 0
        || report.EchoCancellersAttached > 0 || report.EchoCancellersRemoved > 0;

    private void ValidatePlatformAndEqualizerApo()
    {
        // Windows on Arm runs this x64 manager under emulation, but its audio engine is Arm64 and can
        // never load the x64 Equalizer APO, plug-ins, or echo canceller.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10)
            || !Environment.Is64BitProcess
            || System.Runtime.InteropServices.RuntimeInformation.OSArchitecture != System.Runtime.InteropServices.Architecture.X64)
        {
            throw new PlatformNotSupportedException("Windows 10/11 on an x64 (Intel or AMD) processor is required.");
        }

        var installedVersion = GetInstalledEqualizerApoVersion();
        if (!EndpointPlanner.IsCompatibleEqualizerApoVersion(installedVersion))
        {
            throw new InvalidOperationException(
                $"Equalizer APO {ProductConstants.EqualizerApoVersion} or a later 1.4 release is required; found {installedVersion ?? "none"}.");
        }
    }

    private static string? GetInstalledEqualizerApoVersion()
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, ProductConstants.RegistryView);
        using var uninstall = hklm.OpenSubKey(
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\EqualizerAPO",
            writable: false);
        return uninstall?.GetValue("DisplayVersion") as string;
    }

    private static string GetEqualizerApoConfigDirectory() =>
        TryGetEqualizerApoConfigDirectory()
        ?? throw new InvalidOperationException("Equalizer APO ConfigPath is missing from the registry.");

    internal static string? TryGetEqualizerApoConfigDirectory()
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, ProductConstants.RegistryView);
        using var product = hklm.OpenSubKey(ProductConstants.EqualizerApoRoot, writable: false);
        return product?.GetValue("ConfigPath") as string;
    }

    private void TryRestartAudio(OperationReport report)
    {
        try
        {
            AudioService.Restart(logger);
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or System.ServiceProcess.TimeoutException
            or System.ComponentModel.Win32Exception)
        {
            report.Skipped++;
            report.Messages.Add($"Windows Audio could not be restarted; reboot to apply changes: {ex.Message}");
            logger.Write(report.Messages[^1]);
        }
    }

    private static void Merge(OperationReport target, OperationReport source)
    {
        target.Attached += source.Attached;
        target.EchoCancellersAttached += source.EchoCancellersAttached;
        target.EchoCancellersRemoved += source.EchoCancellersRemoved;
        target.AlreadyAttached += source.AlreadyAttached;
        target.Released += source.Released;
        target.Restored += source.Restored;
        target.Skipped += source.Skipped;
        target.Conflicts += source.Conflicts;
        target.Messages.AddRange(source.Messages);
    }
}
