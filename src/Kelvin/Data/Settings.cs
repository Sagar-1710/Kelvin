using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kelvin.Data;

public enum TemperatureUnit
{
    Celsius,
    Fahrenheit
}

public enum ExitBehavior
{
    RestoreDefault,
    MaxFans
}

public enum FanChannel
{
    Cpu,
    Gpu
}

public static class ProfileNames
{
    public const string Silent = "Silent";
    public const string Balanced = "Balanced";
    public const string Max = "Max";
    public const string Custom = "Custom";
    public const string Manual = "Manual";

    public static readonly string[] All = { Silent, Balanced, Max, Custom, Manual };
    public static readonly string[] Cyclable = { Silent, Balanced, Max };

    public static bool IsKnown(string? name) => name is not null && Array.IndexOf(All, name) >= 0;

    public static bool IsCyclable(string? name) => name is Silent or Balanced or Max;
}

public static class TemperatureMath
{
    public static double ToDisplay(double celsius, TemperatureUnit unit) =>
        unit == TemperatureUnit.Fahrenheit ? celsius * 9.0 / 5.0 + 32.0 : celsius;

    public static double FromDisplay(double value, TemperatureUnit unit) =>
        unit == TemperatureUnit.Fahrenheit ? (value - 32.0) * 5.0 / 9.0 : value;

    public static string UnitSuffix(TemperatureUnit unit) =>
        unit == TemperatureUnit.Fahrenheit ? "°F" : "°C";

    public static string UnitLetter(TemperatureUnit unit) =>
        unit == TemperatureUnit.Fahrenheit ? "F" : "C";
}

public sealed class FanCurvePoint
{
    public double TempC { get; set; }
    public double Duty { get; set; }

    public FanCurvePoint()
    {
    }

    public FanCurvePoint(double tempC, double duty)
    {
        TempC = tempC;
        Duty = duty;
    }

    public FanCurvePoint Clone() => new(TempC, Duty);
}

public sealed class FanProfile
{
    public string Name { get; set; } = ProfileNames.Balanced;
    public bool IsMax { get; set; }
    public List<FanCurvePoint> CpuCurve { get; set; } = new();
    public List<FanCurvePoint> GpuCurve { get; set; } = new();

    public FanProfile Clone() => new()
    {
        Name = Name,
        IsMax = IsMax,
        CpuCurve = CpuCurve.Select(p => p.Clone()).ToList(),
        GpuCurve = GpuCurve.Select(p => p.Clone()).ToList()
    };
}

public sealed class AppSettings
{
    public string Profile { get; set; } = ProfileNames.Balanced;
    public bool StartWithWindows { get; set; } = true;
    public bool StartMinimized { get; set; }
    public TemperatureUnit Unit { get; set; } = TemperatureUnit.Celsius;
    public double CpuPanicC { get; set; } = 88;
    public double GpuPanicC { get; set; } = 83;
    public ExitBehavior ExitBehavior { get; set; } = ExitBehavior.RestoreDefault;
    public int MaxCpuRpm { get; set; }
    public int MaxGpuRpm { get; set; }
    public int LastTestCpuRpm { get; set; }
    public int LastTestGpuRpm { get; set; }
    public int ManualDuty { get; set; } = 60;
    public List<HotkeyBinding> Hotkeys { get; set; } = new();

    public AppSettings Clone()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.Hotkeys = Hotkeys is null
            ? new List<HotkeyBinding>()
            : Hotkeys.Select(h => h?.Clone() ?? new HotkeyBinding()).ToList();
        return copy;
    }

    public void Normalize()
    {
        if (!ProfileNames.IsKnown(Profile))
            Profile = ProfileNames.Balanced;

        CpuPanicC = ClampFinite(CpuPanicC, 60, 105, 88);
        GpuPanicC = ClampFinite(GpuPanicC, 55, 105, 83);

        if (!Enum.IsDefined(Unit))
            Unit = TemperatureUnit.Celsius;
        if (!Enum.IsDefined(ExitBehavior))
            ExitBehavior = ExitBehavior.RestoreDefault;

        MaxCpuRpm = Math.Max(0, MaxCpuRpm);
        MaxGpuRpm = Math.Max(0, MaxGpuRpm);
        LastTestCpuRpm = Math.Max(0, LastTestCpuRpm);
        LastTestGpuRpm = Math.Max(0, LastTestGpuRpm);

        if (ManualDuty <= 0)
            ManualDuty = 60;
        ManualDuty = Math.Clamp(ManualDuty, HotkeyDefaults.ManualDutyMin, HotkeyDefaults.ManualDutyMax);

        var bindings = new List<HotkeyBinding>(HotkeyActions.All.Length);
        foreach (HotkeyAction action in HotkeyActions.All)
        {
            HotkeyBinding? existing = Hotkeys?.FirstOrDefault(h => h is not null && h.Action == action);
            HotkeyBinding binding = existing ?? HotkeyDefaults.DefaultBinding(action);
            binding.Normalize(action);
            bindings.Add(binding);
        }

        Hotkeys = bindings;
    }

    private static double ClampFinite(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

public static class AppPaths
{
    public static string DataDirectory
    {
        get
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(root, "Kelvin");
        }
    }

    public static string EnsureDirectory(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _gate = new();
    private AppSettings _current;

    public string FilePath { get; }
    public string? LastError { get; private set; }

    private SettingsStore(string filePath, AppSettings settings)
    {
        FilePath = filePath;
        _current = settings;
    }

    public static SettingsStore Load(string? dataDirectory = null)
    {
        string dir = dataDirectory ?? AppPaths.DataDirectory;
        AppPaths.EnsureDirectory(dir);
        string path = Path.Combine(dir, "settings.json");
        AppSettings settings = new();
        if (File.Exists(path))
        {
            try
            {
                string json = File.ReadAllText(path);
                settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
            catch
            {
                settings = new AppSettings();
            }
        }

        settings.Normalize();
        return new SettingsStore(path, settings);
    }

    public AppSettings Snapshot()
    {
        lock (_gate)
        {
            return _current.Clone();
        }
    }

    public bool Update(Action<AppSettings> change)
    {
        lock (_gate)
        {
            AppSettings next = _current.Clone();
            change(next);
            next.Normalize();
            _current = next;
            return SaveLocked();
        }
    }

    public bool Save()
    {
        lock (_gate)
        {
            return SaveLocked();
        }
    }

    private bool SaveLocked()
    {
        try
        {
            string json = JsonSerializer.Serialize(_current, JsonOptions);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, FilePath, true);
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }
}
