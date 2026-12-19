using Kelvin.Core;
using Kelvin.Data;
using Xunit;

namespace Kelvin.Tests;

public class SafetyGuardTests
{
    [Fact]
    public void ForceMax_SetsBothFansToHundred()
    {
        using var workspace = new TempWorkspace();
        var hardware = new FakeHardware { Boosts = new[] { 30, 40 } };
        var guard = new SafetyGuard(hardware, new Logger(Path.Combine(workspace.Directory, "logs")));

        bool ok = guard.ForceMax("test");

        Assert.True(ok);
        Assert.Equal(new[] { 100, 100 }, hardware.Boosts);
        Assert.True(guard.ForceMaxActive);
        Assert.Equal(1, guard.FaultCount);
    }

    [Fact]
    public void ForceMax_RetriesAfterFailedWrite()
    {
        using var workspace = new TempWorkspace();
        var hardware = new FakeHardware { Boosts = new[] { 30, 40 }, FailNextSetCount = 1 };
        var guard = new SafetyGuard(hardware, new Logger(Path.Combine(workspace.Directory, "logs")));

        bool ok = guard.ForceMax("test");

        Assert.True(ok);
        Assert.Equal(new[] { 100, 100 }, hardware.Boosts);
    }

    [Fact]
    public void ForceMax_WithoutHardware_ReturnsFalseAndDoesNotThrow()
    {
        using var workspace = new TempWorkspace();
        var guard = new SafetyGuard(null, new Logger(Path.Combine(workspace.Directory, "logs")));

        Assert.False(guard.ForceMax("test"));
    }

    [Fact]
    public void RestoreOrMax_DefaultMode_RestoresWhenHardwareConfirms()
    {
        using var workspace = new TempWorkspace();
        var hardware = new FakeHardware { Boosts = new[] { 30, 40 }, RestoreResult = true };
        var guard = new SafetyGuard(hardware, new Logger(Path.Combine(workspace.Directory, "logs")));

        bool ok = guard.RestoreOrMax(ExitBehavior.RestoreDefault, "test");

        Assert.True(ok);
        Assert.Equal(1, hardware.RestoreCalls);
        Assert.Equal(new[] { 30, 40 }, hardware.Boosts);
        Assert.False(guard.ForceMaxActive);
    }

    [Fact]
    public void RestoreOrMax_DefaultMode_FallsBackToHundredWhenRestoreFails()
    {
        using var workspace = new TempWorkspace();
        var hardware = new FakeHardware { Boosts = new[] { 30, 40 }, RestoreResult = false };
        var guard = new SafetyGuard(hardware, new Logger(Path.Combine(workspace.Directory, "logs")));

        bool ok = guard.RestoreOrMax(ExitBehavior.RestoreDefault, "test");

        Assert.True(ok);
        Assert.Equal(1, hardware.RestoreCalls);
        Assert.Equal(new[] { 100, 100 }, hardware.Boosts);
    }

    [Fact]
    public void RestoreOrMax_MaxFans_SkipsThermalModeAndSetsHundred()
    {
        using var workspace = new TempWorkspace();
        var hardware = new FakeHardware { Boosts = new[] { 30, 40 } };
        var guard = new SafetyGuard(hardware, new Logger(Path.Combine(workspace.Directory, "logs")));

        bool ok = guard.RestoreOrMax(ExitBehavior.MaxFans, "test");

        Assert.True(ok);
        Assert.Equal(0, hardware.RestoreCalls);
        Assert.Equal(new[] { 100, 100 }, hardware.Boosts);
    }
}
