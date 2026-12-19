using System.Globalization;
using System.Management;
using Kelvin.Core;

namespace Kelvin.Hardware;

/// <summary>
/// Alienware thermal control through root\WMI:AWCCWmiMethodFunction.
///
/// The command names, packed argument layout, fan discovery scan, and boost
/// values follow the MIT-licensed alienfan-tools project (AlienFan SDK v2):
/// https://github.com/T-Troll/alienfx-tools
///
/// No method names or IDs here are invented. They are copied from:
/// alienfan-tools/alienfan-SDK_v2/alienfan-controls.h and alienfan-SDK.cpp.
/// </summary>
public sealed class AlienwareWmi : IFanHardware
{
    private const string ClassName = "AWCCWmiMethodFunction";
    private const string Namespace = @"\\.\root\WMI";

    // controls.h: commandList
    private static readonly string[] CommandList =
    {
        "Thermal_Information", // 0
        "Thermal_Control",     // 1
        "GameShiftStatus",     // 2
        "GetFanSensors",       // 3
        "GetThermalInfo2",     // 4
        "SetThermalControl2",  // 5
        "TccControl",          // 6
        "MemoryOCControl"      // 7
    };

    // controls.h: functionID[2][19]
    private static readonly byte[][] FunctionIds =
    {
        new byte[] { 0, 0, 0, 0, 0, 0, 1, 1, 2, 2, 0, 3, 0, 6, 6, 6, 6, 7, 7 },
        new byte[] { 4, 4, 4, 4, 4, 4, 5, 5, 2, 2, 4, 3, 4, 6, 6, 6, 6, 7, 7 }
    };

    // controls.h: dev_controls. This is the "sub" byte of the packed argument.
    private static readonly byte[] DevControls =
    {
        3,    // 0  getPowerID
        5,    // 1  getFanRPM
        6,    // 2  getFanPercent
        0x0c, // 3  getFanBoost
        4,    // 4  getTemp
        0x0b, // 5  getPowerMode
        2,    // 6  setFanBoost
        1,    // 7  setPowerMode
        2,    // 8  getGMode
        1,    // 9  setGMode
        2,    // 10 getSysID
        2,    // 11 getFanSensor
        9,    // 12 getMaxRPM
        1,    // 13 getMaxTCC
        2,    // 14 getMaxOffset
        3,    // 15 getCurrentOffset
        4,    // 16 setOffset
        2,    // 17 getXMP
        3     // 18 setXMP
    };

    private enum Com
    {
        GetPowerId = 0,
        GetFanRpm = 1,
        GetFanPercent = 2,
        GetFanBoost = 3,
        GetTemp = 4,
        GetPowerMode = 5,
        SetFanBoost = 6,
        SetPowerMode = 7,
        GetSysId = 10,
        GetFanSensor = 11,
        GetMaxRpm = 12
    }

    public readonly record struct FanInfo(byte Id, byte SensorId);
    public readonly record struct SensorInfo(byte Id, string Name);

    private readonly object _gate = new();
    private readonly List<FanInfo> _fans = new();
    private readonly List<SensorInfo> _sensors = new();
    private readonly List<int> _powerModes = new();
    private readonly Dictionary<string, ManagementBaseObject> _inputTemplates = new(StringComparer.Ordinal);
    private readonly InvokeMethodOptions _invokeOptions = new();

    private ManagementClass? _class;
    private ManagementObject? _instance;
    private int _sysType = -1;
    private bool _ready;
    private bool _disposed;

    public IReadOnlyList<FanInfo> Fans => _fans;
    public IReadOnlyList<SensorInfo> Sensors => _sensors;
    public IReadOnlyList<int> PowerModes => _powerModes;
    public int SystemId { get; private set; } = -1;
    public string? LastError { get; private set; }
    public bool IsReady => _ready && !_disposed;
    public int FanCount => _fans.Count;
    public int OriginalPowerMode { get; private set; } = -1;

    public string Description => IsReady
        ? $"Alienware WMI, interface {_sysType}, {_fans.Count} fan(s), {_sensors.Count} sensor(s), power mode {OriginalPowerMode}"
        : "Alienware WMI not ready";

    public AlienwareWmi()
    {
        try
        {
            Connect();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _ready = false;
            throw new InvalidOperationException(ex.Message, ex);
        }
    }

    private void Connect()
    {
        _class = new ManagementClass($"{Namespace}:{ClassName}");
        _class.Options.Timeout = TimeSpan.FromSeconds(8);

        foreach (ManagementObject candidate in _class.GetInstances())
        {
            _instance = candidate;
            _instance.Get();
            break;
        }

        if (_instance is null)
            throw new InvalidOperationException("AWCCWmiMethodFunction has no instance on this machine.");

        // Same test as AlienFan SDK v2: the getPowerID (3) command resolves to
        // Thermal_Information for interface type 0 and GetThermalInfo2 for type 1.
        for (int type = 0; type < 2; type++)
        {
            string method = CommandList[FunctionIds[type][(int)Com.GetPowerId]];
            try
            {
                ManagementBaseObject? parameters = _class.GetMethodParameters(method);
                if (parameters is not null && parameters.Properties.Count > 0)
                {
                    _sysType = type;
                    _inputTemplates[method] = parameters;
                    break;
                }
            }
            catch (ManagementException)
            {
                // Method not present for this interface type. Try the next type.
            }
        }

        if (_sysType < 0)
            throw new InvalidOperationException("This machine exposes AWCCWmiMethodFunction but no supported thermal method.");

        SystemId = CallWmi(Com.GetSysId, 2);

        // Same discovery scan as Control::Probe in AlienFan SDK v2.
        for (int index = 0; index < 64; index++)
        {
            int functionId = CallWmi(Com.GetPowerId, (byte)index);
            if (functionId <= 0)
                break;

            byte kind = (byte)(functionId & 0xff);
            if (functionId < 0xa0 || functionId == 0x132)
            {
                int sensor = CallWmi(Com.GetFanSensor, kind);
                _fans.Add(new FanInfo(kind, sensor >= 0 ? (byte)(sensor & 0xff) : (byte)0));
            }
            else if (functionId < 0x100)
            {
                _powerModes.Add(kind);
            }
            else
            {
                _sensors.Add(new SensorInfo(kind, SensorName(_sensors.Count)));
            }
        }

        if (_fans.Count == 0)
            throw new InvalidOperationException("AWCC thermal interface found, but no fans were reported.");

        OriginalPowerMode = CallWmi(Com.GetPowerMode);
        _ready = true;
    }

