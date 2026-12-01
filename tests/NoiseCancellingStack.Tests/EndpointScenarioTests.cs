// SPDX-License-Identifier: MIT
using Microsoft.Win32;
using Xunit;

namespace NoiseCancellingStack.Tests;

/// <summary>
/// End-to-end endpoint scenarios run by the real <see cref="EndpointRegistry"/> against a scratch
/// registry tree under HKCU that mirrors the HKLM audio layout. Each test reproduces something
/// staff machines actually do: Equalizer APO's Device Selector (which its installer always opens)
/// ticking, unticking or reinstalling a microphone, another program changing a value before
/// uninstall, and other noise-removal apps' virtual microphones.
/// </summary>
public sealed class EndpointScenarioTests : IDisposable
{
    private static readonly byte[] RawOn = [11, 0, 0, 0, 1, 0, 0, 0, 255, 255, 0, 0];
    private static readonly byte[] RawOff = [11, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0];
    private readonly FakeAudioRegistry registry = new();
    private readonly string journal = Path.Combine(Path.GetTempPath(), $"NoiseCancellingStack-scenario-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        registry.Dispose();
        File.Delete(journal);
    }

    private InstallStateStore Store() => new(journal);

    private EndpointRegistry Manager(InstallStateStore store) =>
        new(store, new NullLogger(), new EchoCancellerContext(26100, Registered: true), registry.Open);

    private (InstallState State, OperationReport Report) Attach(bool explicitChoice = false)
    {
        var store = Store();
        var state = store.Load();
        var report = Manager(store).AttachAll(state, explicitChoice);
        store.Save(state);
        return (store.Load(), report);
    }

    // What the tray icon's Microphones menu (or setup's microphone page) records.
    private void ChooseUnfiltered(params string[] microphones)
    {
        using var root = registry.Open();
        MicrophoneChoice.WriteDesired(root, microphones);
    }

    private IReadOnlyList<string>? Desired()
    {
        using var root = registry.Open();
        return MicrophoneChoice.ReadDesired(root);
    }

    private bool ChoicePending()
    {
        using var root = registry.Open();
        return MicrophoneChoice.IsPending(root);
    }

    [Fact]
    public void NewMicrophone_GetsNoiseSuppressionEchoCancellerFilteredNameAndRawOff()
    {
        var mic = registry.AddMicrophone();

        var (state, report) = Attach();

        var record = Assert.Single(state.Endpoints);
        Assert.False(record.EchoCancellerOnly);
        Assert.Equal(ProductConstants.EqualizerApoPreMixClsid, registry.Fx(mic, ProductConstants.Sfx));
        Assert.Equal(ProductConstants.EchoCancellerClsid, registry.Fx(mic, ProductConstants.Mfx));
        Assert.Equal("Microphone FILTERED", registry.Name(mic));
        Assert.Equal(RawOff, registry.Raw(mic));
        Assert.Equal(0, report.Conflicts);
    }

    [Fact]
    public void MicrophoneTickedInDeviceSelector_GetsTheSameTreatment()
    {
        // The reported bug: the microphone chosen in Equalizer APO's Device Selector was the only one
        // left without the FILTERED name and with raw capture on.
        var mic = registry.AddMicrophone();
        registry.AttachByDeviceSelector(mic);

        var (state, report) = Attach();

        var record = Assert.Single(state.Endpoints);
        Assert.True(record.EchoCancellerOnly);
        Assert.Equal(ProductConstants.EchoCancellerClsid, registry.Fx(mic, ProductConstants.Mfx));
        Assert.Equal("Microphone FILTERED", registry.Name(mic));
        Assert.Equal(RawOff, registry.Raw(mic));
        Assert.Equal(0, report.Conflicts);
        Assert.Empty(record.InstalledChild);   // never owns any Equalizer APO value
    }

