using Kelvin.Core;
using Kelvin.Data;
using Xunit;

namespace Kelvin.Tests;

public class CurveEngineTests
{
    private static FanProfile Profile(List<FanCurvePoint>? cpu = null, List<FanCurvePoint>? gpu = null) => new()
    {
        Name = ProfileNames.Custom,
        CpuCurve = cpu ?? DefaultCurve(),
        GpuCurve = gpu ?? DefaultCurve()
    };

    private static List<FanCurvePoint> DefaultCurve() => new()
    {
        new(45, 25), new(60, 45), new(70, 65), new(80, 85), new(85, 100)
    };

    [Theory]
    [InlineData(30, 25)]
    [InlineData(45, 25)]
    [InlineData(52.5, 35)]
    [InlineData(60, 45)]
    [InlineData(65, 55)]
    [InlineData(70, 65)]
    [InlineData(75, 75)]
    [InlineData(80, 85)]
    [InlineData(85, 100)]
    [InlineData(95, 100)]
    public void Interpolate_DefaultCurve_MatchesExpectedDuty(double tempC, double expected)
    {
        Assert.Equal(expected, CurveEngine.Interpolate(DefaultCurve(), tempC), 6);
    }

    [Fact]
    public void Interpolate_EmptyCurve_IsFailSafeHundred()
    {
        Assert.Equal(100, CurveEngine.Interpolate(Array.Empty<FanCurvePoint>(), 55));
        Assert.Equal(100, CurveEngine.Interpolate(null, double.NaN));
    }

    [Fact]
    public void Step_RampsUpImmediately_AndRampsDownSlowly()
    {
        var state = new EngineState();
        FanProfile profile = Profile();

        EngineOutput first = CurveEngine.Step(state, profile, 50, 50, 1.0, 88, 83);
        Assert.Equal(CurveEngine.Interpolate(profile.CpuCurve, 50), first.Cpu.Duty, 6);
        Assert.Equal(CurveEngine.Interpolate(profile.GpuCurve, 50), first.Gpu.Duty, 6);

        EngineOutput hot = CurveEngine.Step(state, profile, 75, 50, 1.0, 88, 83);
        Assert.Equal(75, hot.Cpu.Target, 6);
        Assert.Equal(75, hot.Cpu.Duty, 6);

        // 73 C is only 2 C below the 75 C step-up: the 3 C hysteresis holds the target.
        EngineOutput withinGap = CurveEngine.Step(state, profile, 73, 50, 1.0, 88, 83);
        Assert.Equal(75, withinGap.Cpu.Target, 6);
        Assert.Equal(75, withinGap.Cpu.Duty, 6);

        // 72 C is 3 C below: the target drops to the curve value (69%), duty drops by 2 points.
        EngineOutput released = CurveEngine.Step(state, profile, 72, 50, 1.0, 88, 83);
        Assert.Equal(69, released.Cpu.Target, 6);
        Assert.Equal(73, released.Cpu.Duty, 6);

        EngineOutput next = CurveEngine.Step(state, profile, 72, 50, 1.0, 88, 83);
        Assert.Equal(71, next.Cpu.Duty, 6);

        EngineOutput settled = CurveEngine.Step(state, profile, 72, 50, 1.0, 88, 83);
        Assert.Equal(69, settled.Cpu.Duty, 6);
    }

    [Fact]
    public void Step_PanicRule_IsImmediateAndIgnoresRampDown()
    {
        var state = new EngineState();
        FanProfile profile = Profile();

        CurveEngine.Step(state, profile, 60, 50, 1.0, 88, 83);
        EngineOutput cpuPanic = CurveEngine.Step(state, profile, 88, 50, 1.0, 88, 83);
        Assert.True(cpuPanic.Cpu.Panic);
        Assert.Equal(100, cpuPanic.Cpu.Duty, 6);
        Assert.Equal(100, cpuPanic.Cpu.Target, 6);
        Assert.False(cpuPanic.Gpu.Panic);

        EngineOutput gpuPanic = CurveEngine.Step(state, profile, 60, 83, 1.0, 88, 83);
        Assert.True(gpuPanic.Gpu.Panic);
        Assert.Equal(100, gpuPanic.Gpu.Duty, 6);
        Assert.False(gpuPanic.Cpu.Panic);
    }

