using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using Kelvin.Core;
using Kelvin.Data;
using Kelvin.Hardware;

namespace Kelvin.Probe;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.WriteLine("Kelvin hardware probe");
        Console.WriteLine($"Administrator: {IsAdministrator()}");
        Console.WriteLine();

        using SensorReader? sensors = TryCreateSensors();
        SensorSnapshot snapshot = sensors?.Read() ?? new SensorSnapshot(false, double.NaN, false, double.NaN);
        PrintSensors(snapshot);

        using AlienwareWmi? hardware = TryCreateHardware();
        if (hardware is null)
            return 1;

        PrintHardware(hardware);

        string? setArgument = args.FirstOrDefault(a => a.StartsWith("--set=", StringComparison.OrdinalIgnoreCase));
        bool maxTest = args.Any(a => a.Equals("--maxtest", StringComparison.OrdinalIgnoreCase));
        int seconds = ParseInt(args.FirstOrDefault(a => a.StartsWith("--seconds=", StringComparison.OrdinalIgnoreCase))?.Split('=')[1], 10);

        if (maxTest)
        {
            return RunFanTest(hardware, sensors, 100, 100, seconds, "max test");
        }

        if (setArgument is not null)
        {
            string[] parts = setArgument["--set=".Length..].Split(',');
            if (parts.Length != 2 ||
                !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cpu) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int gpu))
            {
                Console.WriteLine("Usage: --set=CPU,GPU [--seconds=N]");
                return 2;
            }

            return RunFanTest(hardware, sensors, cpu, gpu, seconds, "boost test");
        }

        PrintCurrentState(hardware, snapshot);
        Console.WriteLine();
        Console.WriteLine("Read-only probe done. Use --maxtest or --set=CPU,GPU --seconds=N to change fan speed.");
        return 0;
    }

    private static int RunFanTest(AlienwareWmi hardware, SensorReader? sensors, int cpuBoost, int gpuBoost, int seconds, string label)
    {
        if (!IsAdministrator())
        {
            Console.WriteLine("Fan tests need an elevated process (Run as administrator).");
            return 3;
        }

        cpuBoost = Math.Clamp(cpuBoost, 0, 100);
        gpuBoost = Math.Clamp(gpuBoost, 0, 100);
        seconds = Math.Clamp(seconds, 1, 60);

        string logDir = Path.Combine(Path.GetTempPath(), "kelvin-probe-logs");
        var logger = new Logger(logDir);
        var guard = new SafetyGuard(hardware, logger);

        Console.WriteLine();
        Console.WriteLine($"Unlock manual control: {hardware.UnlockManualControl()}");
        bool cpuSet = hardware.SetBoost(0, cpuBoost);
        bool gpuSet = hardware.SetBoost(hardware.FanCount >= 2 ? 1 : 0, gpuBoost);
        Console.WriteLine($"Set fan boosts to CPU {cpuBoost}% / GPU {gpuBoost}%: {cpuSet && gpuSet}");
        Console.WriteLine($"Running {label} for {seconds}s...");

        int fans = Math.Min(2, hardware.FanCount);
        int peakCpu = 0;
        int peakGpu = 0;
        var stopwatch = Stopwatch.StartNew();
        int nextPrint = 0;

        while (true)
        {
            int elapsed = (int)stopwatch.Elapsed.TotalSeconds;
            SensorSnapshot snap = sensors?.Read() ?? new SensorSnapshot(false, double.NaN, false, double.NaN);
            int rpmCpu = hardware.GetRpm(0);
            int rpmGpu = hardware.GetRpm(fans >= 2 ? 1 : 0);
            peakCpu = Math.Max(peakCpu, Math.Max(0, rpmCpu));
            peakGpu = Math.Max(peakGpu, Math.Max(0, rpmGpu));

            if (elapsed >= nextPrint && nextPrint <= seconds)
            {
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"t={elapsed,2}s cpu={Fmt(snap.CpuOk, snap.CpuTempC),5} gpu={Fmt(snap.GpuOk, snap.GpuTempC),5} rpmCpu={rpmCpu,5} rpmGpu={rpmGpu,5} peakCpu={peakCpu,5} peakGpu={peakGpu,5} boostCpu={hardware.GetBoost(0),4} boostGpu={hardware.GetBoost(fans >= 2 ? 1 : 0),4} power={hardware.GetPowerMode(),3}"));
                nextPrint++;
            }

            if (stopwatch.Elapsed.TotalSeconds >= seconds)
                break;
            Thread.Sleep(200);
        }

        Console.WriteLine($"Peak RPM during test: CPU {peakCpu}, GPU {peakGpu}");
        Console.WriteLine($"Restore-on-exit (Alienware default mode, fallback 100%): {guard.RestoreOrMax(ExitBehavior.RestoreDefault, "probe test finished")}");
        Console.WriteLine($"After restore: power={hardware.GetPowerMode()} rpmCpu={hardware.GetRpm(0)} rpmGpu={hardware.GetRpm(fans >= 2 ? 1 : 0)} boostCpu={hardware.GetBoost(0)} boostGpu={hardware.GetBoost(fans >= 2 ? 1 : 0)}");
        return cpuSet && gpuSet ? 0 : 4;
    }

    private static void PrintSensors(SensorSnapshot s)
    {
        Console.WriteLine("LibreHardwareMonitor:");
        Console.WriteLine($"  CPU: {(s.CpuOk ? s.CpuTempC.ToString("0.0", CultureInfo.InvariantCulture) + " C" : "not available")} {(s.CpuName is null ? "" : "(" + s.CpuName + ")")}");
        Console.WriteLine($"  GPU: {(s.GpuOk ? s.GpuTempC.ToString("0.0", CultureInfo.InvariantCulture) + " C" : "not available")} {(s.GpuName is null ? "" : "(" + s.GpuName + ")")}");
    }

    private static void PrintHardware(AlienwareWmi hardware)
    {
        Console.WriteLine();
        Console.WriteLine("Alienware WMI:");
        Console.WriteLine($"  {hardware.Description}");
        Console.WriteLine($"  System ID: {hardware.SystemId}");
        Console.WriteLine($"  Power modes found: {string.Join(", ", hardware.PowerModes.DefaultIfEmpty(-999))}");
        for (int i = 0; i < hardware.Fans.Count; i++)
        {
            Console.WriteLine($"  Fan[{i}]: id=0x{hardware.Fans[i].Id:x2} sensor=0x{hardware.Fans[i].SensorId:x2} rpm={hardware.GetRpm(i)} percent={hardware.GetFanPercent(i)} boost={hardware.GetBoost(i)} maxRpm={hardware.GetMaxRpm(i)}");
        }

        for (int i = 0; i < hardware.Sensors.Count; i++)
        {
            Console.WriteLine($"  Sensor[{i}]: id=0x{hardware.Sensors[i].Id:x2} \"{hardware.Sensors[i].Name}\" temp={hardware.ReadWmiSensor(i)}");
        }
        Console.WriteLine($"  Original power mode: {hardware.OriginalPowerMode}");
    }

    private static void PrintCurrentState(AlienwareWmi hardware, SensorSnapshot snapshot)
    {
        Console.WriteLine();
        Console.WriteLine("Current state:");
        Console.WriteLine($"  CPU temp {Fmt(snapshot.CpuOk, snapshot.CpuTempC)} C, GPU temp {Fmt(snapshot.GpuOk, snapshot.GpuTempC)} C");
        for (int i = 0; i < hardware.FanCount; i++)
            Console.WriteLine($"  Fan[{i}] rpm={hardware.GetRpm(i)} boost={hardware.GetBoost(i)}");
        Console.WriteLine($"  Power mode={hardware.GetPowerMode()}");
    }

    private static SensorReader? TryCreateSensors()
    {
        try
        {
            return new SensorReader();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"LibreHardwareMonitor failed to open: {ex.Message}");
            return null;
        }
    }

    private static AlienwareWmi? TryCreateHardware()
    {
        try
        {
            return new AlienwareWmi();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Alienware WMI unavailable: {ex.Message}");
            return null;
        }
    }

    private static bool IsAdministrator()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static int ParseInt(string? text, int fallback) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : fallback;

    private static string Fmt(bool ok, double value) =>
        ok ? value.ToString("0.0", CultureInfo.InvariantCulture) : "n/a";
}