    [Fact]
    public void HeadsetTickedInDeviceSelector_IsTrackedWithoutTheEchoCanceller()
    {
        var mic = registry.AddMicrophone(formFactor: 5);
        registry.AttachByDeviceSelector(mic);

        var (state, _) = Attach();

        var record = Assert.Single(state.Endpoints);
        Assert.Empty(record.InstalledFx);
        Assert.Null(registry.Fx(mic, ProductConstants.Mfx));
        Assert.Equal("Microphone FILTERED", registry.Name(mic));
        Assert.Equal(RawOff, registry.Raw(mic));
    }

    [Fact]
    public void ManagedMicrophoneReinstalledByDeviceSelector_StaysFilteredWithoutConflicts()
    {
        var mic = registry.AddMicrophone();
        Attach();
        // The Device Selector rewrites Equalizer APO's child record when it reinstalls a device.
        registry.SetChild(mic, ProductConstants.PreMixChild, "{11111111-2222-3333-4444-555555555555}");

        var (state, report) = Attach();
        var (stateAfterNextRepair, nextReport) = Attach();

        var record = Assert.Single(stateAfterNextRepair.Endpoints);
        Assert.True(record.EchoCancellerOnly);
        Assert.Equal(ProductConstants.EchoCancellerClsid, registry.Fx(mic, ProductConstants.Mfx));
        Assert.Equal("Microphone FILTERED", registry.Name(mic));
        Assert.Equal(0, report.Conflicts);
        Assert.Equal(0, nextReport.Conflicts);   // no permanent "externally modified" warning
        Assert.Single(state.Endpoints);
    }