    [Fact]
    public void Step_PanicExit_RequiresThreeDegreeCoolDown()
    {
        // Flat 50% curve: without hysteresis the fan would leave 100% at once.
        var curve = new List<FanCurvePoint> { new(30, 50), new(65, 50), new(100, 50) };
        var state = new EngineState();
        FanProfile profile = Profile(curve, curve);
        double panic = 70;

        CurveEngine.Step(state, profile, 71, 50, 1.0, panic, 83);
        Assert.Equal(100, state.Cpu.Duty, 6);

        // 70 C is still at the panic threshold.
        CurveEngine.Step(state, profile, 70, 50, 1.0, panic, 83);
        Assert.Equal(100, state.Cpu.Duty, 6);

        // 69 C and 68 C are below panic but within the 3 C gap from the last panic sample at 70 C.
        CurveEngine.Step(state, profile, 69, 50, 1.0, panic, 83);
        Assert.Equal(100, state.Cpu.Duty, 6);
        CurveEngine.Step(state, profile, 68, 50, 1.0, panic, 83);
        Assert.Equal(100, state.Cpu.Duty, 6);

        // 67 C is 3 C below the last panic sample: target releases to 50%, duty drops 2 points.
        CurveEngine.Step(state, profile, 67, 50, 1.0, panic, 83);
        Assert.Equal(98, state.Cpu.Duty, 6);
    }

    [Fact]
    public void Step_MaxProfile_IsAlwaysHundred()
    {
        var state = new EngineState();
        var max = new FanProfile { Name = ProfileNames.Max, IsMax = true };

        EngineOutput output = CurveEngine.Step(state, max, 35, 35, 1.0, 88, 83);

        Assert.Equal(100, output.Cpu.Duty, 6);
        Assert.Equal(100, output.Gpu.Duty, 6);
        Assert.False(output.Cpu.Panic);
        Assert.False(output.Gpu.Panic);
    }

    [Fact]
    public void ForceMaxForFault_ThenRecovery_RampsDownFromHundred()
    {
        var state = new EngineState();
        FanProfile profile = Profile();
        CurveEngine.Step(state, profile, 50, 50, 1.0, 88, 83);

        new CurveEngine().ForceMaxForFault(state);
        Assert.Equal(100, state.Cpu.Duty, 6);
        Assert.Equal(100, state.Gpu.Duty, 6);

        // At 50 C the curve target is about 31.67%, so the first good cycle drops only 2 points.
        EngineOutput recovered = CurveEngine.Step(state, profile, 50, 50, 1.0, 88, 83);
        Assert.Equal(98, recovered.Cpu.Duty, 6);
        Assert.Equal(98, recovered.Gpu.Duty, 6);
    }

    [Fact]
    public void IsValidCurve_EnforcesCountRangeOrderAndBounds()
    {
        Assert.True(CurveEngine.IsValidCurve(DefaultCurve()));
        Assert.False(CurveEngine.IsValidCurve(new List<FanCurvePoint> { new(40, 20), new(60, 40) }));
        Assert.False(CurveEngine.IsValidCurve(DefaultCurve().Concat(new[] { new FanCurvePoint(90, 100), new(92, 100), new(94, 100), new(96, 100) }).ToList()));
        Assert.False(CurveEngine.IsValidCurve(new List<FanCurvePoint> { new(50, 20), new(50, 40), new(70, 60) }));
        Assert.False(CurveEngine.IsValidCurve(new List<FanCurvePoint> { new(20, 20), new(50, 40), new(70, 60) }));
        Assert.False(CurveEngine.IsValidCurve(new List<FanCurvePoint> { new(40, 20), new(50, 101), new(70, 60) }));
    }
}
