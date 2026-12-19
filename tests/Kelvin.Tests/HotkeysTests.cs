using Kelvin.Core;
using Kelvin.Data;
using Xunit;

namespace Kelvin.Tests;

public class HotkeysTests
{
    private sealed class HotkeyHarness : IDisposable
    {
        public TempWorkspace Workspace { get; } = new();
        public FakeHardware Hardware { get; } = new();
        public FakeSensors Sensors { get; } = new();
        public ProfileStore Profiles { get; }
        public SettingsStore Settings { get; }
        public Logger Logger { get; }
        public FanController Controller { get; }

        public HotkeyHarness()
        {
            Profiles = ProfileStore.Load(Workspace.Directory);
            Settings = SettingsStore.Load(Workspace.Directory);
            Logger = new Logger(Path.Combine(Workspace.Directory, "logs"));
            Controller = new FanController(Sensors, Hardware, null, null, Profiles, Settings, Logger);
        }

        public void Dispose()
        {
            Controller.Dispose();
            Workspace.Dispose();
        }
    }

    [Fact]
    public void Defaults_AreF1F2F3_ForUpDownAndCycle()
    {
        using var workspace = new TempWorkspace();
        SettingsStore store = SettingsStore.Load(workspace.Directory);
        AppSettings settings = store.Snapshot();

        Assert.Equal(3, settings.Hotkeys.Count);

        HotkeyBinding up = settings.Hotkeys.Single(h => h.Action == HotkeyAction.FanUp);
        HotkeyBinding down = settings.Hotkeys.Single(h => h.Action == HotkeyAction.FanDown);
        HotkeyBinding cycle = settings.Hotkeys.Single(h => h.Action == HotkeyAction.CycleProfile);

        Assert.Equal("F1", up.DisplayName);
        Assert.Equal(0x3B, up.ScanCode);
        Assert.Equal(0x70, up.VirtualKey);
        Assert.Equal("F2", down.DisplayName);
        Assert.Equal(0x3C, down.ScanCode);
        Assert.Equal(0x71, down.VirtualKey);
        Assert.Equal("F3", cycle.DisplayName);
        Assert.Equal(0x3D, cycle.ScanCode);
        Assert.Equal(0x72, cycle.VirtualKey);

        Assert.All(settings.Hotkeys, h =>
        {
            Assert.Equal(HotkeySource.KeyboardHook, h.Source);
            Assert.Equal(HotkeyModifiers.None, h.Modifiers);
            Assert.False(h.Extended);
            Assert.True(h.IsAssigned);
        });
    }

    [Fact]
    public void Settings_OldFileWithoutHotkeys_GetsDefaults_AndCloneIsIndependent()
    {
        using var workspace = new TempWorkspace();
        File.WriteAllText(Path.Combine(workspace.Directory, "settings.json"), "{\"Profile\":\"Balanced\"}");

        SettingsStore store = SettingsStore.Load(workspace.Directory);
        AppSettings settings = store.Snapshot();
        Assert.Equal(new[] { "F1", "F2", "F3" }, settings.Hotkeys.Select(h => h.DisplayName).ToArray());

        AppSettings clone = store.Snapshot();
        clone.Hotkeys[0].ScanCode = 0x3E;
        clone.Hotkeys[0].VirtualKey = 0x73;
        clone.Hotkeys[0].Normalize(HotkeyAction.FanUp);
        Assert.Equal("F1", store.Snapshot().Hotkeys[0].DisplayName);
        Assert.Equal("F4", clone.Hotkeys[0].DisplayName);
    }

