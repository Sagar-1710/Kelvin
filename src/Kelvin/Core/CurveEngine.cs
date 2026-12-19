using Kelvin.Data;

namespace Kelvin.Core;

public sealed class FanChannelState
{
    public double Duty { get; set; }
    public double Target { get; set; }
    public double LastTargetTempC { get; set; }
    public bool HasTarget { get; set; }
}

public sealed class EngineState
{
    public FanChannelState Cpu { get; } = new();
    public FanChannelState Gpu { get; } = new();
}

public readonly record struct FanOutput(double Duty, double Target, bool Panic);

public readonly record struct EngineOutput(FanOutput Cpu, FanOutput Gpu);

/// <summary>
/// Interpolates fan curves and applies the safety policy: instant ramp up,
/// slow ramp down, a 3 C hysteresis gap on cool-down, and the panic rule.
/// </summary>
public sealed class CurveEngine
{
    public const double HysteresisC = 3.0;
    public const double RampDownPerSecond = 2.0;
    public const int MinPoints = 3;
    public const int MaxPoints = 8;
    public const double MinTempC = 30.0;
    public const double MaxTempC = 100.0;

    public const double DefaultCpuPanicC = 88.0;
    public const double DefaultGpuPanicC = 83.0;

    public static double Interpolate(IReadOnlyList<FanCurvePoint>? curve, double tempC)
    {
        if (curve is null || curve.Count == 0)
            return 100.0;

        if (double.IsNaN(tempC))
            return 100.0;

        if (tempC <= curve[0].TempC)
            return Math.Clamp(curve[0].Duty, 0.0, 100.0);

        for (int i = 1; i < curve.Count; i++)
        {
            FanCurvePoint a = curve[i - 1];
            FanCurvePoint b = curve[i];
            if (tempC <= b.TempC)
            {
                double span = b.TempC - a.TempC;
                if (span <= 0)
                    return Math.Clamp(b.Duty, 0.0, 100.0);
                double t = (tempC - a.TempC) / span;
                double duty = a.Duty + (b.Duty - a.Duty) * t;
                return Math.Clamp(duty, 0.0, 100.0);
            }
        }

        return Math.Clamp(curve[^1].Duty, 0.0, 100.0);
    }

    public static bool IsValidCurve(IReadOnlyList<FanCurvePoint>? curve)
    {
        if (curve is null || curve.Count < MinPoints || curve.Count > MaxPoints)
            return false;

        double previous = double.NegativeInfinity;
        foreach (FanCurvePoint p in curve)
        {
            if (p is null ||
                !double.IsFinite(p.TempC) || !double.IsFinite(p.Duty) ||
                p.TempC < MinTempC || p.TempC > MaxTempC ||
                p.Duty < 0.0 || p.Duty > 100.0 ||
                p.TempC <= previous)
            {
                return false;
            }

            previous = p.TempC;
        }

        return true;
    }

    public static EngineOutput Step(
        EngineState state,
        FanProfile profile,
        double cpuTempC,
        double gpuTempC,
        double elapsedSeconds,
        double cpuPanicC,
        double gpuPanicC)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(profile);

        if (profile.IsMax || profile.Name == ProfileNames.Max)
        {
            HoldAtMax(state.Cpu);
            HoldAtMax(state.Gpu);
            return new EngineOutput(new FanOutput(100, 100, false), new FanOutput(100, 100, false));
        }

