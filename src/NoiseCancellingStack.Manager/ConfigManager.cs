// SPDX-License-Identifier: MIT
using System.Text;
using System.Text.RegularExpressions;

namespace NoiseCancellingStack;

public static partial class ConfigManager
{
    // The main config receives only a marked include. The separate managed file lets uninstall
    // remove this project without rewriting unrelated Equalizer APO filters.
    public const string BeginMarker = "# BEGIN NoiseCancellingStack managed block";
    public const string EndMarker = "# END NoiseCancellingStack managed block";
    public const string ManagedFileName = "NoiseCancellingStack.txt";

    private const string LegacyComment = "# Real-time noise suppression for every capture endpoint hosting Equalizer APO.";

    public static bool Install(
        string configDirectory,
        string rnNoisePluginPath,
        string webRtcPluginPath,
        string backupDirectory,
        IOperationLogger logger,
        bool filteringEnabled = true)
    {
        ValidatePath(rnNoisePluginPath);
        ValidatePath(webRtcPluginPath);
        Directory.CreateDirectory(configDirectory);
        Directory.CreateDirectory(backupDirectory);

        var mainPath = Path.Combine(configDirectory, "config.txt");
        var managedPath = Path.Combine(configDirectory, ManagedFileName);
        var original = File.Exists(mainPath) ? File.ReadAllText(mainPath) : string.Empty;
        var stripped = StripManagedBlock(original);
        // Equalizer APO ships a demo config (-6 dB preamp, a bass-boost include, a flat graphic EQ)
        // that applies to every device it is attached to, speakers included. Left in place it would
        // make microphones quieter and boosted, and change speakers someone ticked in its Device
        // Selector. Replace it when it is untouched; a config the user edited is kept.
        var updatedBase = IsKnownLegacyOnlyConfig(original) || IsEqualizerApoDefaultConfig(stripped) ? string.Empty : stripped;
        var includeBlock = $"{BeginMarker}{Environment.NewLine}Include: {ManagedFileName}{Environment.NewLine}{EndMarker}";
        var updated = AppendBlock(updatedBase, includeBlock);
        var managed = filteringEnabled
            ? BuildManagedConfig(rnNoisePluginPath, webRtcPluginPath)
            : BuildDisabledManagedConfig();

        if (File.Exists(mainPath))
        {
            var backup = Path.Combine(backupDirectory, $"config-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt");
            File.Copy(mainPath, backup, overwrite: false);
            logger.Write($"Backed up Equalizer APO config to {backup}");
        }

        var changed = !string.Equals(original, updated, StringComparison.Ordinal)
            || !File.Exists(managedPath)
            || !string.Equals(File.ReadAllText(managedPath), managed, StringComparison.Ordinal);

        AtomicWrite(managedPath, managed);
        AtomicWrite(mainPath, updated);
        logger.Write("Installed the capture-only Equalizer APO configuration block.");
        return changed;
    }

    public static bool IsManagedInstallation(
        string configDirectory,
        string rnNoisePluginPath,
        string webRtcPluginPath)
    {
        ValidatePath(rnNoisePluginPath);
        ValidatePath(webRtcPluginPath);
        var mainPath = Path.Combine(configDirectory, "config.txt");
        var managedPath = Path.Combine(configDirectory, ManagedFileName);
        if (!File.Exists(mainPath) || !File.Exists(managedPath))
        {
            return false;
        }

        return HasManagedInclude(mainPath) && IsOwnedManagedFile(File.ReadAllText(managedPath), rnNoisePluginPath, webRtcPluginPath);
    }

    // The managed file is ours when it holds either the filtering or the turned-off variant.
    private static bool IsOwnedManagedFile(string actual, string rnNoisePluginPath, string webRtcPluginPath) =>
        string.Equals(actual, BuildManagedConfig(rnNoisePluginPath, webRtcPluginPath), StringComparison.Ordinal)
        || string.Equals(actual, BuildDisabledManagedConfig(), StringComparison.Ordinal);

