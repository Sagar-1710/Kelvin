using System.IO;
using System.Text.Json;
using Kelvin.Core;

namespace Kelvin.Data;

/// <summary>
/// Holds the four fan profiles. Silent, Balanced, and Max are fixed defaults.
/// The Curves screen edits the Custom profile, which starts as a copy of Balanced.
/// </summary>
public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private readonly List<FanProfile> _profiles;

    public string FilePath { get; }
    public string? LastError { get; private set; }
    public int DefaultRevision { get; private set; } = 1;

    private ProfileStore(string filePath, List<FanProfile> profiles)
    {
        FilePath = filePath;
        _profiles = profiles;
    }

    public static List<FanCurvePoint> DefaultCurve() => new()
    {
        new FanCurvePoint(45, 25),
        new FanCurvePoint(60, 45),
        new FanCurvePoint(70, 65),
        new FanCurvePoint(80, 85),
        new FanCurvePoint(85, 100)
    };

    public static ProfileStore Load(string? dataDirectory = null)
    {
        string dir = dataDirectory ?? AppPaths.DataDirectory;
        AppPaths.EnsureDirectory(dir);
        string path = Path.Combine(dir, "profiles.json");
        List<FanProfile> profiles = BuildDefaults();

        if (File.Exists(path))
        {
            try
            {
                string json = File.ReadAllText(path);
                List<FanProfile>? saved = JsonSerializer.Deserialize<List<FanProfile>>(json, JsonOptions);
                FanProfile? custom = saved?.FirstOrDefault(p => string.Equals(p.Name, ProfileNames.Custom, StringComparison.OrdinalIgnoreCase));
                FanProfile target = profiles.First(p => p.Name == ProfileNames.Custom);
                if (custom is not null && CurveEngine.IsValidCurve(custom.CpuCurve) && CurveEngine.IsValidCurve(custom.GpuCurve))
                {
                    target.CpuCurve = custom.CpuCurve.Select(p => p.Clone()).ToList();
                    target.GpuCurve = custom.GpuCurve.Select(p => p.Clone()).ToList();
                }
            }
            catch
            {
                // A bad file falls back to the defaults and is rewritten on the next save.
            }
        }

        var store = new ProfileStore(path, profiles);
        if (!File.Exists(path))
            store.Save();
        return store;
    }

    public FanProfile GetProfile(string? name)
    {
        lock (_gate)
        {
            FanProfile? profile = _profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            return (profile ?? _profiles.First(p => p.Name == ProfileNames.Balanced)).Clone();
        }
    }

    public bool UpdateCustomCurve(FanChannel channel, IReadOnlyList<FanCurvePoint> points)
    {
        if (!CurveEngine.IsValidCurve(points))
            return false;

        lock (_gate)
        {
            FanProfile custom = _profiles.First(p => p.Name == ProfileNames.Custom);
            List<FanCurvePoint> copy = points.Select(p => p.Clone()).ToList();
            if (channel == FanChannel.Cpu)
                custom.CpuCurve = copy;
            else
                custom.GpuCurve = copy;
            return SaveLocked();
        }
    }

    public bool ResetCustom()
    {
        lock (_gate)
        {
            FanProfile custom = _profiles.First(p => p.Name == ProfileNames.Custom);
            custom.CpuCurve = DefaultCurve();
            custom.GpuCurve = DefaultCurve();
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
            string json = JsonSerializer.Serialize(_profiles, JsonOptions);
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

    private static List<FanProfile> BuildDefaults()
    {
        List<FanCurvePoint> defaultCurve = DefaultCurve();

        return new List<FanProfile>
        {
            new()
            {
                Name = ProfileNames.Silent,
                CpuCurve = new List<FanCurvePoint>
                {
                    new(50, 20), new(62, 32), new(72, 48), new(82, 70), new(88, 100)
                },
                GpuCurve = new List<FanCurvePoint>
                {
                    new(48, 18), new(60, 28), new(70, 42), new(80, 62), new(85, 90), new(88, 100)
                }
            },
            new()
            {
                Name = ProfileNames.Balanced,
                CpuCurve = defaultCurve,
                GpuCurve = defaultCurve.Select(p => p.Clone()).ToList()
            },
            new()
            {
                Name = ProfileNames.Max,
                IsMax = true,
                CpuCurve = new List<FanCurvePoint> { new(30, 100), new(65, 100), new(100, 100) },
                GpuCurve = new List<FanCurvePoint> { new(30, 100), new(65, 100), new(100, 100) }
            },
            new()
            {
                Name = ProfileNames.Custom,
                CpuCurve = defaultCurve,
                GpuCurve = defaultCurve.Select(p => p.Clone()).ToList()
            }
        };
    }
}