    [Fact]
    public void Settings_ReassignmentAndDisable_PersistAcrossReload()
    {
        using var workspace = new TempWorkspace();
        SettingsStore store = SettingsStore.Load(workspace.Directory);

        Assert.True(store.Update(s =>
        {
            HotkeyBinding up = s.Hotkeys.First(h => h.Action == HotkeyAction.FanUp);
            up.Source = HotkeySource.KeyboardHook;
            up.ScanCode = 0x3E;      // F4 scan code
            up.VirtualKey = 0x73;    // F4 virtual key
            up.Extended = false;
            up.Modifiers = HotkeyModifiers.Shift;
        }));

        AppSettings reloaded = SettingsStore.Load(workspace.Directory).Snapshot();
        HotkeyBinding saved = reloaded.Hotkeys.First(h => h.Action == HotkeyAction.FanUp);
        Assert.Equal("SHIFT+F4", saved.DisplayName);
        Assert.Equal(HotkeyModifiers.Shift, saved.Modifiers);

        Assert.True(store.Update(s => s.Hotkeys.First(h => h.Action == HotkeyAction.FanDown).MakeUnassigned()));
        AppSettings afterDisable = SettingsStore.Load(workspace.Directory).Snapshot();
        HotkeyBinding disabled = afterDisable.Hotkeys.First(h => h.Action == HotkeyAction.FanDown);
        Assert.False(disabled.IsAssigned);
        Assert.Equal("Unassigned", disabled.DisplayName);
        Assert.Equal(HotkeySource.None, disabled.Source);

        // Other slots keep their assignments.
        Assert.Equal("SHIFT+F4", afterDisable.Hotkeys.First(h => h.Action == HotkeyAction.FanUp).DisplayName);
        Assert.Equal("F3", afterDisable.Hotkeys.First(h => h.Action == HotkeyAction.CycleProfile).DisplayName);
    }

    [Fact]
    public void Matcher_MatchesScanCodeExtendedAndModifiers()
    {
        HotkeyBinding f1 = HotkeyDefaults.DefaultBinding(HotkeyAction.FanUp);

        Assert.True(HotkeyMatcher.Matches(f1, new HotkeyInput(HotkeySource.KeyboardHook, 0x3B, 0x70, false, HotkeyModifiers.None)));
        Assert.True(HotkeyMatcher.Matches(f1, new HotkeyInput(HotkeySource.RawInput, 0x3B, 0x70, false, HotkeyModifiers.None)));
        Assert.False(HotkeyMatcher.Matches(f1, new HotkeyInput(HotkeySource.KeyboardHook, 0x3B, 0x70, false, HotkeyModifiers.Control)));
        Assert.False(HotkeyMatcher.Matches(f1, new HotkeyInput(HotkeySource.KeyboardHook, 0x3B, 0x70, true, HotkeyModifiers.None)));
        Assert.False(HotkeyMatcher.Matches(f1, new HotkeyInput(HotkeySource.KeyboardHook, 0x3C, 0x71, false, HotkeyModifiers.None)));

        var shifted = new HotkeyBinding
        {
            Action = HotkeyAction.CycleProfile,
            Source = HotkeySource.KeyboardHook,
            ScanCode = 0x2F,
            VirtualKey = 0x56,
            Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift
        };
        Assert.True(HotkeyMatcher.Matches(shifted, new HotkeyInput(HotkeySource.KeyboardHook, 0x2F, 0x56, false,
            HotkeyModifiers.Control | HotkeyModifiers.Shift)));
        Assert.False(HotkeyMatcher.Matches(shifted, new HotkeyInput(HotkeySource.KeyboardHook, 0x2F, 0x56, false,
            HotkeyModifiers.Control)));
    }

