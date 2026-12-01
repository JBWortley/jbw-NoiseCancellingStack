// SPDX-License-Identifier: MIT
using Xunit;

namespace NoiseCancellingStack.Tests;

public sealed class ConfigManagerTests
{
    private const string RnNoisePlugin = @"C:\Program Files\NoiseCancellingStack\plugins\rnnoise_mono.dll";
    private const string WebRtcPlugin = @"C:\Program Files\NoiseCancellingStack\plugins\webrtc_apm_16k.dll";

    [Fact]
    public void BuildManagedConfig_RoutesCaptureRatesToExclusiveProcessors()
    {
        var config = ConfigManager.BuildManagedConfig(RnNoisePlugin, WebRtcPlugin)
            .Replace("\r\n", "\n", StringComparison.Ordinal);

        const string expectedRouting = """
            If: stage == "capture"
                If: sampleRate == 48000
                    Channel: all
                    VSTPlugin: Library "C:\Program Files\NoiseCancellingStack\plugins\rnnoise_mono.dll"
                EndIf:
                If: sampleRate == 16000
                    Channel: all
                    VSTPlugin: Library "C:\Program Files\NoiseCancellingStack\plugins\webrtc_apm_16k.dll"
                EndIf:
            EndIf:
            """;

        Assert.Contains(expectedRouting.Replace("\r\n", "\n", StringComparison.Ordinal), config, StringComparison.Ordinal);
        Assert.Equal(1, Count(config, RnNoisePlugin));
        Assert.Equal(1, Count(config, WebRtcPlugin));
        Assert.DoesNotContain("sampleRate == 8000", config, StringComparison.Ordinal);
        Assert.DoesNotContain("sampleRate == 44100", config, StringComparison.Ordinal);
        Assert.DoesNotContain("post-mix", config, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildManagedConfig_RejectsInjectionInEitherPath()
    {
        Assert.Throws<ArgumentException>(() => ConfigManager.BuildManagedConfig("rnnoise.dll\r\nPreamp: 20 dB", WebRtcPlugin));
        Assert.Throws<ArgumentException>(() => ConfigManager.BuildManagedConfig(RnNoisePlugin, "webrtc.dll\nInclude: hostile.txt"));
    }

    [Fact]
    public void StripManagedBlock_PreservesUserConfiguration()
    {
        var input = string.Join("\n",
        [
            "Preamp: -3 dB",
            string.Empty,
            ConfigManager.BeginMarker,
            $"Include: {ConfigManager.ManagedFileName}",
            ConfigManager.EndMarker,
            string.Empty,
            "Filter: ON HP Fc 80 Hz",
            string.Empty
        ]);

        var result = ConfigManager.StripManagedBlock(input).Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Equal("Preamp: -3 dB\n\nFilter: ON HP Fc 80 Hz\n", result);
    }

    [Fact]
    public void StripManagedBlock_IsIdempotent()
    {
        const string input = "Preamp: -3 dB\n";
        Assert.Equal(ConfigManager.StripManagedBlock(input), ConfigManager.StripManagedBlock(ConfigManager.StripManagedBlock(input)));
    }

    [Fact]
    public void IsKnownLegacyOnlyConfig_RecognizesMigratedPrototype()
    {
        const string legacy = """
            # Real-time noise suppression for every capture endpoint hosting Equalizer APO.
            # The stage check prevents RNNoise from ever affecting playback devices.
            Device: all
            If: stage == "capture"
            If: sampleRate == 48000
            Channel: all
            VSTPlugin: Library C:\audio\win-rnnoise\vst\rnnoise_mono.dll
            EndIf:
            EndIf:
            """;

        Assert.True(ConfigManager.IsKnownLegacyOnlyConfig(legacy));
    }

    [Fact]
    public void IsManagedInstallation_RequiresExactDualEngineFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"NoiseCancellingStack-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "config.txt"),
                $"{ConfigManager.BeginMarker}\nInclude: {ConfigManager.ManagedFileName}\n{ConfigManager.EndMarker}\n");
            File.WriteAllText(
                Path.Combine(directory, ConfigManager.ManagedFileName),
                ConfigManager.BuildManagedConfig(RnNoisePlugin, WebRtcPlugin));

            Assert.True(ConfigManager.IsManagedInstallation(directory, RnNoisePlugin, WebRtcPlugin));

            File.AppendAllText(Path.Combine(directory, ConfigManager.ManagedFileName), "# changed");
            Assert.False(ConfigManager.IsManagedInstallation(directory, RnNoisePlugin, WebRtcPlugin));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void IsTrustedManagedInstallation_AcceptsExactVersion101Config()
    {
        var directory = CreateManagedDirectory(BuildVersion101Config(RnNoisePlugin));
        try
        {
            Assert.True(ConfigManager.IsTrustedManagedInstallation(directory, RnNoisePlugin, WebRtcPlugin));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("comment")]
    [InlineData("rate")]
    [InlineData("path")]
    public void IsTrustedManagedInstallation_RejectsLegacyNearMatches(string mutation)
    {
        var legacy = BuildVersion101Config(RnNoisePlugin);
        legacy = mutation switch
        {
            "comment" => legacy.Replace("# RNNoise v1.10", "# RNNoise release 1.10", StringComparison.Ordinal),
            "rate" => legacy.Replace("sampleRate == 48000", "sampleRate == 16000", StringComparison.Ordinal),
            "path" => legacy.Replace("rnnoise_mono.dll", "other.dll", StringComparison.Ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(mutation))
        };
        var directory = CreateManagedDirectory(legacy);
        try
        {
            Assert.False(ConfigManager.IsTrustedManagedInstallation(directory, RnNoisePlugin, WebRtcPlugin));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Install_IsIdempotentForDualEngineConfig()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"NoiseCancellingStack-tests-{Guid.NewGuid():N}");
        var backupDirectory = Path.Combine(directory, "backups");
        Directory.CreateDirectory(directory);
        try
        {
            var logger = new TestLogger();

            Assert.True(ConfigManager.Install(directory, RnNoisePlugin, WebRtcPlugin, backupDirectory, logger));
            Assert.False(ConfigManager.Install(directory, RnNoisePlugin, WebRtcPlugin, backupDirectory, logger));
            Assert.True(ConfigManager.IsManagedInstallation(directory, RnNoisePlugin, WebRtcPlugin));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // config.txt exactly as Equalizer APO 1.4.2 installs it (CRLF, no final newline).
    private const string EqualizerApoDemoConfig =
        "Preamp: -6 dB\r\nInclude: example.txt\r\nGraphicEQ: 25 0; 40 0; 63 0; 100 0; 160 0; 250 0; 400 0; 630 0; 1000 0; 1600 0; 2500 0; 4000 0; 6300 0; 10000 0; 16000 0";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // a 1.2.0 installation already appended our block after the demo config
    public void Install_ReplacesEqualizerApoDemoConfigThatWouldChangeEveryDevice(bool alreadyManaged)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"NoiseCancellingStack-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var main = Path.Combine(directory, "config.txt");
            File.WriteAllText(main, alreadyManaged
                ? $"{EqualizerApoDemoConfig}\r\n\r\n{ConfigManager.BeginMarker}\r\nInclude: {ConfigManager.ManagedFileName}\r\n{ConfigManager.EndMarker}\r\n"
                : EqualizerApoDemoConfig);

            ConfigManager.Install(directory, RnNoisePlugin, WebRtcPlugin, Path.Combine(directory, "backups"), new TestLogger());

            var config = File.ReadAllText(main);
            Assert.DoesNotContain("Preamp", config, StringComparison.Ordinal);
            Assert.DoesNotContain("example.txt", config, StringComparison.Ordinal);
            Assert.DoesNotContain("GraphicEQ", config, StringComparison.Ordinal);
            Assert.Equal(1, Count(config, $"Include: {ConfigManager.ManagedFileName}"));
            Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups")));   // the original is kept
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Install_KeepsAConfigTheUserEdited()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"NoiseCancellingStack-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var main = Path.Combine(directory, "config.txt");
            File.WriteAllText(main, EqualizerApoDemoConfig.Replace("-6 dB", "-3 dB", StringComparison.Ordinal));

            ConfigManager.Install(directory, RnNoisePlugin, WebRtcPlugin, Path.Combine(directory, "backups"), new TestLogger());

            Assert.Contains("Preamp: -3 dB", File.ReadAllText(main), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BuildDisabledManagedConfig_LoadsNoProcessor()
    {
        var config = ConfigManager.BuildDisabledManagedConfig();
        Assert.DoesNotContain("VSTPlugin", config, StringComparison.Ordinal);
        Assert.All(config.Split('\n', StringSplitOptions.RemoveEmptyEntries), line => Assert.StartsWith("#", line.Trim()));
    }

    [Fact]
    public void SetFiltering_SwitchesOnlyTheManagedFileAndStaysTrusted()
    {
        var directory = CreateManagedDirectory(ConfigManager.BuildManagedConfig(RnNoisePlugin, WebRtcPlugin));
        try
        {
            var logger = new TestLogger();
            var mainBefore = File.ReadAllText(Path.Combine(directory, "config.txt"));

            Assert.True(ConfigManager.SetFiltering(directory, RnNoisePlugin, WebRtcPlugin, enabled: false, null, logger));
            Assert.Equal(ConfigManager.BuildDisabledManagedConfig(), File.ReadAllText(Path.Combine(directory, ConfigManager.ManagedFileName)));
            Assert.Equal(mainBefore, File.ReadAllText(Path.Combine(directory, "config.txt")));
            // A turned-off installation is still ours: repair may run and uninstall may remove it.
            Assert.True(ConfigManager.IsManagedInstallation(directory, RnNoisePlugin, WebRtcPlugin));
            Assert.True(ConfigManager.IsTrustedManagedInstallation(directory, RnNoisePlugin, WebRtcPlugin));
            Assert.False(ConfigManager.SetFiltering(directory, RnNoisePlugin, WebRtcPlugin, enabled: false, null, logger));

            Assert.True(ConfigManager.SetFiltering(directory, RnNoisePlugin, WebRtcPlugin, enabled: true, null, logger));
            Assert.Equal(ConfigManager.BuildManagedConfig(RnNoisePlugin, WebRtcPlugin), File.ReadAllText(Path.Combine(directory, ConfigManager.ManagedFileName)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SetFiltering_NeverOverwritesAHandEditedFile()
    {
        const string edited = "# my own tweaks\nPreamp: -3 dB\n";
        var directory = CreateManagedDirectory(edited);
        try
        {
            Assert.False(ConfigManager.SetFiltering(directory, RnNoisePlugin, WebRtcPlugin, enabled: false, null, new TestLogger()));
            Assert.Equal(edited, File.ReadAllText(Path.Combine(directory, ConfigManager.ManagedFileName)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void InstallAndUninstall_RespectTheTurnedOffState()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"NoiseCancellingStack-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var logger = new TestLogger();
            ConfigManager.Install(directory, RnNoisePlugin, WebRtcPlugin, Path.Combine(directory, "backups"), logger, filteringEnabled: false);
            var managedPath = Path.Combine(directory, ConfigManager.ManagedFileName);
            Assert.Equal(ConfigManager.BuildDisabledManagedConfig(), File.ReadAllText(managedPath));

            Assert.True(ConfigManager.Uninstall(directory, RnNoisePlugin, WebRtcPlugin, logger));
            Assert.False(File.Exists(managedPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private const string MicA = "{0a0a0a0a-0000-4000-8000-00000000000a}";
    private const string MicB = "{0b0b0b0b-0000-4000-8000-00000000000b}";

    [Fact]
    public void BuildManagedConfig_SkipsMicrophonesChosenUnfilteredByEndpointGuid()
    {
        // Upper case, duplicates, unsorted, and junk that must never reach Equalizer APO's parser.
        var config = ConfigManager.BuildManagedConfig(
            RnNoisePlugin, WebRtcPlugin, [MicB.ToUpperInvariant(), MicA, MicA, "\" or true or \"", @"..\x"]);

        Assert.Contains(
            $"If: (stage == \"capture\") and (tolower(deviceGuid) != \"{MicA}\") and (tolower(deviceGuid) != \"{MicB}\")",
            config,
            StringComparison.Ordinal);
        Assert.DoesNotContain("or true", config, StringComparison.Ordinal);
        Assert.DoesNotContain(@"..\x", config, StringComparison.Ordinal);
        Assert.Equal(1, Count(config, "If: ("));
        // No exclusions: byte-for-byte the file 1.2.x wrote, so existing installations stay trusted.
        Assert.Equal(ConfigManager.BuildManagedConfig(RnNoisePlugin, WebRtcPlugin), ConfigManager.BuildManagedConfig(RnNoisePlugin, WebRtcPlugin, []));
    }

    [Fact]
    public void ManagedFileWithExclusions_IsStillOursButAnyEditMakesItTheUsers()
    {
        var withExclusions = ConfigManager.BuildManagedConfig(RnNoisePlugin, WebRtcPlugin, [MicA, MicB]);
        var directory = CreateManagedDirectory(withExclusions);
        var edited = CreateManagedDirectory(withExclusions.Replace(MicB, MicB.ToUpperInvariant(), StringComparison.Ordinal));
        var unsorted = CreateManagedDirectory(withExclusions.Replace(MicA, "{0c0c0c0c-0000-4000-8000-00000000000c}", StringComparison.Ordinal));
        try
        {
            Assert.True(ConfigManager.IsManagedInstallation(directory, RnNoisePlugin, WebRtcPlugin));
            Assert.True(ConfigManager.IsTrustedManagedInstallation(directory, RnNoisePlugin, WebRtcPlugin));
            Assert.False(ConfigManager.IsManagedInstallation(edited, RnNoisePlugin, WebRtcPlugin));
            Assert.False(ConfigManager.IsManagedInstallation(unsorted, RnNoisePlugin, WebRtcPlugin));

            Assert.True(ConfigManager.Uninstall(directory, RnNoisePlugin, WebRtcPlugin, new TestLogger()));
            Assert.False(File.Exists(Path.Combine(directory, ConfigManager.ManagedFileName)));
            ConfigManager.Uninstall(edited, RnNoisePlugin, WebRtcPlugin, new TestLogger());
            Assert.True(File.Exists(Path.Combine(edited, ConfigManager.ManagedFileName)));   // the user's now
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            Directory.Delete(edited, recursive: true);
            Directory.Delete(unsorted, recursive: true);
        }
    }

    [Fact]
    public void SetFiltering_UpdatesWhichMicrophonesAreSkipped()
    {
        var directory = CreateManagedDirectory(ConfigManager.BuildManagedConfig(RnNoisePlugin, WebRtcPlugin));
        var managedPath = Path.Combine(directory, ConfigManager.ManagedFileName);
        try
        {
            var logger = new TestLogger();
            Assert.True(ConfigManager.SetFiltering(directory, RnNoisePlugin, WebRtcPlugin, enabled: true, [MicA], logger));
            Assert.Equal(ConfigManager.BuildManagedConfig(RnNoisePlugin, WebRtcPlugin, [MicA]), File.ReadAllText(managedPath));
            Assert.False(ConfigManager.SetFiltering(directory, RnNoisePlugin, WebRtcPlugin, enabled: true, [MicA], logger));

            // Turned off from the tray, nothing is processed, so the list does not matter.
            Assert.True(ConfigManager.SetFiltering(directory, RnNoisePlugin, WebRtcPlugin, enabled: false, [MicA], logger));
            Assert.Equal(ConfigManager.BuildDisabledManagedConfig(), File.ReadAllText(managedPath));
            Assert.True(ConfigManager.SetFiltering(directory, RnNoisePlugin, WebRtcPlugin, enabled: true, [], logger));
            Assert.Equal(ConfigManager.BuildManagedConfig(RnNoisePlugin, WebRtcPlugin), File.ReadAllText(managedPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string BuildVersion101Config(string pluginPath)
    {
        var encodedPath = pluginPath.Contains(' ', StringComparison.Ordinal) ? $"\"{pluginPath}\"" : pluginPath;
        return string.Join(Environment.NewLine,
        [
            "# Managed by Noise Cancelling Stack. Changes may be replaced during repair.",
            "# RNNoise v1.10 requires exactly 48000 Hz; unsupported streams pass through unchanged.",
            "Device: all",
            "If: stage == \"capture\"",
            "    If: sampleRate == 48000",
            "        Channel: all",
            $"        VSTPlugin: Library {encodedPath}",
            "    EndIf:",
            "EndIf:",
            string.Empty
        ]);
    }

    private static string CreateManagedDirectory(string managedConfig)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"NoiseCancellingStack-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "config.txt"),
            $"{ConfigManager.BeginMarker}\nInclude: {ConfigManager.ManagedFileName}\n{ConfigManager.EndMarker}\n");
        File.WriteAllText(Path.Combine(directory, ConfigManager.ManagedFileName), managedConfig);
        return directory;
    }

    private static int Count(string input, string value) =>
        input.Split(value, StringSplitOptions.None).Length - 1;

    private sealed class TestLogger : IOperationLogger
    {
        public void Write(string message)
        {
        }
    }
}