    [Fact]
    public void MicrophoneUntickedInDeviceSelector_IsReleasedRespectedAndRestored()
    {
        var mic = registry.AddMicrophone();
        Attach();
        // The Device Selector removes Equalizer APO: it restores the original slots from its child
        // record (no SFX or MFX) and deletes that record. It does not know about our MFX mode list.
        registry.DeleteFx(mic, ProductConstants.Sfx);
        registry.DeleteFx(mic, ProductConstants.SfxModes);
        registry.DeleteFx(mic, ProductConstants.Mfx);
        registry.DeleteChild(mic);

        var (state, report) = Attach();

        Assert.Empty(state.Endpoints);
        Assert.Contains(mic, state.ReleasedEndpoints, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("Microphone", registry.Name(mic));
        Assert.Equal(RawOn, registry.Raw(mic));
        Assert.Null(registry.FxModes(mic));   // our leftover MFX mode list was put back too
        Assert.Equal(0, report.Conflicts);

        var (afterRepair, _) = Attach();
        Assert.Empty(afterRepair.Endpoints);   // repair does not fight the Device Selector
        Assert.Null(registry.Fx(mic, ProductConstants.Sfx));
        // The untick is the user's choice now, shown unticked in the tray icon and setup.
        Assert.Equal([mic], Desired());
        Assert.False(ChoicePending());

        // Ticking it in the tray icon filters it again.
        ChooseUnfiltered();
        Assert.True(ChoicePending());
        var (afterTick, _) = Attach();
        Assert.Single(afterTick.Endpoints);
        Assert.Empty(afterTick.ReleasedEndpoints);
        Assert.Equal(ProductConstants.EqualizerApoPreMixClsid, registry.Fx(mic, ProductConstants.Sfx));
        Assert.Equal("Microphone FILTERED", registry.Name(mic));
    }

    [Fact]
    public void UntickedThenSetupRunWithItTicked_IsFilteredInOneRun()
    {
        // The 1.2.1 bug: after an untick, the next setup left the microphone unfiltered and only a
        // second setup filtered it. Setup's page now records the choice and one run applies it.
        var mic = registry.AddMicrophone();
        Attach();
        registry.DeleteFx(mic, ProductConstants.Sfx);
        registry.DeleteFx(mic, ProductConstants.SfxModes);
        registry.DeleteFx(mic, ProductConstants.Mfx);
        registry.DeleteChild(mic);

        ChooseUnfiltered();
        var (state, report) = Attach(explicitChoice: true);

        var record = Assert.Single(state.Endpoints);
        Assert.False(record.EchoCancellerOnly);
        Assert.Empty(state.ReleasedEndpoints);
        Assert.Equal(ProductConstants.EqualizerApoPreMixClsid, registry.Fx(mic, ProductConstants.Sfx));
        Assert.Equal(ProductConstants.EchoCancellerClsid, registry.Fx(mic, ProductConstants.Mfx));
        Assert.Equal("Microphone FILTERED", registry.Name(mic));
        Assert.Equal(RawOff, registry.Raw(mic));
        Assert.Equal(0, report.Conflicts);
        Assert.Empty(Desired()!);
    }

    [Fact]
    public void SilentSetupAfterEqualizerApoWasTakenOff_FiltersAChosenMicrophoneAgain()
    {
        // Also what a 1.2.0 uninstall that stopped half way leaves behind: Equalizer APO's values put
        // back, the record kept. Setup, silent or not, ends with every chosen microphone filtered.
        var mic = registry.AddMicrophone();
        Attach();
        registry.DeleteFx(mic, ProductConstants.Sfx);
        registry.DeleteFx(mic, ProductConstants.SfxModes);
        registry.DeleteChild(mic);

        var (state, _) = Attach(explicitChoice: true);

        Assert.False(Assert.Single(state.Endpoints).EchoCancellerOnly);
        Assert.Equal(ProductConstants.EqualizerApoPreMixClsid, registry.Fx(mic, ProductConstants.Sfx));
        Assert.Equal("Microphone FILTERED", registry.Name(mic));
        Assert.Empty(Desired()!);
    }

    [Fact]
    public void MicrophoneChosenUnfiltered_GetsExactlyItsOwnSettingsBack()
    {
        var mic = registry.AddMicrophone();
        var other = registry.AddMicrophone();
        Attach();

        ChooseUnfiltered(mic);
        var (state, report) = Attach();

        var record = Assert.Single(state.Endpoints);
        Assert.Equal(other, record.EndpointId);
        Assert.Equal([mic], state.ReleasedEndpoints);
        Assert.Empty(state.ReleasedWithEqualizerApo);
        Assert.Null(registry.Fx(mic, ProductConstants.Sfx));
        Assert.Null(registry.Fx(mic, ProductConstants.Mfx));
        Assert.Null(registry.FxModes(mic));
        Assert.False(registry.HasChild(mic));
        Assert.Equal("Microphone", registry.Name(mic));
        Assert.Equal(RawOn, registry.Raw(mic));
        Assert.Equal("Microphone FILTERED", registry.Name(other));
        Assert.Equal(1, report.Released);
        Assert.Equal(0, report.Conflicts);
        Assert.False(ChoicePending());

        var (_, repair) = Attach();
        Assert.Equal(0, repair.Attached + repair.Released + repair.Conflicts + repair.Skipped);
        Assert.Null(registry.Fx(mic, ProductConstants.Sfx));
    }

    [Fact]
    public void NewMicrophoneChosenUnfiltered_IsNeverTouched()
    {
        var mic = registry.AddMicrophone();
        ChooseUnfiltered(mic);

        var (state, report) = Attach(explicitChoice: true);

        Assert.Empty(state.Endpoints);
        Assert.Equal(0, registry.FxValueCount(mic));
        Assert.False(registry.HasChild(mic));
        Assert.Equal("Microphone", registry.Name(mic));
        Assert.Equal(RawOn, registry.Raw(mic));
        Assert.Equal(0, report.Attached + report.Released);
    }

    [Fact]
    public void DeviceSelectorMicrophoneChosenUnfiltered_KeepsEqualizerApoAndIsNotTakenBack()
    {
        var mic = registry.AddMicrophone();
        registry.AttachByDeviceSelector(mic);
        Attach();

        ChooseUnfiltered(mic);
        var (state, _) = Attach();

        Assert.Empty(state.Endpoints);
        Assert.Equal([mic], state.ReleasedWithEqualizerApo);
        // Equalizer APO's attachment is the Device Selector's; the noise-suppression block skips
        // this microphone by its endpoint ID instead (ConfigManager).
        Assert.Equal(ProductConstants.EqualizerApoPreMixClsid, registry.Fx(mic, ProductConstants.Sfx));
        Assert.Null(registry.Fx(mic, ProductConstants.Mfx));
        Assert.Equal("Microphone", registry.Name(mic));
        Assert.Equal(RawOn, registry.Raw(mic));

        // Equalizer APO still being there is not a new tick: repairs leave it unfiltered.
        var (afterRepair, _) = Attach();
        Assert.Empty(afterRepair.Endpoints);
        Assert.Equal([mic], Desired());
        Assert.Equal("Microphone", registry.Name(mic));
    }

    [Fact]
    public void DeviceSelectorTickOnAMicrophoneLeftUnfiltered_FiltersItAndUpdatesTheChoice()
    {
        var mic = registry.AddMicrophone();
        Attach();
        ChooseUnfiltered(mic);
        Attach();
        Assert.Null(registry.Fx(mic, ProductConstants.Sfx));

        registry.AttachByDeviceSelector(mic);
        var (state, _) = Attach();

        Assert.True(Assert.Single(state.Endpoints).EchoCancellerOnly);
        Assert.Empty(state.ReleasedEndpoints);
        Assert.Empty(Desired()!);
        Assert.Equal("Microphone FILTERED", registry.Name(mic));
        Assert.False(ChoicePending());
    }

    [Fact]
    public void SetupChoiceWinsOverADeviceSelectorTickMadeBeforeIt()
    {
        // Equalizer APO's installer opens its Device Selector after setup's microphone page.
        var mic = registry.AddMicrophone();
        registry.AttachByDeviceSelector(mic);
        ChooseUnfiltered(mic);

        var (state, _) = Attach(explicitChoice: true);
        var (afterRepair, _) = Attach();

        Assert.Empty(state.Endpoints);
        Assert.Empty(afterRepair.Endpoints);
        Assert.Equal([mic], Desired());
        Assert.Equal("Microphone", registry.Name(mic));
    }

    [Fact]
    public void UpgradeWithoutARecordedChoice_KeepsWhatWasUnfilteredAndRecordsIt()
    {
        var mic = registry.AddMicrophone();
        var store = Store();
        store.Save(new InstallState { ReleasedEndpoints = [mic] });   // a 1.2.1 untick

        var (state, _) = Attach();

        Assert.Empty(state.Endpoints);
        Assert.Null(registry.Fx(mic, ProductConstants.Sfx));
        using var root = registry.Open();
        Assert.Equal([mic], MicrophoneChoice.ReadApplied(root));
    }

    [Fact]
    public void DamagedOrHostileChoiceEntries_NeverStopFiltering()
    {
        var mic = registry.AddMicrophone();
        using (var root = registry.Open())
        using (var control = root.CreateSubKey(ProductConstants.UserControlKey)!)
        {
            control.SetValue(ProductConstants.ExcludedMicrophonesValue, new[] { @"..\..\x", "not a guid", "{zzzzzzzz-0000-0000-0000-000000000000}" }, RegistryValueKind.MultiString);
        }

        var (state, _) = Attach();

        Assert.Single(state.Endpoints);
        Assert.Equal("Microphone FILTERED", registry.Name(mic));
    }

    [Fact]
    public void ReleasedMicrophoneTickedAgainInDeviceSelector_IsFilteredAgain()
    {
        var mic = registry.AddMicrophone();
        Attach();
        registry.DeleteFx(mic, ProductConstants.Sfx);
        registry.DeleteFx(mic, ProductConstants.SfxModes);
        registry.DeleteFx(mic, ProductConstants.Mfx);
        registry.DeleteChild(mic);
        Attach();

        registry.AttachByDeviceSelector(mic);
        var (state, _) = Attach();

        Assert.True(Assert.Single(state.Endpoints).EchoCancellerOnly);
        Assert.Empty(state.ReleasedEndpoints);
        Assert.Equal("Microphone FILTERED", registry.Name(mic));
    }

    [Fact]
    public void Uninstall_PreservesAnotherProgramsValueRestoresOursAndIsNotIncomplete()
    {
        var mic = registry.AddMicrophone();
        Attach();
        registry.SetFx(mic, ProductConstants.Efx, "{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}"); // a driver update

        var store = Store();
        var state = store.Load();
        var report = Manager(store).DetachOwned(state);

        Assert.True(report.Conflicts > 0);
        Assert.False(report.RollbackIncomplete);   // setup must finish the uninstall
        Assert.Equal("{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}", registry.Fx(mic, ProductConstants.Efx));
        Assert.Null(registry.Fx(mic, ProductConstants.Mfx));
        Assert.Equal("Microphone", registry.Name(mic));
    }

    [Fact]
    public void UninstallSweeps_RemoveEchoCancellerReferencesAndNamesNoRecordTracks()
    {
        var mic = registry.AddMicrophone();
        registry.SetFx(mic, ProductConstants.Mfx, ProductConstants.EchoCancellerClsid);
        registry.SetFxModes(mic, ProductConstants.DefaultProcessingMode);
        registry.SetName(mic, "Microphone FILTERED");
        var vendor = registry.AddMicrophone();
        registry.SetFx(vendor, ProductConstants.Mfx, "{12345678-1234-1234-1234-123456789ABC}");

        var report = new OperationReport();
        var manager = Manager(Store());

        Assert.Equal(1, manager.RemoveDanglingEchoCancellerReferences(report));
        Assert.Equal(1, manager.RemoveLeftoverFilteredLabels(report));
        Assert.Null(registry.Fx(mic, ProductConstants.Mfx));
        Assert.Null(registry.FxModes(mic));
        Assert.Equal("Microphone", registry.Name(mic));
        Assert.Equal("{12345678-1234-1234-1234-123456789ABC}", registry.Fx(vendor, ProductConstants.Mfx));   // never another vendor's
        Assert.False(report.RollbackIncomplete);
    }

    [Theory]
    [InlineData("NVIDIA Broadcast")]
    [InlineData("Krisp Microphone")]
    public void OtherNoiseRemovalAppsVirtualMicrophones_AreLeftAlone(string deviceName)
    {
        var mic = registry.AddMicrophone(deviceName: deviceName);

        var (state, _) = Attach();

        Assert.Empty(state.Endpoints);
        Assert.Null(registry.Fx(mic, ProductConstants.Sfx));
        Assert.Equal("Microphone", registry.Name(mic));
    }

    [Fact]
    public void RepeatedRepair_IsIdempotent()
    {
        var mic = registry.AddMicrophone();
        var picked = registry.AddMicrophone();
        registry.AttachByDeviceSelector(picked);
        Attach();
        var snapshot = File.ReadAllText(journal);

        var (_, report) = Attach();

        Assert.Equal(0, report.Attached + report.EchoCancellersAttached + report.Conflicts + report.Skipped);
        Assert.Equal(2, Store().Load().Endpoints.Count);
        Assert.Equal("Microphone FILTERED", registry.Name(mic));
        Assert.Equal("Microphone FILTERED", registry.Name(picked));
        Assert.NotEmpty(snapshot);
    }

    private sealed class NullLogger : IOperationLogger
    {
        public void Write(string message)
        {
        }
    }

    /// <summary>A scratch HKCU tree laid out like HKLM's capture endpoints and Equalizer APO child records.</summary>
    private sealed class FakeAudioRegistry : IDisposable
    {
        private readonly string root = $@"Software\NoiseCancellingStackTests\{Guid.NewGuid():N}";

        public FakeAudioRegistry() => Registry.CurrentUser.CreateSubKey($@"{root}\{ProductConstants.CaptureRoot}")!.Dispose();

        public RegistryKey Open() => Registry.CurrentUser.OpenSubKey(root, writable: true)!;

        public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);

        public string AddMicrophone(string deviceName = "Test Mic", uint sampleRate = 48_000, int formFactor = 4)
        {
            var id = $"{{{Guid.NewGuid()}}}";
            using (var properties = Registry.CurrentUser.CreateSubKey(Endpoint(id) + @"\Properties")!)
            {
                properties.SetValue(ProductConstants.ConnectionName, "Microphone", RegistryValueKind.String);
                properties.SetValue(ProductConstants.DeviceName, deviceName, RegistryValueKind.String);
                var format = new byte[40];
                BitConverter.GetBytes(sampleRate).CopyTo(format, 12);
                properties.SetValue(ProductConstants.Format, format, RegistryValueKind.Binary);
                properties.SetValue(ProductConstants.FormFactor, formFactor, RegistryValueKind.DWord);
                properties.SetValue(ProductConstants.RawProcessingSupported, RawOn, RegistryValueKind.Binary);
            }
            Registry.CurrentUser.CreateSubKey(Endpoint(id) + @"\FxProperties")!.Dispose();
            return id;
        }

        // What Equalizer APO's Device Selector writes for a ticked microphone in its default mode.
        public void AttachByDeviceSelector(string id)
        {
            SetFx(id, ProductConstants.Sfx, ProductConstants.EqualizerApoPreMixClsid);
            using (var fx = Key(id, "FxProperties"))
            {
                fx.SetValue(ProductConstants.SfxModes, new[] { ProductConstants.DefaultProcessingMode }, RegistryValueKind.MultiString);
            }
            using var child = Registry.CurrentUser.CreateSubKey($@"{root}\{ProductConstants.ChildApoRoot}\{id}")!;
            child.SetValue(ProductConstants.PreMixChild, string.Empty, RegistryValueKind.String);
            child.SetValue(ProductConstants.ChildVersion, "2", RegistryValueKind.String);
        }

        public string? Fx(string id, string name)
        {
            using var fx = Key(id, "FxProperties");
            return fx.GetValue(name) as string;
        }

        public string? FxModes(string id)
        {
            using var fx = Key(id, "FxProperties");
            return (fx.GetValue(ProductConstants.MfxModes) as string[])?.Single();
        }

        public void SetFx(string id, string name, string value)
        {
            using var fx = Key(id, "FxProperties");
            fx.SetValue(name, value, RegistryValueKind.String);
        }

        public void SetFxModes(string id, string mode)
        {
            using var fx = Key(id, "FxProperties");
            fx.SetValue(ProductConstants.MfxModes, new[] { mode }, RegistryValueKind.MultiString);
        }

        public void DeleteFx(string id, string name)
        {
            using var fx = Key(id, "FxProperties");
            fx.DeleteValue(name, throwOnMissingValue: false);
        }

        public void SetChild(string id, string name, string value)
        {
            using var child = Registry.CurrentUser.OpenSubKey($@"{root}\{ProductConstants.ChildApoRoot}\{id}", writable: true)!;
            child.SetValue(name, value, RegistryValueKind.String);
        }

        public void DeleteChild(string id) =>
            Registry.CurrentUser.DeleteSubKeyTree($@"{root}\{ProductConstants.ChildApoRoot}\{id}", throwOnMissingSubKey: false);

        public bool HasChild(string id)
        {
            using var child = Registry.CurrentUser.OpenSubKey($@"{root}\{ProductConstants.ChildApoRoot}\{id}");
            return child is not null;
        }

        public int FxValueCount(string id)
        {
            using var fx = Key(id, "FxProperties");
            return fx.ValueCount;
        }

        public string? Name(string id)
        {
            using var properties = Key(id, "Properties");
            return properties.GetValue(ProductConstants.ConnectionName) as string;
        }

        public void SetName(string id, string name)
        {
            using var properties = Key(id, "Properties");
            properties.SetValue(ProductConstants.ConnectionName, name, RegistryValueKind.String);
        }

        public byte[]? Raw(string id)
        {
            using var properties = Key(id, "Properties");
            return properties.GetValue(ProductConstants.RawProcessingSupported) as byte[];
        }

        private string Endpoint(string id) => $@"{root}\{ProductConstants.CaptureRoot}\{id}";

        private RegistryKey Key(string id, string sub) => Registry.CurrentUser.OpenSubKey($@"{Endpoint(id)}\{sub}", writable: true)!;
    }
}