        double dt = double.IsFinite(elapsedSeconds) ? Math.Clamp(elapsedSeconds, 0.0, 5.0) : 1.0;
        FanOutput cpu = StepChannel(state.Cpu, profile.CpuCurve, cpuTempC, cpuPanicC, dt);
        FanOutput gpu = StepChannel(state.Gpu, profile.GpuCurve, gpuTempC, gpuPanicC, dt);
        return new EngineOutput(cpu, gpu);
    }

    /// <summary>
    /// Manual mode: both fans follow the same chosen percentage, with the panic
    /// rule still overriding each fan at its panic threshold. Speed up is
    /// immediate; speed down keeps the slow ramp.
    /// </summary>
    public static EngineOutput StepManual(
        EngineState state,
        double manualDutyPercent,
        double cpuTempC,
        double gpuTempC,
        double elapsedSeconds,
        double cpuPanicC,
        double gpuPanicC)
    {
        ArgumentNullException.ThrowIfNull(state);

        double dt = double.IsFinite(elapsedSeconds) ? Math.Clamp(elapsedSeconds, 0.0, 5.0) : 1.0;
        double duty = double.IsFinite(manualDutyPercent) ? Math.Clamp(manualDutyPercent, 0.0, 100.0) : 100.0;
        FanOutput cpu = StepManualChannel(state.Cpu, duty, cpuTempC, cpuPanicC, dt);
        FanOutput gpu = StepManualChannel(state.Gpu, duty, gpuTempC, gpuPanicC, dt);
        return new EngineOutput(cpu, gpu);
    }

    private static FanOutput StepManualChannel(
        FanChannelState channel,
        double manualDuty,
        double tempC,
        double panicC,
        double dt)
    {
        if (!double.IsFinite(tempC) || tempC >= panicC)
        {
            channel.Target = 100.0;
            channel.LastTargetTempC = double.IsFinite(tempC) ? tempC : channel.LastTargetTempC;
            channel.HasTarget = true;
            channel.Duty = 100.0;
            return new FanOutput(100.0, 100.0, true);
        }

        channel.Target = manualDuty;
        channel.LastTargetTempC = tempC;
        channel.HasTarget = true;

        if (channel.Target >= channel.Duty)
            channel.Duty = channel.Target;
        else
            channel.Duty = Math.Max(channel.Target, channel.Duty - RampDownPerSecond * dt);

        return new FanOutput(channel.Duty, channel.Target, false);
    }

    /// <summary>
    /// Emergency max, used for sensor faults, WMI faults, and the max test.
    /// After the condition clears, the next normal step computes a fresh target
    /// and ramps down gradually from 100%.
    /// </summary>
    public void ForceMaxForFault(EngineState state)
    {
        HoldAtMax(state.Cpu);
        HoldAtMax(state.Gpu);
    }

    private static void HoldAtMax(FanChannelState channel)
    {
        channel.Duty = 100.0;
        channel.Target = 100.0;
        channel.HasTarget = false;
    }

    private static FanOutput StepChannel(
        FanChannelState channel,
        IReadOnlyList<FanCurvePoint> curve,
        double tempC,
        double panicC,
        double dt)
    {
        if (!double.IsFinite(tempC))
        {
            channel.Duty = 100.0;
            channel.Target = 100.0;
            channel.HasTarget = false;
            return new FanOutput(100.0, 100.0, true);
        }

        if (tempC >= panicC)
        {
            channel.Target = 100.0;
            channel.LastTargetTempC = tempC;
            channel.HasTarget = true;
            channel.Duty = 100.0;
            return new FanOutput(100.0, 100.0, true);
        }

        double raw = Interpolate(curve, tempC);
        bool panic = false;

        if (!channel.HasTarget)
        {
            channel.Target = raw;
            channel.LastTargetTempC = tempC;
            channel.HasTarget = true;
        }
        else if (raw > channel.Target + 1e-9)
        {
            // Speed up at once and remember the temperature that caused it.
            channel.Target = raw;
            channel.LastTargetTempC = tempC;
        }
        else if (raw < channel.Target - 1e-9 && tempC <= channel.LastTargetTempC - HysteresisC)
        {
            // Only lower the target after a 3 C cool-down from the last step-up.
            channel.Target = raw;
            channel.LastTargetTempC = tempC;
        }

        if (channel.Target >= channel.Duty)
        {
            // Fast up: no smoothing.
            channel.Duty = channel.Target;
        }
        else
        {
            // Slow down: limit the drop per second.
            channel.Duty = Math.Max(channel.Target, channel.Duty - RampDownPerSecond * dt);
        }

        return new FanOutput(channel.Duty, channel.Target, panic);
    }
}
