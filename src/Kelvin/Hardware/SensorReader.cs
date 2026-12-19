using System.Globalization;
using Kelvin.Core;
using LibreHardwareMonitor.Hardware;

namespace Kelvin.Hardware;

/// <summary>
/// Reads CPU package and GPU core temperatures through LibreHardwareMonitor.
/// NVIDIA, AMD, and Intel GPUs are supported by LibreHardwareMonitor; the
/// discrete NVIDIA or AMD GPU is preferred when a laptop also has an iGPU.
/// </summary>
public sealed class SensorReader : ISensorReader
{
    private static readonly string[] CpuPreferred =
    {
        "Core (Tctl/Tdie)", "CPU Package", "Package", "Tctl/Tdie", "Tctl", "Tdie",
        "Core Max", "CPU Core", "CPU Temperature", "CPU"
    };

    private static readonly string[] GpuPreferred =
    {
        "GPU Core", "GPU Temperature", "GPU Hot Spot", "GPU VR"
    };

    private readonly Computer _computer;
    private bool _disposed;

    public SensorSnapshot LastSnapshot { get; private set; } = new(false, double.NaN, false, double.NaN);
    public string? LastError { get; private set; }

    public SensorReader()
    {
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMotherboardEnabled = false,
            IsControllerEnabled = false,
            IsMemoryEnabled = false,
            IsStorageEnabled = false,
            IsNetworkEnabled = false,
            IsBatteryEnabled = false,
            IsPsuEnabled = false
        };
        _computer.Open();
    }

    public SensorSnapshot Read()
    {
        if (_disposed)
            return new SensorSnapshot(false, double.NaN, false, double.NaN);

        try
        {
            foreach (IHardware hardware in _computer.Hardware)
            {
                if (hardware.HardwareType == HardwareType.Cpu || IsGpu(hardware.HardwareType))
                {
                    try
                    {
                        UpdateRecursive(hardware);
                    }
                    catch (Exception ex)
                    {
                        LastError = ex.Message;
                    }
                }
            }

            double cpu = double.NaN;
            string? cpuName = null;
            foreach (IHardware hardware in _computer.Hardware.Where(h => h.HardwareType == HardwareType.Cpu))
            {
                double? value = PickSensor(hardware, CpuPreferred);
                if (value.HasValue && (double.IsNaN(cpu) || value.Value > cpu))
                {
                    cpu = value.Value;
                    cpuName = hardware.Name;
                }
            }

            double gpu = double.NaN;
            string? gpuName = null;
            foreach (IHardware hardware in _computer.Hardware
                         .Where(h => IsGpu(h.HardwareType))
                         .OrderBy(h => GpuRank(h.HardwareType)))
            {
                double? value = PickSensor(hardware, GpuPreferred);
                if (value.HasValue)
                {
                    gpu = value.Value;
                    gpuName = hardware.Name;
                    break;
                }
            }

            bool cpuOk = IsValid(cpu);
            bool gpuOk = IsValid(gpu);
            LastSnapshot = new SensorSnapshot(cpuOk, cpu, gpuOk, gpu, cpuName, gpuName);
            return LastSnapshot;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            LastSnapshot = new SensorSnapshot(false, double.NaN, false, double.NaN);
            return LastSnapshot;
        }
    }

    private static bool IsGpu(HardwareType type) =>
        type == HardwareType.GpuNvidia || type == HardwareType.GpuAmd || type == HardwareType.GpuIntel;

    private static int GpuRank(HardwareType type) => type switch
    {
        HardwareType.GpuNvidia => 0,
        HardwareType.GpuAmd => 1,
        HardwareType.GpuIntel => 2,
        _ => 3
    };

    private static void UpdateRecursive(IHardware hardware)
    {
        hardware.Update();
        foreach (IHardware sub in hardware.SubHardware)
            UpdateRecursive(sub);
    }

    private static IEnumerable<IHardware> Flatten(IHardware hardware)
    {
        yield return hardware;
        foreach (IHardware sub in hardware.SubHardware)
        {
            foreach (IHardware nested in Flatten(sub))
                yield return nested;
        }
    }

    private static double? PickSensor(IHardware root, string[] preferred)
    {
        List<ISensor> temperatures = Flatten(root)
            .SelectMany(h => h.Sensors)
            .Where(s => s.SensorType == SensorType.Temperature && s.Value.HasValue && IsValid(s.Value.Value))
            .ToList();

        if (temperatures.Count == 0)
            return null;

        foreach (string name in preferred)
        {
            ISensor? match = temperatures.FirstOrDefault(s =>
                s.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
            if (match?.Value is float value)
                return value;
        }

        return temperatures.Max(s => (double)s.Value!.Value);
    }

    private static bool IsValid(double celsius) =>
        double.IsFinite(celsius) && celsius > 0.0 && celsius < 150.0;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _computer.Close();
        }
        catch
        {
            // Closing sensors must not block shutdown.
        }
    }
}