    /// <summary>
    /// Switches noise suppression on or off by rewriting only the managed include file, which
    /// Equalizer APO reloads live. Refuses (returns false) if that file was modified by hand.
    /// </summary>
    public static bool SetFiltering(
        string configDirectory,
        string rnNoisePluginPath,
        string webRtcPluginPath,
        bool enabled,
        IOperationLogger logger)
    {
        if (!IsManagedInstallation(configDirectory, rnNoisePluginPath, webRtcPluginPath))
        {
            logger.Write("Left noise suppression unchanged: the managed Equalizer APO configuration is missing or was modified.");
            return false;
        }
        var managedPath = Path.Combine(configDirectory, ManagedFileName);
        var desired = enabled ? BuildManagedConfig(rnNoisePluginPath, webRtcPluginPath) : BuildDisabledManagedConfig();
        if (string.Equals(File.ReadAllText(managedPath), desired, StringComparison.Ordinal))
        {
            return false;
        }
        AtomicWrite(managedPath, desired);
        logger.Write(enabled ? "Turned noise suppression on." : "Turned noise suppression off (audio passes through).");
        return true;
    }

    public static string BuildDisabledManagedConfig() => string.Join(Environment.NewLine,
    [
        "# Managed by Noise Cancelling Stack. Changes may be replaced during repair.",
        "# Filtering is turned off from the tray icon: every stream passes through unchanged.",
        string.Empty
    ]);

    public static bool IsTrustedManagedInstallation(
        string configDirectory,
        string rnNoisePluginPath,
        string webRtcPluginPath)
    {
        ValidatePath(rnNoisePluginPath);
        ValidatePath(webRtcPluginPath);
        var mainPath = Path.Combine(configDirectory, "config.txt");
        var managedPath = Path.Combine(configDirectory, ManagedFileName);
        if (!File.Exists(mainPath) || !File.Exists(managedPath) || !HasManagedInclude(mainPath))
        {
            return false;
        }

        var actual = File.ReadAllText(managedPath);
        return IsOwnedManagedFile(actual, rnNoisePluginPath, webRtcPluginPath)
            || string.Equals(actual, BuildVersion101ManagedConfig(rnNoisePluginPath), StringComparison.Ordinal);
    }

    public static bool Uninstall(
        string configDirectory,
        string rnNoisePluginPath,
        string webRtcPluginPath,
        IOperationLogger logger)
    {
        var mainPath = Path.Combine(configDirectory, "config.txt");
        var managedPath = Path.Combine(configDirectory, ManagedFileName);
        var changed = false;

        if (File.Exists(mainPath))
        {
            var original = File.ReadAllText(mainPath);
            var updated = StripManagedBlock(original);
            if (!string.Equals(original, updated, StringComparison.Ordinal))
            {
                AtomicWrite(mainPath, updated);
                changed = true;
                logger.Write("Removed the managed include from Equalizer APO config.txt.");
            }
        }

        if (File.Exists(managedPath))
        {
            var actual = File.ReadAllText(managedPath);
            if (IsOwnedManagedFile(actual, rnNoisePluginPath, webRtcPluginPath))
            {
                File.Delete(managedPath);
                changed = true;
                logger.Write("Removed the unmodified managed noise-suppression configuration file.");
            }
            else
            {
                logger.Write($"Kept user-modified file during uninstall: {managedPath}");
            }
        }

        return changed;
    }

    public static string BuildManagedConfig(string rnNoisePluginPath, string webRtcPluginPath)
    {
        ValidatePath(rnNoisePluginPath);
        ValidatePath(webRtcPluginPath);
        var encodedRnNoisePath = EncodePath(rnNoisePluginPath);
        var encodedWebRtcPath = EncodePath(webRtcPluginPath);
        // The stage guard prevents speaker processing. The mutually exclusive rate guards ensure
        // each pinned processor only receives the sample rate it supports.
        return string.Join(Environment.NewLine,
        [
            "# Managed by Noise Cancelling Stack. Changes may be replaced during repair.",
            "# RNNoise handles 48000 Hz and WebRTC APM handles 16000 Hz; other rates pass through unchanged.",
            "Device: all",
            "If: stage == \"capture\"",
            "    If: sampleRate == 48000",
            "        Channel: all",
            $"        VSTPlugin: Library {encodedRnNoisePath}",
            "    EndIf:",
            "    If: sampleRate == 16000",
            "        Channel: all",
            $"        VSTPlugin: Library {encodedWebRtcPath}",
            "    EndIf:",
            "EndIf:",
            string.Empty
        ]);
    }

