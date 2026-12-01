// SPDX-License-Identifier: MIT
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace NoiseCancellingStack;

public enum EndpointInstallMode
{
    LfxGfx,
    SfxMfx,
    SfxEfx
}

public sealed class InstallState
{
    public string SchemaVersion { get; set; } = ProductConstants.StateSchemaVersion;
    public string ProductVersion { get; set; } = ProductConstants.ProductVersion;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool ConfigInstalled { get; set; }
    public string? EqualizerApoConfigPath { get; set; }
    public List<EndpointState> Endpoints { get; set; } = [];
    /// <summary>
    /// Microphones left unfiltered: the ones the user chose in setup or the tray icon, and ones
    /// unticked in Equalizer APO's Device Selector. None of their values are owned. Absent in
    /// journals before 1.2.1.
    /// </summary>
    public List<string> ReleasedEndpoints { get; set; } = [];
    /// <summary>
    /// The released microphones that still had Equalizer APO attached (by its Device Selector) when
    /// last seen. Equalizer APO appearing on a released microphone that is not listed here means it
    /// was ticked in the Device Selector, which counts as choosing to filter it. Absent before 1.3.0.
    /// </summary>
    public List<string> ReleasedWithEqualizerApo { get; set; } = [];
}

public sealed class EndpointState
{
    public required string EndpointId { get; set; }
    public string DisplayName { get; set; } = "Unknown microphone";
    public uint SampleRate { get; set; }
    public EndpointInstallMode Mode { get; set; }
    public bool Pending { get; set; } = true;
    public bool FxKeyExisted { get; set; }
    public bool ChildKeyExisted { get; set; }
    /// <summary>
    /// True for a microphone whose Equalizer APO attachment predates this product: only the echo
    /// canceller's MFX value and MFX mode list are journaled and owned; Equalizer APO is left alone.
    /// Absent in journals written before 1.2.0, which therefore read as false.
    /// </summary>
    public bool EchoCancellerOnly { get; set; }
    public Dictionary<string, RegistryValueSnapshot> OriginalFx { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RegistryValueSnapshot> InstalledFx { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RegistryValueSnapshot> OriginalChild { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RegistryValueSnapshot> InstalledChild { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// Endpoint Properties values owned while the microphone is filtered (the FILTERED name and
    /// disabled raw capture), as original/installed pairs. Empty in journals written before 1.2.0.
    /// </summary>
    public Dictionary<string, RegistryValueSnapshot> OriginalProperties { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RegistryValueSnapshot> InstalledProperties { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class RegistryValueSnapshot
{
    // Missing is not the same as an empty string. Preserving that distinction is required to
    // restore registry values and manager-created keys exactly during rollback.
    public bool Exists { get; set; }
    public RegistryValueKind Kind { get; set; } = RegistryValueKind.Unknown;
    public string? StringValue { get; set; }
    public string[]? StringArrayValue { get; set; }
    public string? BinaryBase64Value { get; set; }
    public long? IntegerValue { get; set; }

    public static RegistryValueSnapshot Missing() => new() { Exists = false };

    public static RegistryValueSnapshot Capture(RegistryKey key, string name)
    {
        if (!key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return Missing();
        }

        var kind = key.GetValueKind(name);
        var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return FromValue(kind, value);
    }

    public static RegistryValueSnapshot FromValue(RegistryValueKind kind, object? value)
    {
        var snapshot = new RegistryValueSnapshot { Exists = true, Kind = kind };
        switch (kind)
        {
            case RegistryValueKind.String:
            case RegistryValueKind.ExpandString:
                snapshot.StringValue = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                break;
            case RegistryValueKind.MultiString:
                snapshot.StringArrayValue = value as string[] ?? [];
                break;
            case RegistryValueKind.Binary:
            case RegistryValueKind.None:
                snapshot.BinaryBase64Value = Convert.ToBase64String(value as byte[] ?? []);
                break;
            case RegistryValueKind.DWord:
                snapshot.IntegerValue = Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
                break;
            case RegistryValueKind.QWord:
                snapshot.IntegerValue = Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
                break;
            default:
                throw new NotSupportedException($"Unsupported registry value kind: {kind}");
        }

        return snapshot;
    }

    public void Apply(RegistryKey key, string name)
    {
        if (!Exists)
        {
            key.DeleteValue(name, false);
            return;
        }

        object value = Kind switch
        {
            RegistryValueKind.String or RegistryValueKind.ExpandString => StringValue ?? string.Empty,
            RegistryValueKind.MultiString => StringArrayValue ?? [],
            RegistryValueKind.Binary or RegistryValueKind.None => Convert.FromBase64String(BinaryBase64Value ?? string.Empty),
            RegistryValueKind.DWord => checked((int)(IntegerValue ?? 0)),
            RegistryValueKind.QWord => IntegerValue ?? 0,
            _ => throw new NotSupportedException($"Unsupported registry value kind: {Kind}")
        };
        key.SetValue(name, value, Kind);
    }

    public bool EquivalentTo(RegistryValueSnapshot other)
    {
        if (Exists != other.Exists)
        {
            return false;
        }

        if (!Exists)
        {
            return true;
        }

        return Kind == other.Kind
            && string.Equals(StringValue, other.StringValue, StringComparison.Ordinal)
            && (StringArrayValue ?? []).SequenceEqual(other.StringArrayValue ?? [], StringComparer.Ordinal)
            && string.Equals(BinaryBase64Value, other.BinaryBase64Value, StringComparison.Ordinal)
            && IntegerValue == other.IntegerValue;
    }
}

public sealed record EndpointSummary(
    string EndpointId,
    string DisplayName,
    uint SampleRate,
    bool EqualizerApoAttached,
    bool EchoCancellerAttached);

/// <summary>Machine facts that decide whether any endpoint can receive the echo canceller.</summary>
public sealed record EchoCancellerContext(int WindowsBuild, bool Registered);

public sealed record EchoCancellerDecision(bool ShouldAttach, string Reason)
{
    public static EchoCancellerDecision Attach { get; } = new(true, "eligible");
    public static EchoCancellerDecision Skip(string reason) => new(false, reason);
}

public sealed class OperationReport
{
    public int Attached { get; set; }
    public int EchoCancellersAttached { get; set; }
    public int EchoCancellersRemoved { get; set; }
    public int AlreadyAttached { get; set; }
    /// <summary>Microphones this run stopped filtering (the user's choice or a Device Selector untick).</summary>
    public int Released { get; set; }
    public int Restored { get; set; }
    public int Skipped { get; set; }
    public int Conflicts { get; set; }
    public bool ConfigChanged { get; set; }
    /// <summary>
    /// Uninstall could not restore one of this product's own values (for example access was denied),
    /// so the manager, configuration, and journal must stay installed for recovery. Values another
    /// program changed after installation are conflicts, not this: they are left as they are.
    /// </summary>
    public bool RollbackIncomplete { get; set; }
    public List<string> Messages { get; } = [];
    public bool HasWarnings => Skipped > 0 || Conflicts > 0;
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(InstallState))]
internal sealed partial class InstallStateJsonContext : JsonSerializerContext;
