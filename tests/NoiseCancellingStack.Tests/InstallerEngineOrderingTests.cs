// SPDX-License-Identifier: MIT
using Xunit;

namespace NoiseCancellingStack.Tests;

public sealed class InstallerEngineOrderingTests
{
    [Theory]
    [InlineData(true, false, 0, true)]
    [InlineData(false, true, 0, true)]
    [InlineData(false, false, 1, true)]
    [InlineData(false, false, 0, false)]
    public void ShouldRestartAudio_CoversPayloadReplacementAndManagedMutations(
        bool forceAudioRestart,
        bool configChanged,
        int attached,
        bool expected)
    {
        var report = new OperationReport
        {
            ConfigChanged = configChanged,
            Attached = attached
        };

        Assert.Equal(expected, InstallerEngine.ShouldRestartAudio(forceAudioRestart, report));
    }

    [Fact]
    public void ShouldRestartAudio_WhenOnlyAnEchoCancellerWasAttached()
    {
        // Upgrading an already-managed microphone attaches only the echo canceller; Windows Audio
        // must restart so the engine builds the new capture graph.
        var report = new OperationReport { EchoCancellersAttached = 1 };
        Assert.True(InstallerEngine.ShouldRestartAudio(forceAudioRestart: false, report));
    }

    [Fact]
    public void ShouldRestartAudio_WhenAnUnregisteredEchoCancellerWasDetached()
    {
        var report = new OperationReport { EchoCancellersRemoved = 1 };
        Assert.True(InstallerEngine.ShouldRestartAudio(forceAudioRestart: false, report));
    }

    [Fact]
    public void Program_ForcesRestartOnlyForExplicitInstall()
    {
        var sourcePath = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "NoiseCancellingStack.Manager",
            "Program.cs");
        var source = string.Concat(File.ReadAllText(sourcePath).Where(character => !char.IsWhiteSpace(character)));

        Assert.Contains(
            "\"install\"=>Report(engine.InstallOrRepair(createMaintenanceTask:true,forceAudioRestart:true,chosenExclusions:ReadChosenExclusions(args)),logger)",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"repair\"=>Report(engine.InstallOrRepair(createMaintenanceTask:!args.Contains(\"--scheduled\",StringComparer.OrdinalIgnoreCase),forceAudioRestart:false),logger)",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void InstallOrRepair_ValidatesPayloadsBeforeAnyMutation()
    {
        var sourcePath = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "NoiseCancellingStack.Manager",
            "InstallerEngine.cs");
        var source = File.ReadAllText(sourcePath);
        var methodStart = source.IndexOf(
            "public OperationReport InstallOrRepair",
            StringComparison.Ordinal);
        var methodEnd = source.IndexOf(
            "public OperationReport Uninstall",
            methodStart,
            StringComparison.Ordinal);
        Assert.True(methodStart >= 0 && methodEnd > methodStart);
        var method = source[methodStart..methodEnd];
        Assert.True(method.IndexOf("PayloadValidator", StringComparison.Ordinal) >= 0, "InstallOrRepair must invoke PayloadValidator.");
        Assert.True(method.IndexOf("ValidateEchoCanceller", StringComparison.Ordinal) >= 0, "InstallOrRepair must validate the echo canceller.");
        var validation = Math.Max(
            method.IndexOf("PayloadValidator", StringComparison.Ordinal),
            method.IndexOf("ValidateEchoCanceller", StringComparison.Ordinal));

        foreach (var mutation in new[]
        {
            "SafetyBackup.Create",
            "ConfigManager.Install",
            "stateStore.Save",
            "AttachAll",
            "TryRestartAudio"
        })
        {
            var mutationIndex = method.IndexOf(mutation, StringComparison.Ordinal);
            Assert.True(mutationIndex >= 0, $"Expected mutation call was not found: {mutation}");
            Assert.True(validation < mutationIndex, $"Payload validation must precede {mutation}.");
        }
    }

    [Fact]
    public void Uninstall_StopsOnlyForOurOwnUnrestorableValuesAndClearsEchoCancellerReferencesFirst()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "NoiseCancellingStack.Manager", "InstallerEngine.cs"));
        var method = source[source.IndexOf("public OperationReport Uninstall", StringComparison.Ordinal)..];
        method = method[..method.IndexOf("public IReadOnlyList<EndpointSummary> Status", StringComparison.Ordinal)];

        // Conflicts (settings another program changed) must not keep the user from uninstalling.
        Assert.Contains("if (report.RollbackIncomplete)", method, StringComparison.Ordinal);
        Assert.DoesNotContain("if (report.HasWarnings)", method, StringComparison.Ordinal);

        var sweep = method.IndexOf("RemoveDanglingEchoCancellerReferences", StringComparison.Ordinal);
        Assert.True(sweep > method.IndexOf("DetachOwned", StringComparison.Ordinal));
        Assert.True(sweep < method.IndexOf("ConfigManager.Uninstall", StringComparison.Ordinal));
        Assert.True(sweep < method.IndexOf("MaintenanceTask.Delete", StringComparison.Ordinal));
        Assert.Contains("stateStore.Archive(ProductConstants.BackupDirectory)", method, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "NoiseCancellingStack.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName
            ?? throw new DirectoryNotFoundException("Could not locate the repository root.");
    }
}