    private static string BuildVersion101ManagedConfig(string rnNoisePluginPath)
    {
        var encodedPath = EncodePath(rnNoisePluginPath);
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

    public static string StripManagedBlock(string input)
    {
        var normalized = input.Replace("\r\n", "\n", StringComparison.Ordinal);
        var stripped = ManagedBlockRegex().Replace(normalized, string.Empty);
        stripped = Regex.Replace(stripped, "\\n{3,}", "\n\n", RegexOptions.CultureInvariant);
        return stripped.TrimEnd('\n', '\r', ' ', '\t') is { Length: > 0 } value
            ? value.Replace("\n", Environment.NewLine, StringComparison.Ordinal) + Environment.NewLine
            : string.Empty;
    }

    // config.txt exactly as Equalizer APO 1.4.2's installer writes it (Setup/config/config.txt).
    private const string EqualizerApoDefaultConfig =
        "Preamp: -6 dB\n" +
        "Include: example.txt\n" +
        "GraphicEQ: 25 0; 40 0; 63 0; 100 0; 160 0; 250 0; 400 0; 630 0; 1000 0; 1600 0; 2500 0; 4000 0; 6300 0; 10000 0; 16000 0";

    public static bool IsEqualizerApoDefaultConfig(string input) =>
        string.Equals(input.Replace("\r\n", "\n", StringComparison.Ordinal).Trim(), EqualizerApoDefaultConfig, StringComparison.Ordinal);

    public static bool IsKnownLegacyOnlyConfig(string input)
    {
        var normalized = input.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        return normalized.StartsWith(LegacyComment, StringComparison.Ordinal)
            && normalized.Contains("VSTPlugin: Library C:\\audio\\win-rnnoise\\vst\\rnnoise_mono.dll", StringComparison.Ordinal)
            && normalized.EndsWith("EndIf:\nEndIf:", StringComparison.Ordinal);
    }

    private static string AppendBlock(string input, string block)
    {
        var prefix = input.TrimEnd('\r', '\n', ' ', '\t');
        return prefix.Length == 0
            ? block + Environment.NewLine
            : prefix + Environment.NewLine + Environment.NewLine + block + Environment.NewLine;
    }

    private static void AtomicWrite(string path, string content)
    {
        // Same-directory replacement avoids a partially written live config and stays on the same
        // volume, which gives File.Move its strongest replacement semantics on Windows.
        var temporary = path + $".{Guid.NewGuid():N}.new";
        try
        {
            File.WriteAllText(temporary, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporary, path, true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void ValidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOfAny(['\r', '\n']) >= 0)
        {
            throw new ArgumentException("The plugin path is invalid.", nameof(path));
        }
    }

    private static string EncodePath(string path) =>
        path.Contains(' ', StringComparison.Ordinal) ? $"\"{path}\"" : path;

    private static bool HasManagedInclude(string mainPath)
    {
        var main = File.ReadAllText(mainPath).Replace("\r\n", "\n", StringComparison.Ordinal);
        var expectedBlock = $"{BeginMarker}\nInclude: {ManagedFileName}\n{EndMarker}";
        return main.Contains(expectedBlock, StringComparison.Ordinal);
    }

    [GeneratedRegex(
        "(?ms)^# BEGIN NoiseCancellingStack managed block\\s*\\n.*?^# END NoiseCancellingStack managed block\\s*(?:\\n|$)",
        RegexOptions.CultureInvariant)]
    private static partial Regex ManagedBlockRegex();
}