    [Fact]
    public void Matcher_SupportsVirtualKeyFallback_RawHid_AndWmiBindings()
    {
        var virtualOnly = new HotkeyBinding
        {
            Action = HotkeyAction.FanUp,
            Source = HotkeySource.KeyboardHook,
            ScanCode = 0,
            VirtualKey = 0x70
        };
        virtualOnly.Normalize(HotkeyAction.FanUp);
        Assert.True(HotkeyMatcher.Matches(virtualOnly, new HotkeyInput(HotkeySource.KeyboardHook, 0, 0x70, false, HotkeyModifiers.None)));
        Assert.False(HotkeyMatcher.Matches(virtualOnly, new HotkeyInput(HotkeySource.KeyboardHook, 0, 0x71, false, HotkeyModifiers.None)));

        var rawHid = new HotkeyBinding
        {
            Action = HotkeyAction.FanDown,
            Source = HotkeySource.RawInput,
            RawSignature = "HID:02-51-00",
            Modifiers = HotkeyModifiers.None
        };
        rawHid.Normalize(HotkeyAction.FanDown);
        Assert.Equal("HID 02 51 00", rawHid.DisplayName);
        Assert.True(HotkeyMatcher.Matches(rawHid, new HotkeyInput(HotkeySource.RawInput, 0, 0, false,
            HotkeyModifiers.None, "HID:02-51-00")));
        Assert.False(HotkeyMatcher.Matches(rawHid, new HotkeyInput(HotkeySource.RawInput, 0, 0, false,
            HotkeyModifiers.None, "HID:02-52-00")));
        Assert.False(HotkeyMatcher.Matches(rawHid, new HotkeyInput(HotkeySource.KeyboardHook, 0x3C, 0x71, false,
            HotkeyModifiers.None)));

        var wmi = new HotkeyBinding
        {
            Action = HotkeyAction.CycleProfile,
            Source = HotkeySource.WmiEvent,
            WmiFingerprint = "AWCCWmiEvent|Key=7"
        };
        wmi.Normalize(HotkeyAction.CycleProfile);
        Assert.True(HotkeyMatcher.Matches(wmi, new HotkeyInput(HotkeySource.WmiEvent, 0, 0, false,
            HotkeyModifiers.None, null, "AWCCWmiEvent|Key=7")));
        Assert.False(HotkeyMatcher.Matches(wmi, new HotkeyInput(HotkeySource.WmiEvent, 0, 0, false,
            HotkeyModifiers.None, null, "AWCCWmiEvent|Key=8")));
    }

    [Fact]
    public void SameKeyAs_DetectsDuplicateAssignments()
    {
        HotkeyBinding a = HotkeyDefaults.DefaultBinding(HotkeyAction.FanUp);
        HotkeyBinding b = HotkeyDefaults.DefaultBinding(HotkeyAction.FanDown);
        Assert.False(a.SameKeyAs(b));

        HotkeyBinding duplicate = b.Clone();
        duplicate.ScanCode = a.ScanCode;
        duplicate.VirtualKey = a.VirtualKey;
        duplicate.Extended = a.Extended;
        duplicate.Modifiers = a.Modifiers;
        Assert.True(a.SameKeyAs(duplicate));
        Assert.False(a.SameKeyAs(HotkeyDefaults.DefaultBinding(HotkeyAction.CycleProfile)));

        var raw1 = new HotkeyBinding { Source = HotkeySource.RawInput, RawSignature = "HID:02-51-00" };
        var raw2 = new HotkeyBinding { Source = HotkeySource.RawInput, RawSignature = "HID:02-51-00", Modifiers = HotkeyModifiers.Control };
        Assert.False(raw1.SameKeyAs(raw2));
    }

    [Fact]
    public void AwccConflict_DetectsConfiguredOverlayShortcut_AndDisabledWhenAwccNotRunning()
    {
        using var workspace = new TempWorkspace();
        string core = Path.Combine(workspace.Directory, "Alienware", "Alienware Command Center", "Core");
        Directory.CreateDirectory(core);
        File.WriteAllText(Path.Combine(core, "OrchestratorSettings.json"),
            "{\"AutoRun\":true,\"ShortcutKey\":89,\"ModifierKeys\":6}");

        var yShortcut = new HotkeyBinding
        {
            Source = HotkeySource.KeyboardHook,
            VirtualKey = 0x59,
            ScanCode = 0x2C,
            Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift
        };
        yShortcut.Normalize(HotkeyAction.FanUp);
        Assert.Equal("CTRL+SHIFT+Y", yShortcut.DisplayName);

        AwccConflictInfo? conflict = AwccConflictDetector.Check(yShortcut, workspace.Directory, awccRunning: true);
        Assert.NotNull(conflict);
        Assert.Equal("AWCC overlay shortcut", conflict!.Kind);
        Assert.Contains("CTRL+SHIFT+Y", conflict.Message);
        Assert.Null(AwccConflictDetector.Check(yShortcut, workspace.Directory, awccRunning: false));

        var plainY = HotkeyDefaults.DefaultBinding(HotkeyAction.FanUp);
        plainY.ScanCode = 0x2C;
        plainY.VirtualKey = 0x59;
        plainY.Normalize(HotkeyAction.FanUp);
        Assert.Null(AwccConflictDetector.Check(plainY, workspace.Directory, awccRunning: true));

        // Missing file falls back to the documented Ctrl+Shift+O overlay shortcut.
        var oShortcut = new HotkeyBinding
        {
            Source = HotkeySource.KeyboardHook,
            VirtualKey = 0x4F,
            ScanCode = 0x18,
            Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift
        };
        oShortcut.Normalize(HotkeyAction.FanUp);
        Assert.Null(AwccConflictDetector.Check(oShortcut, workspace.Directory, awccRunning: true));
        Assert.Null(AwccConflictDetector.Check(oShortcut, null, awccRunning: false));
    }

