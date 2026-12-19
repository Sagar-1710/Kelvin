using Kelvin.Core;
using Kelvin.Data;
using Xunit;

namespace Kelvin.Tests;

public class FanControllerTests
{
    private sealed class Harness : IDisposable
    {
        public TempWorkspace Workspace { get; } = new();
        public FakeHardware Hardware { get; } = new();
        public FakeSensors Sensors { get; } = new();
        public ProfileStore Profiles { get; }
        public SettingsStore Settings { get; }
        public Logger Logger { get; }
        public FanController Controller { get; }

        public Harness()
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
    public void Balanced_DifferentTemperatures_DriveFansSeparately()
    {
        using var h = new Harness();
        h.Sensors.Snapshot = new SensorSnapshot(true, 75, true, 55);
        h.Hardware.Rpms = new[] { 5400, 4800 };

        ControllerState state = h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        Assert.Equal(75, h.Hardware.Boosts[0]);
        Assert.Equal(38, h.Hardware.Boosts[1]);
        Assert.Equal(75, state.CpuDuty);
        Assert.Equal(38, state.GpuDuty);
        Assert.Equal(75, state.CpuTempC);
        Assert.Equal(55, state.GpuTempC);
        Assert.Equal(5400, state.CpuRpm);
        Assert.Equal(4800, state.GpuRpm);
        Assert.False(state.SensorFault);
        Assert.False(state.WmiFault);
        Assert.False(state.AwccConflict);
    }

    [Fact]
    public void Panic_CpuAtThreshold_ForcesCpuFanOnly()
    {
        using var h = new Harness();
        h.Sensors.Snapshot = new SensorSnapshot(true, 88, true, 55);

        ControllerState state = h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        Assert.Equal(new[] { 100, 38 }, h.Hardware.Boosts);
        Assert.True(state.CpuHot);
        Assert.False(state.GpuHot);
    }

    [Fact]
    public void Panic_GpuAtThreshold_ForcesGpuFanOnly()
    {
        using var h = new Harness();
        h.Sensors.Snapshot = new SensorSnapshot(true, 60, true, 83);

        ControllerState state = h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        Assert.Equal(new[] { 45, 100 }, h.Hardware.Boosts);
        Assert.False(state.CpuHot);
        Assert.True(state.GpuHot);
    }

    [Fact]
    public void SensorFailure_ForcesBothFansToHundred()
    {
        using var h = new Harness();
        h.Sensors.Snapshot = new SensorSnapshot(false, double.NaN, true, 55);

        ControllerState state = h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        Assert.True(state.SensorFault);
        Assert.Equal(new[] { 100, 100 }, h.Hardware.Boosts);
        Assert.Equal(100, state.CpuDuty);
        Assert.Equal(100, state.GpuDuty);
        Assert.Null(state.CpuTempC);
        Assert.Equal(55, state.GpuTempC);
        Assert.NotNull(state.SensorError);
    }

    [Fact]
    public void MaxProfile_AlwaysCommandsHundredWithoutPanicFlag()
    {
        using var h = new Harness();
        h.Controller.SetProfile(ProfileNames.Max);
        h.Sensors.Snapshot = new SensorSnapshot(true, 40, true, 40);

        ControllerState state = h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        Assert.Equal(new[] { 100, 100 }, h.Hardware.Boosts);
        Assert.Equal(ProfileNames.Max, state.Profile);
        Assert.False(state.CpuHot);
        Assert.False(state.GpuHot);
    }

    [Fact]
    public void WmiWriteFailure_TriggersFailSafeAtHundred()
    {
        using var h = new Harness();
        h.Sensors.Snapshot = new SensorSnapshot(true, 75, true, 55);
        h.Hardware.FailNextSetCount = 1; // First normal write fails; SafetyGuard retries must succeed.

        ControllerState state = h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        Assert.True(state.WmiFault);
        Assert.Equal(new[] { 100, 100 }, h.Hardware.Boosts);
        Assert.Equal(100, state.CpuDuty);
        Assert.Equal(100, state.GpuDuty);
    }

