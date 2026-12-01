// SPDX-License-Identifier: MIT
using Microsoft.Win32;
using Xunit;

namespace NoiseCancellingStack.Tests;

public sealed class MicrophoneChoiceTests : IDisposable
{
    private const string MicA = "{0a0a0a0a-0000-4000-8000-00000000000a}";
    private const string MicB = "{0b0b0b0b-0000-4000-8000-00000000000b}";
    private readonly string root = $@"Software\NoiseCancellingStackTests\{Guid.NewGuid():N}";

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);

    private RegistryKey Open() => Registry.CurrentUser.CreateSubKey(root, writable: true)!;

    [Fact]
    public void Normalize_KeepsOnlyBracedGuidsLowerCaseSortedAndDistinct()
    {
        var normalized = MicrophoneChoice.Normalize([MicB.ToUpperInvariant(), $"  {MicA} ", MicA, null, "", @"..\x", "{0a0a0a0a-0000-4000-8000-00000000000a}\\x", "0a0a0a0a-0000-4000-8000-00000000000a"]);

        Assert.Equal([MicA, MicB], normalized);
    }

    [Fact]
    public void Parse_ReadsSetupsArgument()
    {
        Assert.Equal([MicA, MicB], MicrophoneChoice.Parse($"{MicB};{MicA};"));
        Assert.Empty(MicrophoneChoice.Parse(string.Empty));   // an explicit "filter every microphone"
    }

    [Fact]
    public void NoChoiceRecorded_IsNotPendingAndReadsAsNull()
    {
        using var hklm = Open();

        Assert.Null(MicrophoneChoice.ReadDesired(hklm));
        Assert.Null(MicrophoneChoice.ReadApplied(hklm));
        Assert.False(MicrophoneChoice.IsPending(hklm));
    }

    [Fact]
    public void ChoiceIsPendingUntilTheSameListIsApplied()
    {
        using var hklm = Open();
        MicrophoneChoice.WriteDesired(hklm, [MicB, MicA]);
        Assert.True(MicrophoneChoice.IsPending(hklm));

        MicrophoneChoice.WriteApplied(hklm, [MicA, MicB.ToUpperInvariant()]);
        Assert.False(MicrophoneChoice.IsPending(hklm));

        MicrophoneChoice.WriteDesired(hklm, []);
        Assert.True(MicrophoneChoice.IsPending(hklm));
    }

    [Fact]
    public void ValuesWrittenByOtherMeans_AreReadSafely()
    {
        using var hklm = Open();
        using (var control = hklm.CreateSubKey(ProductConstants.UserControlKey)!)
        {
            control.SetValue(ProductConstants.ExcludedMicrophonesValue, $"{MicA};{MicB}", RegistryValueKind.String);
        }
        Assert.Equal([MicA, MicB], MicrophoneChoice.ReadDesired(hklm));

        using (var control = hklm.CreateSubKey(ProductConstants.UserControlKey)!)
        {
            control.SetValue(ProductConstants.ExcludedMicrophonesValue, 1, RegistryValueKind.DWord);
        }
        Assert.Empty(MicrophoneChoice.ReadDesired(hklm)!);   // damaged: exclude nothing
    }
}
