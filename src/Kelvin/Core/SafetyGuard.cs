using Kelvin.Data;

namespace Kelvin.Core;

public interface IFanHardware : IDisposable
{
    bool IsReady { get; }
    int FanCount { get; }
    string Description { get; }
    int OriginalPowerMode { get; }

    int GetRpm(int fan);
    int GetBoost(int fan);
    bool SetBoost(int fan, int percent);
    bool UnlockManualControl();
    int GetPowerMode();
    bool SetPowerMode(int mode);
    bool RestoreDefaultMode();
}

public interface ISensorReader : IDisposable
{
    SensorSnapshot Read();
}

public sealed record SensorSnapshot(
    bool CpuOk,
    double CpuTempC,
    bool GpuOk,
    double GpuTempC,
    string? CpuName = null,
    string? GpuName = null)
{
    public bool BothOk => CpuOk && GpuOk;
}

/// <summary>
/// Last line of defence. Every fault path and every shutdown calls this class.
/// It sets both fans to 100% when in doubt, and only restores an Alienware
/// thermal mode when the hardware confirmed one at start and accepts it again.
/// </summary>
public sealed class SafetyGuard
{
    private readonly IFanHardware? _hardware;
    private readonly Logger _logger;
    private readonly object _gate = new();
    private string? _lastForceReason;
    private DateTime _lastForceLogUtc;

    public SafetyGuard(IFanHardware? hardware, Logger logger)
    {
        _hardware = hardware;
        _logger = logger;
    }

    public int FaultCount { get; private set; }
    public bool ForceMaxActive { get; private set; }

    public bool ForceMax(string reason)
    {
        lock (_gate)
        {
            FaultCount++;
            ForceMaxActive = true;
            if (_hardware is null || !_hardware.IsReady || _hardware.FanCount <= 0)
            {
                LogForce(reason, false);
                return false;
            }

            int fans = Math.Min(2, _hardware.FanCount);
            bool ok = false;
            for (int attempt = 0; attempt < 3 && !ok; attempt++)
            {
                ok = true;
                for (int fan = 0; fan < fans; fan++)
                {
                    try
                    {
                        if (!_hardware.SetBoost(fan, 100))
                            ok = false;
                    }
                    catch
                    {
                        ok = false;
                    }
                }
            }

            LogForce(reason, ok);
            return ok;
        }
    }

    public bool RestoreOrMax(ExitBehavior behavior, string reason)
    {
        lock (_gate)
        {
            if (_hardware is null || !_hardware.IsReady)
                return true;

            if (behavior == ExitBehavior.RestoreDefault)
            {
                try
                {
                    if (_hardware.RestoreDefaultMode())
                    {
                        ForceMaxActive = false;
                        _logger.Info($"Shutdown ({reason}): restored Alienware thermal mode {_hardware.OriginalPowerMode}.");
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    _logger.Warn($"Shutdown ({reason}): thermal mode restore failed: {ex.Message}");
                }

                _logger.Warn($"Shutdown ({reason}): thermal mode restore not available, setting fans to 100%.");
            }

            return ForceMax(reason);
        }
    }

    private void LogForce(string reason, bool ok)
    {
        DateTime now = DateTime.UtcNow;
        bool sameReason = string.Equals(_lastForceReason, reason, StringComparison.Ordinal);
        if (sameReason && (now - _lastForceLogUtc).TotalSeconds < 30)
            return;

        _lastForceReason = reason;
        _lastForceLogUtc = now;
        if (ok)
            _logger.Warn($"Fail-safe: fans set to 100% ({reason}).");
        else
            _logger.Error($"Fail-safe: could not confirm fans at 100% ({reason}).");
    }
}
