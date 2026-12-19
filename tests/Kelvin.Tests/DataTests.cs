using Kelvin.Core;
using Kelvin.Data;
using Xunit;

namespace Kelvin.Tests;

public class DataTests
{
    [Fact]
    public void Profiles_DefaultCurveMatchesSpecification()
    {
        using var workspace = new TempWorkspace();
        ProfileStore store = ProfileStore.Load(workspace.Directory);

        FanProfile balanced = store.GetProfile(ProfileNames.Balanced);
        FanProfile silent = store.GetProfile(ProfileNames.Silent);
        FanProfile max = store.GetProfile(ProfileNames.Max);
        FanProfile custom = store.GetProfile(ProfileNames.Custom);

        foreach (FanCurvePoint point in new[] { (45.0, 25.0), (60.0, 45.0), (70.0, 65.0), (80.0, 85.0), (85.0, 100.0) }.Select(p => new FanCurvePoint(p.Item1, p.Item2)))
        {
            Assert.Contains(balanced.CpuCurve, p => p.TempC == point.TempC && p.Duty == point.Duty);
            Assert.Contains(balanced.GpuCurve, p => p.TempC == point.TempC && p.Duty == point.Duty);
            Assert.Contains(custom.CpuCurve, p => p.TempC == point.TempC && p.Duty == point.Duty);
        }

        Assert.Equal(5, balanced.CpuCurve.Count);
        Assert.True(max.IsMax);
        Assert.All(max.CpuCurve, p => Assert.Equal(100, p.Duty));
        Assert.True(silent.CpuCurve[0].Duty < balanced.CpuCurve[0].Duty);
        Assert.True(CurveEngine.IsValidCurve(silent.CpuCurve));
        Assert.True(CurveEngine.IsValidCurve(silent.GpuCurve));
    }

    [Fact]
    public void CustomCurve_PersistsAcrossReload_AndRejectsInvalidCurves()
    {
        using var workspace = new TempWorkspace();
        ProfileStore store = ProfileStore.Load(workspace.Directory);
        var curve = new List<FanCurvePoint> { new(42, 20), new(65, 50), new(82, 90), new(90, 100) };

        Assert.True(store.UpdateCustomCurve(FanChannel.Cpu, curve));
        Assert.False(store.UpdateCustomCurve(FanChannel.Gpu, new List<FanCurvePoint> { new(40, 20), new(60, 40) }));

        ProfileStore reloaded = ProfileStore.Load(workspace.Directory);
        FanProfile custom = reloaded.GetProfile(ProfileNames.Custom);
        Assert.Equal(new[] { 42.0, 65.0, 82.0, 90.0 }, custom.CpuCurve.Select(p => p.TempC).ToArray());
        Assert.Equal(5, custom.GpuCurve.Count); // Invalid edit was rejected.

        Assert.True(reloaded.ResetCustom());
        Assert.Equal(45, reloaded.GetProfile(ProfileNames.Custom).CpuCurve[0].TempC);
    }

    [Fact]
    public void Settings_DefaultsAndNormalization()
    {
        using var workspace = new TempWorkspace();
        SettingsStore store = SettingsStore.Load(workspace.Directory);
        AppSettings defaults = store.Snapshot();

        Assert.Equal(ProfileNames.Balanced, defaults.Profile);
        Assert.Equal(88, defaults.CpuPanicC);
        Assert.Equal(83, defaults.GpuPanicC);
        Assert.Equal(TemperatureUnit.Celsius, defaults.Unit);
        Assert.Equal(ExitBehavior.RestoreDefault, defaults.ExitBehavior);
        Assert.True(defaults.StartWithWindows);
        Assert.False(defaults.StartMinimized);

        store.Update(s =>
        {
            s.Profile = "Nope";
            s.CpuPanicC = 500;
            s.GpuPanicC = double.NaN;
            s.Unit = (TemperatureUnit)99;
            s.MaxCpuRpm = -5;
        });

        AppSettings saved = SettingsStore.Load(workspace.Directory).Snapshot();
        Assert.Equal(ProfileNames.Balanced, saved.Profile);
        Assert.Equal(105, saved.CpuPanicC);
        Assert.Equal(83, saved.GpuPanicC);
        Assert.Equal(TemperatureUnit.Celsius, saved.Unit);
        Assert.Equal(0, saved.MaxCpuRpm);
    }

    [Fact]
    public void TemperatureMath_ConvertsBothWays()
    {
        Assert.Equal(113, TemperatureMath.ToDisplay(45, TemperatureUnit.Fahrenheit), 6);
        Assert.Equal(45, TemperatureMath.FromDisplay(113, TemperatureUnit.Fahrenheit), 6);
        Assert.Equal("°C", TemperatureMath.UnitSuffix(TemperatureUnit.Celsius));
        Assert.Equal("°F", TemperatureMath.UnitSuffix(TemperatureUnit.Fahrenheit));
    }

    [Fact]
    public void Logger_ReadsSamplesNewestFirst_AndPrunesOlderThanSevenDays()
    {
        using var workspace = new TempWorkspace();
        string logs = Path.Combine(workspace.Directory, "logs");
        var logger = new Logger(logs, new DateTime(2026, 12, 19, 12, 0, 0));

        string oldFile = Path.Combine(logs, "kelvin-20261201.log");
        File.WriteAllText(oldFile, "2026-12-01 10:00:00 SAMPLE cpu=50.0 gpu=45.0 cpuRpm=3000 gpuRpm=3000 cpuDuty=30 gpuDuty=30 profile=Balanced fault=0\n");
        File.SetLastWriteTime(oldFile, new DateTime(2026, 12, 1));
        logger.Prune(new DateTime(2026, 12, 19, 12, 0, 0));
        Assert.False(File.Exists(oldFile));

        logger.Sample(new DateTime(2026, 12, 19, 11, 58, 0), 60.0, 55.0, 5000, 4800, 45, 40, "Balanced", false);
        logger.Sample(new DateTime(2026, 12, 19, 11, 59, 0), null, 56.0, 5100, null, 60, 42, "Custom", true);
        logger.Info("an event line that is not a sample");

        IReadOnlyList<LogSample> samples = logger.ReadRecentSamples(10);

        Assert.Equal(2, samples.Count);
        Assert.Equal(new DateTime(2026, 12, 19, 11, 59, 0), samples[0].Timestamp);
        Assert.Null(samples[0].CpuTempC);
        Assert.Equal(56.0, samples[0].GpuTempC);
        Assert.Null(samples[0].GpuRpm);
        Assert.Equal(42, samples[0].GpuDuty);
        Assert.Equal("Custom", samples[0].Profile);
        Assert.True(samples[0].Fault);
        Assert.Equal(new DateTime(2026, 12, 19, 11, 58, 0), samples[1].Timestamp);
        Assert.Equal(60.0, samples[1].CpuTempC);
        Assert.Equal(5000, samples[1].CpuRpm);
    }
}