    [Fact]
    public void WmiFailure_WhenEveryWriteFails_ReportsFaultAndStillTriesHundred()
    {
        using var h = new Harness();
        h.Hardware.SetBoostFails = true;

        ControllerState state = h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        Assert.True(state.WmiFault);
        // 2 normal writes plus 3 fail-safe attempts of 2 fans each.
        Assert.Equal(8, h.Hardware.SetBoostCalls);
        Assert.Equal(100, state.CpuDuty);
        Assert.Equal(100, state.GpuDuty);
    }

    [Fact]
    public void AwccOverwrite_IsDetectedAndReAppliedEveryCycle()
    {
        using var h = new Harness();
        h.Sensors.Snapshot = new SensorSnapshot(true, 75, true, 55);
        h.Hardware.ReturnBoostOverride = 30; // Simulates AWCC resetting both fans after every write.

        ControllerState first = h.Controller.RunCycle(TimeSpan.FromSeconds(1));
        Assert.False(first.AwccConflict);
        Assert.Equal(new[] { 75, 38 }, h.Hardware.Boosts);

        h.Controller.RunCycle(TimeSpan.FromSeconds(1));
        ControllerState third = h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        Assert.True(third.AwccConflict);
        Assert.Equal(new[] { 75, 38 }, h.Hardware.Boosts);
        Assert.True(h.Hardware.UnlockCalls >= 1);

        // When the overwrite stops, the warning clears after the streak count decays.
        h.Hardware.ReturnBoostOverride = null;
        h.Controller.RunCycle(TimeSpan.FromSeconds(1));
        h.Controller.RunCycle(TimeSpan.FromSeconds(1));
        ControllerState cleared = h.Controller.RunCycle(TimeSpan.FromSeconds(1));
        Assert.False(cleared.AwccConflict);
    }

    [Fact]
    public void Shutdown_RestoresDefaultMode_Once()
    {
        using var h = new Harness();
        h.Sensors.Snapshot = new SensorSnapshot(true, 75, true, 55);
        h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        h.Controller.Shutdown("test");
        h.Controller.Shutdown("test again");

        Assert.Equal(1, h.Hardware.RestoreCalls);
        Assert.Equal(new[] { 75, 38 }, h.Hardware.Boosts);
    }

    [Fact]
    public void Shutdown_WithMaxFansBehavior_ForcesHundred()
    {
        using var h = new Harness();
        h.Settings.Update(s => s.ExitBehavior = ExitBehavior.MaxFans);
        h.Sensors.Snapshot = new SensorSnapshot(true, 75, true, 55);
        h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        h.Controller.Shutdown("test");

        Assert.Equal(0, h.Hardware.RestoreCalls);
        Assert.Equal(new[] { 100, 100 }, h.Hardware.Boosts);
    }

    [Fact]
    public void EmergencyFallback_ForcesHundredAndKeepsThemThere()
    {
        using var h = new Harness();
        h.Sensors.Snapshot = new SensorSnapshot(true, 75, true, 55);
        h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        h.Controller.EmergencyFallback("test crash");
        ControllerState state = h.Controller.RunCycle(TimeSpan.FromSeconds(1));

        Assert.Equal(new[] { 100, 100 }, h.Hardware.Boosts);
        Assert.Equal(100, state.CpuDuty);
        Assert.Equal(100, state.GpuDuty);
    }

    [Fact]
    public void MissingHardware_PublishesUnavailableStateWithoutThrowing()
    {
        using var workspace = new TempWorkspace();
        ProfileStore profiles = ProfileStore.Load(workspace.Directory);
        SettingsStore settings = SettingsStore.Load(workspace.Directory);
        Logger logger = new(Path.Combine(workspace.Directory, "logs"));
        using var controller = new FanController(null, null, "no sensor", "no WMI", profiles, settings, logger);

        controller.Start();
        ControllerState state = controller.State;

        Assert.False(state.HardwareReady);
        Assert.Equal("no WMI", state.HardwareError);
        Assert.Equal(ProfileNames.Balanced, state.Profile);
    }
}