    [Fact]
    public void StepManual_AppliesFastUp_SlowDown_AndPanicOverride()
    {
        var state = new EngineState();

        EngineOutput first = CurveEngine.StepManual(state, 60, 50, 50, 1.0, 88, 83);
        Assert.Equal(60, first.Cpu.Duty, 6);
        Assert.Equal(60, first.Gpu.Duty, 6);
        Assert.False(first.Cpu.Panic);

        EngineOutput up = CurveEngine.StepManual(state, 80, 50, 50, 1.0, 88, 83);
        Assert.Equal(80, up.Cpu.Duty, 6);
        Assert.Equal(80, up.Gpu.Duty, 6);

        EngineOutput down = CurveEngine.StepManual(state, 50, 50, 50, 1.0, 88, 83);
        Assert.Equal(50, down.Cpu.Target, 6);
        Assert.Equal(78, down.Cpu.Duty, 6);
        Assert.Equal(78, down.Gpu.Duty, 6);

        EngineOutput panic = CurveEngine.StepManual(state, 40, 88, 80, 1.0, 88, 83);
        Assert.True(panic.Cpu.Panic);
        Assert.Equal(100, panic.Cpu.Duty, 6);
        Assert.False(panic.Gpu.Panic);
        Assert.Equal(40, panic.Gpu.Target, 6);
        Assert.Equal(76, panic.Gpu.Duty, 6);
    }

    [Fact]
    public void HandleHotkey_FanUpEntersManual_StepsByTen_AndDrivesFans()
    {
        using var h = new HotkeyHarness();
        h.Sensors.Snapshot = new SensorSnapshot(true, 65, true, 55);

        ControllerState initial = h.Controller.RunCycle(TimeSpan.FromSeconds(1));
        Assert.Equal(ProfileNames.Balanced, initial.Profile);
        Assert.Equal(new[] { 55, 38 }, h.Hardware.Boosts);

        // Average target is 46.5, which rounds to 50; +10 gives 60.
        HotkeyOutcome up = h.Controller.HandleHotkey(HotkeyAction.FanUp);
        Assert.Equal(ProfileNames.Manual, up.Profile);
        Assert.Equal(60, up.ManualDuty);
        Assert.Equal(60, up.CpuPercent);
        Assert.Equal(60, up.GpuPercent);
        Assert.Equal(ProfileNames.Manual, h.Settings.Snapshot().Profile);
        Assert.Equal(60, h.Settings.Snapshot().ManualDuty);

        ControllerState manual = h.Controller.RunCycle(TimeSpan.FromSeconds(1));
        Assert.True(manual.IsManual);
        Assert.Equal(60, manual.CpuDuty);
        Assert.Equal(60, manual.GpuDuty);
        Assert.Equal(new[] { 60, 60 }, h.Hardware.Boosts);

        HotkeyOutcome upAgain = h.Controller.HandleHotkey(HotkeyAction.FanUp);
        Assert.Equal(70, upAgain.ManualDuty);
        h.Controller.RunCycle(TimeSpan.FromSeconds(1));
        Assert.Equal(new[] { 70, 70 }, h.Hardware.Boosts);

        HotkeyOutcome down = h.Controller.HandleHotkey(HotkeyAction.FanDown);
        Assert.Equal(60, down.ManualDuty);
        ControllerState slowing = h.Controller.RunCycle(TimeSpan.FromSeconds(1));
        Assert.Equal(60, slowing.CpuTarget);
        Assert.Equal(68, slowing.CpuDuty);
        Assert.Equal(new[] { 68, 68 }, h.Hardware.Boosts);

        for (int i = 0; i < 4; i++)
            h.Controller.RunCycle(TimeSpan.FromSeconds(1));
        Assert.Equal(new[] { 60, 60 }, h.Hardware.Boosts);
    }

