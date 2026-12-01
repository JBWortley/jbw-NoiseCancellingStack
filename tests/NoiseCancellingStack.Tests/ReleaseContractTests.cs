// SPDX-License-Identifier: MIT
using System.Xml.Linq;
using Xunit;

namespace NoiseCancellingStack.Tests;

public sealed class ReleaseContractTests
{
    private static readonly string Root = FindRepositoryRoot();

    [Fact]
    public void Version121_IsConsistentAcrossReleaseInputs()
    {
        Assert.Equal("1.3.0", ProductConstants.ProductVersion);

        var project = XDocument.Load(Path("src", "NoiseCancellingStack.Manager", "NoiseCancellingStack.Manager.csproj"));
        Assert.Equal("1.3.0", project.Descendants("Version").Single().Value);
        Assert.Equal("1.3.0.0", project.Descendants("AssemblyVersion").Single().Value);
        Assert.Equal("1.3.0.0", project.Descendants("FileVersion").Single().Value);

        var manifest = XDocument.Load(Path("src", "NoiseCancellingStack.Manager", "app.manifest"));
        XNamespace assemblyNamespace = "urn:schemas-microsoft-com:asm.v1";
        Assert.Equal(
            "1.3.0.0",
            manifest.Descendants(assemblyNamespace + "assemblyIdentity").Single().Attribute("version")?.Value);

        Assert.Contains("#define AppVersion \"1.3.0\"", Read("installer", "NoiseCancellingStack.iss"), StringComparison.Ordinal);
        Assert.Contains("$appVersion = '1.3.0'", Read("scripts", "build.ps1"), StringComparison.Ordinal);
    }

