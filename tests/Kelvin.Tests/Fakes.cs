using Kelvin.Core;

namespace Kelvin.Tests;

internal sealed class FakeHardware : IFanHardware
{
    public bool IsReady { get; set; } = true;
    public int FanCount { get; set; } = 2;
    public string Description => "Fake Alienware hardware";
    public int OriginalPowerMode { get; set; } = 171;
    public int[] Boosts { get; set; } = { 30, 30 };
    public int[] Rpms { get; set; } = { 6000, 6000 };
    public int? ReturnBoostOverride { get; set; }
    public bool SetBoostFails { get; set; }
    public int FailNextSetCount { get; set; }
    public bool RestoreResult { get; set; } = true;
    public int UnlockCalls { get; private set; }
    public int RestoreCalls { get; private set; }
    public int SetBoostCalls { get; private set; }

    public int GetRpm(int fan) => fan >= 0 && fan < FanCount ? Rpms[fan] : -1;

    public int GetBoost(int fan) => ReturnBoostOverride ?? (fan >= 0 && fan < FanCount ? Boosts[fan] : -1);

    public bool SetBoost(int fan, int percent)
    {
        SetBoostCalls++;
        if (SetBoostFails)
            return false;
        if (FailNextSetCount > 0)
        {
            FailNextSetCount--;
            return false;
        }

        if (fan < 0 || fan >= FanCount)
            return false;
        Boosts[fan] = percent;
        return true;
    }

    public bool UnlockManualControl()
    {
        UnlockCalls++;
        return true;
    }

    public int GetPowerMode() => OriginalPowerMode;

    public bool SetPowerMode(int mode) => true;

    public bool RestoreDefaultMode()
    {
        RestoreCalls++;
        return RestoreResult;
    }

    public void Dispose()
    {
    }
}

internal sealed class FakeSensors : ISensorReader
{
    public SensorSnapshot Snapshot { get; set; } = new(true, 75, true, 55);
    public int Reads { get; private set; }

    public SensorSnapshot Read()
    {
        Reads++;
        return Snapshot;
    }

    public void Dispose()
    {
    }
}

internal sealed class TempWorkspace : IDisposable
{
    public string Directory { get; }

    public TempWorkspace()
    {
        Directory = Path.Combine(Path.GetTempPath(), "KelvinTests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(Directory);
    }

    public void Dispose()
    {
        try
        {
            if (System.IO.Directory.Exists(Directory))
                System.IO.Directory.Delete(Directory, true);
        }
        catch
        {
        }
    }
}