    [Fact]
    public void HandleHotkey_FanDown_EntersManual_AndClampsAtTwenty()
    {
        using var h = new HotkeyHarness();
        h.Sensors.Snapshot = new SensorSnapshot(true, 70, true, 60);
        h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        HotkeyOutcome first = h.Controller.HandleHotkey(HotkeyAction.FanDown);
        Assert.Equal(ProfileNames.Manual, first.Profile);
        Assert.True(first.ManualDuty <= 60);

        for (int i = 0; i < 6; i++)
            first = h.Controller.HandleHotkey(HotkeyAction.FanDown);

        Assert.Equal(20, first.ManualDuty);
        Assert.Equal(20, h.Settings.Snapshot().ManualDuty);

        for (int i = 0; i < 25; i++)
            h.Controller.RunCycle(TimeSpan.FromSeconds(1));
        Assert.Equal(new[] { 20, 20 }, h.Hardware.Boosts);
    }

    [Fact]
    public void HandleHotkey_ManualMode_PanicStillForcesThatFanToHundred()
    {
        using var h = new HotkeyHarness();
        h.Sensors.Snapshot = new SensorSnapshot(true, 60, true, 50);
        h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        HotkeyOutcome manual = h.Controller.HandleHotkey(HotkeyAction.FanDown);
        int duty = manual.ManualDuty!.Value;
        Assert.True(duty >= 20 && duty <= 100);
        h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        h.Sensors.Snapshot = new SensorSnapshot(true, 90, true, 55);
        ControllerState state = h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        Assert.True(state.IsManual);
        Assert.True(state.CpuHot);
        Assert.False(state.GpuHot);
        Assert.Equal(100, h.Hardware.Boosts[0]);
        Assert.Equal(duty, h.Hardware.Boosts[1]);

        HotkeyOutcome preview = h.Controller.HandleHotkey(HotkeyAction.FanDown);
        Assert.Equal(100, preview.CpuPercent);
        Assert.Equal(Math.Max(20, duty - 10), preview.GpuPercent);
    }

    [Fact]
    public void HandleHotkey_CycleProfile_MovesSilentBalancedMax_ThenResumesFromManual()
    {
        using var h = new HotkeyHarness();
        h.Sensors.Snapshot = new SensorSnapshot(true, 55, true, 50);
        h.Controller.SetProfile(ProfileNames.Silent);
        h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        HotkeyOutcome second = h.Controller.HandleHotkey(HotkeyAction.CycleProfile);
        Assert.Equal(ProfileNames.Balanced, second.Profile);
        Assert.Equal(ProfileNames.Balanced, h.Settings.Snapshot().Profile);

        HotkeyOutcome third = h.Controller.HandleHotkey(HotkeyAction.CycleProfile);
        Assert.Equal(ProfileNames.Max, third.Profile);
        Assert.Equal(100, third.CpuPercent);
        Assert.Equal(100, third.GpuPercent);

        h.Controller.RunCycle(TimeSpan.FromSeconds(1));
        Assert.Equal(new[] { 100, 100 }, h.Hardware.Boosts);

        HotkeyOutcome fourth = h.Controller.HandleHotkey(HotkeyAction.CycleProfile);
        Assert.Equal(ProfileNames.Silent, fourth.Profile);

        // Manual entered from Silent: the cycle key moves to Balanced.
        h.Controller.HandleHotkey(HotkeyAction.FanUp);
        Assert.Equal(ProfileNames.Manual, h.Settings.Snapshot().Profile);
        HotkeyOutcome fromManual = h.Controller.HandleHotkey(HotkeyAction.CycleProfile);
        Assert.Equal(ProfileNames.Balanced, fromManual.Profile);

        // Custom is not part of the cycle; it falls back to Silent.
        h.Controller.SetProfile(ProfileNames.Custom);
        HotkeyOutcome fromCustom = h.Controller.HandleHotkey(HotkeyAction.CycleProfile);
        Assert.Equal(ProfileNames.Silent, fromCustom.Profile);
    }
}
