// SPDX-License-Identifier: MIT
using System.Security.Principal;

namespace NoiseCancellingStack;

public static class Program
{
    // Exit 2 is deliberately distinct from failure: the requested operation completed as far as
    // it safely could, but an endpoint or third-party change was preserved for manual review.
    private const int ExitSuccess = 0;
    private const int ExitFailure = 1;
    private const int ExitWarnings = 2;
    // Uninstall could not restore one of this product's own values; setup keeps the manager installed.
    private const int ExitRollbackIncomplete = 3;

    public static int Main(string[] args)
    {
        var operation = args.FirstOrDefault()?.ToLowerInvariant() ?? "status";
        var quiet = args.Contains("--quiet", StringComparer.OrdinalIgnoreCase);
        using var logger = new OperationLogger(operation, quiet);

        try
        {
            EnsureAdministrator();
            if (operation == "watch")
            {
                // The long-running watcher never takes the operation lock: it would block every
                // install, repair, and uninstall. Uninstall stops it before restoring anything.
                return RawCaptureWatcher.Run(new InstallStateStore(), logger, CancellationToken.None);
            }
            using var mutex = new Mutex(initiallyOwned: true, @"Global\NoiseCancellingStack.Manager", out var ownsMutex);
            if (!ownsMutex)
            {
                throw new InvalidOperationException("Another Noise Cancelling Stack operation is already running.");
            }

            var engine = new InstallerEngine(new InstallStateStore(), logger);
            return operation switch
            {
                "install" => Report(engine.InstallOrRepair(createMaintenanceTask: true, forceAudioRestart: true), logger),
                "repair" => Report(engine.InstallOrRepair(
                    createMaintenanceTask: !args.Contains("--scheduled", StringComparer.OrdinalIgnoreCase),
                    forceAudioRestart: false), logger),
                "uninstall" => Report(engine.Uninstall(), logger),
                "status" => PrintStatus(engine.Status(), logger),
                "help" or "--help" or "-h" => PrintHelp(logger),
                _ => throw new ArgumentException($"Unknown operation: {operation}")
            };
        }
        catch (Exception ex)
        {
            logger.Write($"FAILED: {ex}");
            if (!quiet)
            {
                Console.Error.WriteLine($"See log: {logger.LogPath}");
            }
            return ExitFailure;
        }
    }

    private static void EnsureAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        if (!principal.IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new UnauthorizedAccessException("Administrator rights are required.");
        }
    }

    private static int Report(OperationReport report, OperationLogger logger)
    {
        logger.Write(
            $"Result: attached={report.Attached}, echo-cancellers-attached={report.EchoCancellersAttached}, " +
            $"echo-cancellers-removed={report.EchoCancellersRemoved}, " +
            $"already-attached={report.AlreadyAttached}, restored={report.Restored}, " +
            $"skipped={report.Skipped}, conflicts={report.Conflicts}.");
        foreach (var message in report.Messages)
        {
            logger.Write(message);
        }
        logger.Write($"Log: {logger.LogPath}");
        return report.RollbackIncomplete ? ExitRollbackIncomplete : report.HasWarnings ? ExitWarnings : ExitSuccess;
    }

    private static int PrintStatus(IReadOnlyList<EndpointSummary> endpoints, OperationLogger logger)
    {
        foreach (var endpoint in endpoints)
        {
            logger.Write(
                $"{(endpoint.EqualizerApoAttached ? "ATTACHED" : "NOT ATTACHED"),-12} " +
                $"{endpoint.SampleRate,6} Hz  " +
                $"{AudioRoutePlanner.Label(AudioRoutePlanner.Select(endpoint.SampleRate)),-11} " +
                $"{(endpoint.EchoCancellerAttached ? "AEC" : "-"),-4}" +
                $"{endpoint.DisplayName}  {endpoint.EndpointId}");
        }
        logger.Write($"Attached {endpoints.Count(item => item.EqualizerApoAttached)} of {endpoints.Count} registered capture endpoints.");
        logger.Write(
            $"Echo cancellation on {endpoints.Count(item => item.EchoCancellerAttached)} endpoint(s)" +
            (IsEchoCancellationDisabledByPolicy() ? " (disabled by policy: audio passes through unchanged)." : "."));
        using (var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, ProductConstants.RegistryView))
        {
            var applied = FilteringControl.ReadApplied(hklm);
            var desired = FilteringControl.ReadDesired(hklm);
            logger.Write($"Filtering (tray icon): {(applied ? "on" : "off")}" +
                (applied == desired ? "." : $"; turning {(desired ? "on" : "off")} once the watcher applies it."));
        }
        return ExitSuccess;
    }

    private static bool IsEchoCancellationDisabledByPolicy()
    {
        using var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, ProductConstants.RegistryView);
        using var settings = hklm.OpenSubKey(ProductConstants.SettingsRoot, writable: false);
        return settings?.GetValue(ProductConstants.DisableEchoCancellationValue) is int value && value != 0;
    }

    private static int PrintHelp(OperationLogger logger)
    {
        logger.Write("Usage: NoiseCancellingStack.Manager.exe <install|repair|status|uninstall> [--quiet]");
        return ExitSuccess;
    }
}