    private static string SensorName(int index) => index switch
    {
        0 => "CPU Internal Thermistor",
        1 => "GPU Internal Thermistor",
        2 => "Motherboard Thermistor",
        _ => $"Sensor #{index}"
    };

    /// <summary>
    /// Packs the argument exactly as AlienFan does: a 32-bit little-endian
    /// union { sub, arg1, arg2, reserved } sent as the WMI "arg2" parameter.
    /// </summary>
    private int CallWmi(Com com, byte arg1 = 0, byte arg2 = 0)
    {
        if (_sysType < 0 || _instance is null)
            return -1;

        int comIndex = (int)com;
        string method = CommandList[FunctionIds[_sysType][comIndex]];
        if (_sysType == 1 && arg1 == 0x0b)
            arg1 = 0x01; // AlienFan's interface-1 fix for getPowerMode.

        uint packed = (uint)(DevControls[comIndex] | (arg1 << 8) | (arg2 << 16));
        ManagementBaseObject? inParams = null;
        ManagementBaseObject? outParams = null;
        try
        {
            inParams = GetInputParameters(method);
            if (inParams is null)
                return -1;

            inParams["arg2"] = packed;
            outParams = _instance.InvokeMethod(method, inParams, _invokeOptions);
            if (outParams is null)
                return -1;

            object? result = outParams["argr"];
            if (result is null)
                return -1;

            // AlienFan reads the out value as a signed 32-bit integer.
            return unchecked((int)Convert.ToUInt32(result, CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException
                                       or InvalidCastException or FormatException or OverflowException
                                       or UnauthorizedAccessException)
        {
            LastError = ex.Message;
            return -1;
        }
        finally
        {
            inParams?.Dispose();
            outParams?.Dispose();
        }
    }

    private ManagementBaseObject? GetInputParameters(string method)
    {
        if (!_inputTemplates.TryGetValue(method, out ManagementBaseObject? template))
        {
            try
            {
                template = _class!.GetMethodParameters(method);
                if (template is null)
                    return null;
                _inputTemplates[method] = template;
            }
            catch (ManagementException)
            {
                return null;
            }
        }

        return (ManagementBaseObject)template.Clone();
    }

    private bool ValidFan(int fan) => fan >= 0 && fan < _fans.Count;

    public int GetRpm(int fan)
    {
        if (!IsReady || !ValidFan(fan))
            return -1;
        lock (_gate)
        {
            return CallWmi(Com.GetFanRpm, _fans[fan].Id);
        }
    }

    public int GetFanPercent(int fan)
    {
        if (!IsReady || !ValidFan(fan))
            return -1;
        lock (_gate)
        {
            return CallWmi(Com.GetFanPercent, _fans[fan].Id);
        }
    }

    public int GetBoost(int fan)
    {
        if (!IsReady || !ValidFan(fan))
            return -1;
        lock (_gate)
        {
            return CallWmi(Com.GetFanBoost, _fans[fan].Id);
        }
    }

    public int GetMaxRpm(int fan)
    {
        if (!IsReady || !ValidFan(fan))
            return -1;
        lock (_gate)
        {
            return CallWmi(Com.GetMaxRpm, _fans[fan].Id);
        }
    }

    public bool SetBoost(int fan, int percent)
    {
        if (!IsReady || !ValidFan(fan))
            return false;
        byte value = (byte)Math.Clamp(percent, 0, 100);
        lock (_gate)
        {
            return CallWmi(Com.SetFanBoost, _fans[fan].Id, value) >= 0;
        }
    }

    public bool UnlockManualControl() => SetPowerMode(0);

    public int GetPowerMode()
    {
        if (!IsReady)
            return -1;
        lock (_gate)
        {
            return CallWmi(Com.GetPowerMode);
        }
    }

    public bool SetPowerMode(int mode)
    {
        if (!IsReady || mode < 0 || mode > byte.MaxValue)
            return false;
        lock (_gate)
        {
            return CallWmi(Com.SetPowerMode, (byte)mode) >= 0;
        }
    }

    public bool RestoreDefaultMode()
    {
        if (!IsReady || OriginalPowerMode <= 0)
            return false;
        if (!SetPowerMode(OriginalPowerMode))
            return false;

        int now = GetPowerMode();
        return now < 0 || now == OriginalPowerMode;
    }

    public int ReadWmiSensor(int sensorIndex)
    {
        if (!IsReady || sensorIndex < 0 || sensorIndex >= _sensors.Count)
            return -1;
        lock (_gate)
        {
            return CallWmi(Com.GetTemp, _sensors[sensorIndex].Id);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _ready = false;
            foreach (ManagementBaseObject template in _inputTemplates.Values)
                template.Dispose();
            _inputTemplates.Clear();
            _instance?.Dispose();
            _class?.Dispose();
        }
    }
}