    [Fact]
    public void Installer_PackagesBothProcessorsAndNativeNotices()
    {
        var installer = Read("installer", "NoiseCancellingStack.iss");

        Assert.Contains("artifacts\\payload\\rnnoise_mono.dll", installer, StringComparison.Ordinal);
        Assert.Contains("artifacts\\payload\\webrtc_apm_16k.dll", installer, StringComparison.Ordinal);
        Assert.Contains("WebRTC-LICENSE.txt", installer, StringComparison.Ordinal);
        Assert.Contains("WebRTC-PATENTS.txt", installer, StringComparison.Ordinal);
        Assert.Contains("FST-LICENSE.txt", installer, StringComparison.Ordinal);
        Assert.Contains("WebRTC-Ooura-LICENSE.txt", installer, StringComparison.Ordinal);
        Assert.Contains("WebRTC-FFT-LICENSE.txt", installer, StringComparison.Ordinal);
        Assert.Contains("WebRTC-PFFFT-LICENSE.txt", installer, StringComparison.Ordinal);
        Assert.Contains("WebRTC-RNNoise-COPYING.txt", installer, StringComparison.Ordinal);

        var notices = Read("THIRD-PARTY-NOTICES.md");
        Assert.Contains("Ooura FFT", notices, StringComparison.Ordinal);
        Assert.Contains("WebRTC FFT", notices, StringComparison.Ordinal);
        Assert.Contains("PFFFT", notices, StringComparison.Ordinal);
        Assert.Contains("WebRTC RNNoise", notices, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_CompilesNativePayloadBeforeManagerAndEmbedsItsHash()
    {
        var build = Read("scripts", "build.ps1");
        var nativeBuild = build.IndexOf("build-native.ps1", StringComparison.Ordinal);
        var publish = build.IndexOf("dotnet publish", StringComparison.Ordinal);

        Assert.True(nativeBuild >= 0, "Release build must invoke build-native.ps1.");
        Assert.True(publish > nativeBuild, "Native payload must be built before manager publish.");
        Assert.Contains("WebRtcApmPluginSha256", build, StringComparison.Ordinal);
        Assert.Contains(
            "webrtc-audio-processing-3a6b666a906da6cb3c6f9d474fab21c2ba739f22.zip",
            build,
            StringComparison.Ordinal);
        Assert.Contains("Copy-Item", build, StringComparison.Ordinal);
    }

    [Fact]
    public void Installer_MovesLoadedPayloadsAsideInsteadOfFailingOnFilesInUse()
    {
        // audiodg keeps payload DLLs mapped while microphones are open; an upgrade must not need it closed.
        var installer = Read("installer", "NoiseCancellingStack.iss");
        foreach (var payload in new[] { @"{app}\apo\ncs_aec_apo.dll", @"{app}\plugins\rnnoise_mono.dll", @"{app}\plugins\webrtc_apm_16k.dll" })
        {
            Assert.Contains($"MovePayloadAside(ExpandConstant('{payload}'))", installer, StringComparison.Ordinal);
        }
        var install = installer.IndexOf("if CurStep = ssInstall then", StringComparison.Ordinal);
        var postInstall = installer.IndexOf("if CurStep = ssPostInstall then", StringComparison.Ordinal);
        Assert.True(install >= 0 && install < postInstall, "Payloads must be moved aside before files are copied.");
        Assert.Contains("procedure DeinitializeSetup", installer, StringComparison.Ordinal);
        Assert.Contains(@"Type: files; Name: ""{app}\apo\*.replaced-*""", installer, StringComparison.Ordinal);
        Assert.Contains(@"Type: files; Name: ""{app}\plugins\*.replaced-*""", installer, StringComparison.Ordinal);
    }

    [Fact]
    public void Uninstall_FinishesWhenOnlyOtherProgramsChangedSettings()
    {
        var installer = Read("installer", "NoiseCancellingStack.iss");
        var step = installer[installer.IndexOf("procedure CurUninstallStepChanged", StringComparison.Ordinal)..];
        static string Block(string text, string condition)
        {
            var start = text.IndexOf(condition, StringComparison.Ordinal);
            Assert.True(start >= 0, $"Missing: {condition}");
            var end = text.IndexOf("\n      end;", start, StringComparison.Ordinal);
            return text[start..end];
        }
        // Hard failure (1), any code the manager never returns (a crash), and our own value left
        // unrestored (3) keep the manager for recovery...
        Assert.Contains("Abort;", Block(step, "if (ResultCode <> 0) and (ResultCode <> 2) and (ResultCode <> 3) then"), StringComparison.Ordinal);
        Assert.Contains("Abort;", Block(step, "if ResultCode = 3 then"), StringComparison.Ordinal);
        Assert.DoesNotContain("if ResultCode = 1 then", step, StringComparison.Ordinal);
        // ...but settings another program changed (2) must never trap the user in the installation.
        Assert.DoesNotContain("Abort", Block(step, "if ResultCode = 2 then"), StringComparison.Ordinal);
        Assert.Contains("Microphone manager uninstall finished with exit code %d.", step, StringComparison.Ordinal);

        var program = string.Concat(Read("src", "NoiseCancellingStack.Manager", "Program.cs").Where(c => !char.IsWhiteSpace(c)));
        Assert.Contains("report.RollbackIncomplete?ExitRollbackIncomplete:report.HasWarnings?ExitWarnings:ExitSuccess", program, StringComparison.Ordinal);
        Assert.Contains("ExitRollbackIncomplete=3", program, StringComparison.Ordinal);
    }

    [Fact]
    public void Installer_NeverBlocksAnUnattendedRunOnADialog()
    {
        var installer = Read("installer", "NoiseCancellingStack.iss");
        // Every dialog honours /SUPPRESSMSGBOXES, except the NVIDIA Broadcast question, which is
        // only reached when setup is not silent.
        var plain = installer.Split("MsgBox(").Skip(1).Count() - installer.Split("SuppressibleMsgBox(").Skip(1).Count();
        Assert.Equal(1, plain);
        Assert.Contains("if MsgBox(NvidiaBroadcastWarningText(), mbError, MB_YESNO) = IDNO then", installer, StringComparison.Ordinal);
        // The manager's outcome reaches the /LOG file of an unattended install.
        Assert.Contains("Microphone manager install finished with exit code %d.", installer, StringComparison.Ordinal);

        // Equalizer APO's installer hangs forever in session 0 (SYSTEM deployments): setup must
        // refuse before running it, and only when it would have to run it.
        var prepare = installer[installer.IndexOf("function PrepareToInstall", StringComparison.Ordinal)..];
        var guard = prepare.IndexOf("if RunsInServiceSession() then", StringComparison.Ordinal);
        Assert.True(guard > prepare.IndexOf("if Version = '' then", StringComparison.Ordinal), "The session 0 guard must apply only when Equalizer APO is absent.");
        Assert.True(guard < prepare.IndexOf("ExtractTemporaryFile(ApoInstallerName)", StringComparison.Ordinal), "The session 0 guard must run before Equalizer APO's installer.");
        Assert.Contains("(SessionId = 0)", installer, StringComparison.Ordinal);
    }

    [Fact]
    public void Installer_IsHardenedAgainstStaffMachineEdgeCases()
    {
        var installer = Read("installer", "NoiseCancellingStack.iss");

        // Windows on Arm: refuse up front instead of installing x64 effects its audio engine cannot load.
        Assert.Contains("ArchitecturesAllowed=x64os", installer, StringComparison.Ordinal);
        Assert.Contains("ArchitecturesInstallIn64BitMode=x64os", installer, StringComparison.Ordinal);
        Assert.DoesNotContain("x64compatible", installer, StringComparison.Ordinal);

        // No two setups or uninstalls at once.
        Assert.Contains(@"SetupMutex=NoiseCancellingStackSetup,Global\NoiseCancellingStackSetup", installer, StringComparison.Ordinal);

        // Every executable and DLL still loaded at uninstall is removed at the next restart.
        foreach (var line in installer.Split('\n').Where(item => item.StartsWith("Source:", StringComparison.Ordinal)
            && (item.Contains(".dll\"", StringComparison.Ordinal) || item.Contains("Exe}\"", StringComparison.Ordinal))))
        {
            Assert.Contains("uninsrestartdelete", line, StringComparison.Ordinal);
        }

        // Equalizer APO's update prompts are turned off for an Equalizer APO this setup installed, and
        // a later 1.4 release the user accepted is still accepted (same rule as the manager).
        var prepare = installer[installer.IndexOf("function PrepareToInstall", StringComparison.Ordinal)..];
        Assert.True(prepare.IndexOf("DisableEqualizerApoUpdateCheck();", StringComparison.Ordinal)
            > prepare.IndexOf("Exec(", StringComparison.Ordinal));
        Assert.Contains("'-u'", installer, StringComparison.Ordinal);
        Assert.Contains("if not IsCompatibleApoVersion(Version) then", installer, StringComparison.Ordinal);
        Assert.DoesNotContain("if Version <> RequiredApoVersion", installer, StringComparison.Ordinal);

        // The uninstaller removes leftover echo canceller references itself, including when the
        // manager is missing, and only ever for the product's own CLSID.
        var uninstall = installer[installer.IndexOf("procedure CurUninstallStepChanged", StringComparison.Ordinal)..];
        Assert.Contains("if not FileExists(ExpandConstant('{app}\\{#ManagerExe}')) then\n      RemoveEchoCancellerReferences()", uninstall, StringComparison.Ordinal);
        Assert.True(installer.Split("RemoveEchoCancellerReferences();").Length - 1 >= 1);
        Assert.Contains($"'{ProductConstants.EchoCancellerClsid}'", installer, StringComparison.Ordinal);
        Assert.Contains($"'{ProductConstants.Mfx}'", installer, StringComparison.Ordinal);
    }

    [Fact]
    public void Installer_ExplainsEqualizerApoDeviceSelectorBeforeItOpens()
    {
        var installer = Read("installer", "NoiseCancellingStack.iss");
        var note = installer.IndexOf("its own \"Device Selector\" window", StringComparison.Ordinal);
        var launch = installer.IndexOf("ExtractTemporaryFile(ApoInstallerName)", StringComparison.Ordinal);
        Assert.True(note >= 0 && note < launch, "The Device Selector note must come before Equalizer APO's installer runs.");
        Assert.Contains("Leave your speakers and headphones unticked", installer, StringComparison.Ordinal);
        // Equalizer APO disables OK until a tick changes, so "close it with OK" made people tick
        // devices. The note must send them to Cancel.
        Assert.Contains("Do not tick anything there. Click Cancel.", installer, StringComparison.Ordinal);
        Assert.DoesNotContain("with OK and answer", installer, StringComparison.Ordinal);
    }

    [Fact]
    public void MicrophonePickers_InSetupAndTrayShareTheManagersChoice()
    {
        var installer = Read("installer", "NoiseCancellingStack.iss");
        // Setup's page comes after the licence, is skipped when no microphone is connected, and hands
        // the unticked microphones to the manager; a silent setup keeps the recorded choice.
        Assert.Contains("CreateInputOptionPage(wpLicense,", installer, StringComparison.Ordinal);
        Assert.Contains("Trim('install --quiet ' + MicrophoneArgument())", installer, StringComparison.Ordinal);
        Assert.Contains("'--exclude-microphones=' + List", installer, StringComparison.Ordinal);
        Assert.Contains("if WizardSilent() or (GetArrayLength(MicrophoneIds) = 0) then", installer, StringComparison.Ordinal);
        Assert.Contains($"MicExcludedValue = '{ProductConstants.ExcludedMicrophonesValue}'", installer, StringComparison.Ordinal);
        Assert.Contains($"MicAppliedExcludedValue = '{ProductConstants.AppliedExcludedMicrophonesValue}'", installer, StringComparison.Ordinal);
        Assert.Contains($"MicCaptureRoot = '{ProductConstants.CaptureRoot}'", installer, StringComparison.Ordinal);
        Assert.Contains($"MicConnectionNameProperty = '{ProductConstants.ConnectionName}'", installer, StringComparison.Ordinal);
        Assert.Contains($"MicDeviceNameProperty = '{ProductConstants.DeviceName}'", installer, StringComparison.Ordinal);
        Assert.Contains($"MicUserControlKey = '{ProductConstants.UserControlKey}'", installer, StringComparison.Ordinal);

        // The tray icon writes the same value under the same key, and reads the applied list.
        var tray = Read("native", "webrtc-apm-vst2", "tray", "ncs_tray.cpp");
        Assert.Contains($"kExcludedValue[] = L\"{ProductConstants.ExcludedMicrophonesValue}\"", tray, StringComparison.Ordinal);
        Assert.Contains($"kAppliedExcludedValue[] = L\"{ProductConstants.AppliedExcludedMicrophonesValue}\"", tray, StringComparison.Ordinal);
        Assert.Contains("REG_MULTI_SZ", tray, StringComparison.Ordinal);
        Assert.Contains("L\"Microphones\"", tray, StringComparison.Ordinal);
        // It lists the machine's endpoints from the registry, as setup and the manager do. Windows'
        // audio API would show a remote session's redirected devices instead (found in Windows Sandbox).
        Assert.Contains($"kCaptureRoot[] = L\"{ProductConstants.CaptureRoot.Replace(@"\", @"\\", StringComparison.Ordinal)}\"", tray, StringComparison.Ordinal);
        Assert.Contains($"kConnectionNameProperty[] = L\"{ProductConstants.ConnectionName}\"", tray, StringComparison.Ordinal);
        Assert.Contains($"kDeviceNameProperty[] = L\"{ProductConstants.DeviceName}\"", tray, StringComparison.Ordinal);
        Assert.DoesNotContain("EnumAudioEndpoints", tray, StringComparison.Ordinal);

        // The watcher applies a tray choice under the operation lock, never by waiting on it.
        var watcher = Read("src", "NoiseCancellingStack.Manager", "RawCaptureWatcher.cs");
        Assert.Contains("mutex.WaitOne(TimeSpan.Zero)", watcher, StringComparison.Ordinal);
        Assert.Contains("MicrophoneChoice.IsPending(hklm)", watcher, StringComparison.Ordinal);
    }

    [Fact]
    public void Installer_RegistersEchoCancellerApoAsComServer()
    {
        var installer = Read("installer", "NoiseCancellingStack.iss");
        var line = installer.Split('\n').Single(item =>
            item.StartsWith("Source:", StringComparison.Ordinal) && item.Contains("ncs_aec_apo.dll", StringComparison.Ordinal));
        Assert.Contains("artifacts\\payload\\ncs_aec_apo.dll", line, StringComparison.Ordinal);
        Assert.Contains("{app}\\apo", line, StringComparison.Ordinal);
        Assert.Contains("regserver", line, StringComparison.Ordinal);
        // The manager must look for the APO exactly where setup installs and registers it.
        Assert.EndsWith(
            System.IO.Path.Combine("apo", "ncs_aec_apo.dll"),
            ProductConstants.EchoCancellerPath,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Build_PinsRenderPatchAndEmbedsEchoCancellerHash()
    {
        var build = Read("scripts", "build.ps1");
        Assert.Contains("EchoCancellerApoSha256", build, StringComparison.Ordinal);
        Assert.True(
            build.IndexOf("-p:EchoCancellerApoSha256", StringComparison.Ordinal)
                > build.IndexOf("build-native.ps1", StringComparison.Ordinal),
            "The echo canceller hash must come from the native build.");

        var nativeBuild = Read("scripts", "build-native.ps1");
        Assert.Contains("webrtc-single-threaded-render.patch", nativeBuild, StringComparison.Ordinal);
        Assert.Contains("FCA79C76243FCE3B80D56012570BC229EED87DFB423AD37E482D3A7DDAE390BA", nativeBuild, StringComparison.Ordinal);
        Assert.Contains("ncs_aec_apo.dll", nativeBuild, StringComparison.Ordinal);
        Assert.Contains("aec-apo-smoke", nativeBuild, StringComparison.Ordinal);
    }

    [Fact]
    public void Documentation_DisclosesEchoCancellationScopeAndLimits()
    {
        var readme = Read("README.md");
        foreach (var expected in new[] { "echo cancellation", "Windows 11", "DisableEchoCancellation", "headset", "19 kHz" })
        {
            Assert.Contains(expected, readme, StringComparison.OrdinalIgnoreCase);
        }
        var changelog = Read("CHANGELOG.md");
        Assert.Contains("## 1.2.0", changelog, StringComparison.Ordinal);
        Assert.Contains("9 ms", changelog, StringComparison.Ordinal);
        Assert.Contains("MFX", Read("docs", "SAFETY.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void UserDocumentation_ExplainsExclusiveRoutingAndPassThrough()
    {
        foreach (var relativePath in new[] { "README.md", "docs/ARCHITECTURE.md", "docs/SAFETY.md" })
        {
            var document = File.ReadAllText(System.IO.Path.Combine(Root, relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar)));
            Assert.Contains("16 kHz", document, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("48 kHz", document, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("pass-through", document, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ReleaseNotes_DiscloseLatencyAndDoubleSuppressionRisk()
    {
        var changelog = Read("CHANGELOG.md");
        Assert.Contains("10 ms", changelog, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("double suppression", changelog, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Installer_WarnsAboutNvidiaBroadcastOnlyWhenInteractive()
    {
        var installer = Read("installer", "NoiseCancellingStack.iss");
        var start = installer.IndexOf("BEGIN NVIDIA Broadcast coexistence warning", StringComparison.Ordinal);
        var end = installer.IndexOf("END NVIDIA Broadcast coexistence warning", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "The NVIDIA Broadcast warning must stay in one delimited block.");
        var block = installer[start..end];

        // Detection: uninstall entries in both registry views, the program, and the virtual microphone.
        Assert.Contains("'NVIDIA Broadcast'", block, StringComparison.Ordinal);
        Assert.Contains(@"'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'", block, StringComparison.Ordinal);
        Assert.Contains("RegGetSubkeyNames(RootKey, UninstallKeysRoot, Names)", block, StringComparison.Ordinal);
        Assert.Contains("FindNvidiaBroadcastUninstallEntries(HKLM64,", block, StringComparison.Ordinal);
        Assert.Contains("FindNvidiaBroadcastUninstallEntries(HKLM32,", block, StringComparison.Ordinal);
        Assert.Contains(@"{commonpf64}\NVIDIA Corporation\NVIDIA Broadcast", block, StringComparison.Ordinal);
        // The virtual microphone is read with the same registry names the manager uses.
        Assert.Contains($"'{ProductConstants.CaptureRoot}'", block, StringComparison.Ordinal);
        Assert.Contains($"'{ProductConstants.DeviceName}'", block, StringComparison.Ordinal);

        // The warning explains the risk and the tray switch, and runs before installation.
        Assert.Contains("process your voice more than once", block, StringComparison.Ordinal);
        Assert.Contains("\"Filter microphones\"", block, StringComparison.Ordinal);
        Assert.Contains("Result := ConfirmNvidiaBroadcastCoexistence();", block, StringComparison.Ordinal);
        Assert.Single(installer.Split("function InitializeSetup(", StringSplitOptions.None).Skip(1));

        // It is always logged, and a silent setup exits before the message box and is never blocked.
        var log = block.IndexOf("Log('NVIDIA Broadcast detected", StringComparison.Ordinal);
        var silent = block.IndexOf("if WizardSilent() then", StringComparison.Ordinal);
        var silentExit = block.IndexOf("exit;", silent, StringComparison.Ordinal);
        var prompt = block.IndexOf("MsgBox(NvidiaBroadcastWarningText()", StringComparison.Ordinal);
        Assert.True(log >= 0 && log < silent, "Detection must be logged before the silent-mode check.");
        Assert.True(silent >= 0 && silentExit > silent && silentExit < prompt, "A silent setup must exit before the warning is shown.");
        Assert.Single(block.Split("MsgBox(", StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void Documentation_ExplainsRunningAlongsideNvidiaBroadcast()
    {
        var readme = Read("README.md");
        var compatibility = readme.IndexOf("## Application compatibility", StringComparison.Ordinal);
        var start = readme.IndexOf("## Running alongside NVIDIA Broadcast", StringComparison.Ordinal);
        Assert.True(compatibility >= 0 && start > compatibility, "The coexistence section must follow Application compatibility.");
        var next = readme.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        var section = next < 0 ? readme[start..] : readme[start..next];
        foreach (var expected in new[]
        {
            "Microphone (NVIDIA Broadcast)", "Speakers (NVIDIA Broadcast)", "leaves the virtual microphones",
            "Double processing", "Echo cancellation", "Latency", "one or the other", "**Filter microphones**", "Setup shows a warning",
        })
        {
            Assert.Contains(expected, section, StringComparison.Ordinal);
        }

        Assert.Contains("NVIDIA Broadcast", Read("docs", "SAFETY.md"), StringComparison.Ordinal);
        var changelog = Read("CHANGELOG.md");
        var latest = changelog.IndexOf("## 1.3.0", StringComparison.Ordinal);
        var patch = changelog.IndexOf("## 1.2.1", StringComparison.Ordinal);
        var minor = changelog.IndexOf("## 1.2.0", StringComparison.Ordinal);
        Assert.True(latest >= 0 && latest < patch && patch < minor, "1.3.0 must be the newest changelog section, then 1.2.1.");
        Assert.Contains("NVIDIA Broadcast", changelog[patch..minor], StringComparison.Ordinal);
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path(parts));

    private static string Path(params string[] parts) =>
        parts.Aggregate(Root, System.IO.Path.Combine);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(System.IO.Path.Combine(directory.FullName, "NoiseCancellingStack.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName
            ?? throw new DirectoryNotFoundException("Could not locate the repository root.");
    }
}
