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

    private (InstallState State, OperationReport Report) Attach(bool reattachReleased = false)
    {
        var store = Store();
        var state = store.Load();
        var report = Manager(store).AttachAll(state, reattachReleased);
        store.Save(state);
        return (store.Load(), report);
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

        var (afterInstall, _) = Attach(reattachReleased: true);
        Assert.Single(afterInstall.Endpoints);   // an explicit install filters it again
        Assert.Empty(afterInstall.ReleasedEndpoints);
        Assert.Equal(ProductConstants.EqualizerApoPreMixClsid, registry.Fx(mic, ProductConstants.Sfx));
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
