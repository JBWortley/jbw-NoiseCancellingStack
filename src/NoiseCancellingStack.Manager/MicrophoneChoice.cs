// SPDX-License-Identifier: MIT
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace NoiseCancellingStack;

/// <summary>
/// Which microphones stay unfiltered. The user's choice is a list of capture endpoint IDs in
/// UserControl\ExcludedMicrophones, a key standard users may write: the tray icon's Microphones
/// menu writes it, and setup's microphone page writes it through the manager. Install and repair
/// apply it, and the SYSTEM watcher runs a repair when it changes. The list last applied is kept
/// in AppliedExcludedMicrophones under SettingsRoot, which only administrators can write.
/// Equalizer APO's Device Selector edits the same choice: unticking a microphone we filter adds
/// it, and ticking an unfiltered one again removes it.
/// </summary>
public static partial class MicrophoneChoice
{
    // Capture endpoint IDs are braced GUIDs (the key names below MMDevices\Audio\Capture). Anything
    // else, including path-like text, is dropped: the list is written by unprivileged users.
    [GeneratedRegex("^\\{[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\\}$", RegexOptions.CultureInvariant)]
    private static partial Regex EndpointIdRegex();

    public const int MaximumEntries = 1024;

    /// <summary>Lower-case, valid, distinct and sorted, so two lists compare with SequenceEqual.</summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string?> ids) =>
        ids.Select(id => (id ?? string.Empty).Trim().ToLowerInvariant())
            .Where(id => EndpointIdRegex().IsMatch(id))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Take(MaximumEntries)
            .ToList();

    /// <summary>Parses the manager's <c>--exclude-microphones=</c> argument (IDs separated by ';').</summary>
    public static IReadOnlyList<string> Parse(string text) =>
        Normalize(text.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>The user's choice, or null when none was ever recorded (before 1.3.0, or a new install).</summary>
    public static IReadOnlyList<string>? ReadDesired(RegistryKey hklm) =>
        Read(hklm, ProductConstants.UserControlKey, ProductConstants.ExcludedMicrophonesValue);

    /// <summary>The choice the last install or repair applied, or null when none has yet.</summary>
    public static IReadOnlyList<string>? ReadApplied(RegistryKey hklm) =>
        Read(hklm, ProductConstants.SettingsRoot, ProductConstants.AppliedExcludedMicrophonesValue);

    public static void WriteDesired(RegistryKey hklm, IEnumerable<string> ids) =>
        Write(hklm, ProductConstants.UserControlKey, ProductConstants.ExcludedMicrophonesValue, ids);

    public static void WriteApplied(RegistryKey hklm, IEnumerable<string> ids) =>
        Write(hklm, ProductConstants.SettingsRoot, ProductConstants.AppliedExcludedMicrophonesValue, ids);

    /// <summary>True when the user's choice differs from the one last applied.</summary>
    public static bool IsPending(RegistryKey hklm)
    {
        var desired = ReadDesired(hklm);
        return desired is not null && !desired.SequenceEqual(ReadApplied(hklm) ?? [], StringComparer.Ordinal);
    }

    private static IReadOnlyList<string>? Read(RegistryKey hklm, string path, string name)
    {
        using var key = hklm.OpenSubKey(path, writable: false);
        return key?.GetValue(name) switch
        {
            null => null,
            string[] values => Normalize(values),
            string value => Parse(value),
            // A damaged value of another type excludes nothing: failing towards filtering is safe.
            _ => []
        };
    }

    private static void Write(RegistryKey hklm, string path, string name, IEnumerable<string> ids)
    {
        using var key = hklm.OpenSubKey(path, writable: true)
            ?? hklm.CreateSubKey(path, writable: true)
            ?? throw new UnauthorizedAccessException($"Could not open {path}.");
        key.SetValue(name, Normalize(ids).ToArray(), RegistryValueKind.MultiString);
    }
}
