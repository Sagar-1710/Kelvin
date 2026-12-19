using Kelvin.Data;

namespace Kelvin.Core;

public sealed record ControllerState
{
    public bool HardwareReady { get; init; }
    public string HardwareDescription { get; init; } = string.Empty;
    public string? HardwareError { get; init; }
    public string? SensorError { get; init; }
    public string Profile { get; init; } = ProfileNames.Balanced;
    public double? CpuTempC { get; init; }
    public double? GpuTempC { get; init; }
    public int CpuRpm { get; init; } = -1;
    public int GpuRpm { get; init; } = -1;
    public int CpuDuty { get; init; }
    public int GpuDuty { get; init; }
    public int CpuTarget { get; init; }
    public int GpuTarget { get; init; }
    public bool CpuHot { get; init; }
    public bool GpuHot { get; init; }
    public bool SensorFault { get; init; }
    public bool WmiFault { get; init; }
    public bool AwccConflict { get; init; }
    public bool MaxTestRunning { get; init; }
    public int MaxTestSecondsLeft { get; init; }
    public int LastTestCpuRpm { get; init; }
    public int LastTestGpuRpm { get; init; }
    public int MaxCpuRpm { get; init; }
    public int MaxGpuRpm { get; init; }
    public DateTime Timestamp { get; init; }

    public bool HasFault => SensorFault || WmiFault;

    public bool IsManual => string.Equals(Profile, ProfileNames.Manual, StringComparison.OrdinalIgnoreCase);
}

public sealed record HotkeyOutcome
{
    public HotkeyAction Action { get; init; }
    public string Profile { get; init; } = ProfileNames.Balanced;
    public int CpuPercent { get; init; }
    public int GpuPercent { get; init; }
    public int? ManualDuty { get; init; }
    public bool CpuHot { get; init; }
    public bool GpuHot { get; init; }

    public bool IsManual => string.Equals(Profile, ProfileNames.Manual, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Runs the one-second control loop. It reads temperatures, applies the curve
/// engine, writes both fan boosts, checks that AWCC did not overwrite them,
/// logs one sample per minute, and hands every fault to the SafetyGuard.
/// </summary>
public sealed class FanController : IDisposable
{
    public const int MaxTestDurationSeconds = 10;
    private const int AwccConflictThreshold = 3;
    private const int OverwriteTolerance = 5;

    private readonly ISensorReader? _sensors;
    private readonly IFanHardware? _hardware;
    private readonly string? _hardwareError;
    private readonly string? _sensorError;
    private readonly ProfileStore _profiles;
    private readonly SettingsStore _settings;
    private readonly Logger _logger;
    private readonly SafetyGuard _guard;
    private readonly CurveEngine _engine = new();
    private readonly EngineState _engineState = new();
    private readonly object _stateGate = new();
    private readonly object _testGate = new();
    private readonly object _shutdownGate = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);

    private ControllerState _state;
    private Task? _loopTask;
    private bool _started;
    private bool _shutdownDone;
    private bool _disposed;
    private volatile bool _emergency;
    private DateTime _lastCycleUtc = DateTime.MinValue;
    private DateTime _lastSampleLogUtc = DateTime.MinValue;

    private bool _maxTestActive;
    private DateTime _maxTestEndUtc;
    private int _testPeakCpu;
    private int _testPeakGpu;

    private int _observedMaxCpu;
    private int _observedMaxGpu;
    private bool _observedMaxDirty;
    private string _lastNonManualProfile = ProfileNames.Balanced;

    private int _overwriteStreak;
    private bool _awccConflict;
    private bool _sensorFaultLogged;
    private bool _wmiFaultLogged;

    public event Action<ControllerState>? StateChanged;

    public FanController(
        ISensorReader? sensors,
        IFanHardware? hardware,
        string? sensorError,
        string? hardwareError,
        ProfileStore profiles,
        SettingsStore settings,
        Logger logger)
    {
        _sensors = sensors;
        _hardware = hardware;
        _sensorError = sensorError;
        _hardwareError = hardwareError;
        _profiles = profiles;
        _settings = settings;
        _logger = logger;
        _guard = new SafetyGuard(hardware, logger);

        AppSettings snapshot = settings.Snapshot();
        _observedMaxCpu = snapshot.MaxCpuRpm;
        _observedMaxGpu = snapshot.MaxGpuRpm;
        _lastNonManualProfile = ProfileNames.IsCyclable(snapshot.Profile) ? snapshot.Profile : ProfileNames.Balanced;
        _state = BuildUnavailableState();
    }

    public ControllerState State
    {
        get
        {
            lock (_stateGate)
            {
                return _state;
            }
        }
    }

    private int FanCount => _hardware?.FanCount ?? 0;
    private int GpuFanIndex => FanCount >= 2 ? 1 : 0;

    private ControllerState BuildUnavailableState()
    {
        AppSettings snapshot = _settings.Snapshot();
        IFanHardware? hardware = _hardware;
        bool ready = hardware is not null && hardware.IsReady;
        return new ControllerState
        {
            HardwareReady = ready,
            HardwareDescription = ready ? hardware!.Description : "Alienware fan control not available",
            HardwareError = _hardwareError,
            SensorError = _sensorError,
            Profile = snapshot.Profile,
            LastTestCpuRpm = snapshot.LastTestCpuRpm,
            LastTestGpuRpm = snapshot.LastTestGpuRpm,
            MaxCpuRpm = Math.Max(snapshot.MaxCpuRpm, _observedMaxCpu),
            MaxGpuRpm = Math.Max(snapshot.MaxGpuRpm, _observedMaxGpu),
            Timestamp = DateTime.Now
        };
    }

    public void Start()
    {
        if (_started)
            return;
        _started = true;

        if (_hardware is null || !_hardware.IsReady)
        {
            Publish(BuildUnavailableState() with
            {
                HardwareError = _hardwareError ?? "Fan control hardware is not available.",
                SensorError = _sensorError
            });
            return;
        }

        if (!_hardware.UnlockManualControl())
        {
            _logger.Warn("Manual fan control unlock was not confirmed. Applying fail-safe.");
            _guard.ForceMax("manual control unlock failed");
        }

        DateTime now = DateTime.UtcNow;
        lock (_testGate)
        {
            _lastCycleUtc = now;
        }

        _logger.Info($"Control started. {_hardware.Description}. Original power mode {_hardware.OriginalPowerMode}.");
        _loopTask = Task.Run(() => LoopAsync(_cts.Token));
    }

    public void SetProfile(string profileName)
    {
        if (!ProfileNames.IsKnown(profileName))
            return;

        AppSettings before = _settings.Snapshot();
        if (string.Equals(profileName, ProfileNames.Manual, StringComparison.OrdinalIgnoreCase))
        {
            if (ProfileNames.IsCyclable(before.Profile))
                _lastNonManualProfile = before.Profile;
        }
        else if (ProfileNames.IsCyclable(profileName))
        {
            _lastNonManualProfile = profileName;
        }

        _settings.Update(s => s.Profile = profileName);
        ControllerState current = State;
        Publish(current with { Profile = profileName, Timestamp = DateTime.Now });
        Wake();
    }

    /// <summary>
    /// Applies one fan-key action. Speed keys enter Manual mode and step both
    /// fans by 10%; the cycle key moves through Silent, Balanced, and Max.
    /// The panic and fault rules remain active in Manual mode.
    /// </summary>
    public HotkeyOutcome HandleHotkey(HotkeyAction action)
    {
        return action switch
        {
            HotkeyAction.FanUp => ChangeManualDuty(HotkeyDefaults.ManualStep),
            HotkeyAction.FanDown => ChangeManualDuty(-HotkeyDefaults.ManualStep),
            HotkeyAction.CycleProfile => CycleProfileFromHotkey(),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
    }

    private HotkeyOutcome ChangeManualDuty(int delta)
    {
        AppSettings settings = _settings.Snapshot();
        ControllerState current = State;

        if (!string.Equals(settings.Profile, ProfileNames.Manual, StringComparison.OrdinalIgnoreCase) &&
            ProfileNames.IsCyclable(settings.Profile))
        {
            _lastNonManualProfile = settings.Profile;
        }

        int baseDuty;
        if (string.Equals(settings.Profile, ProfileNames.Manual, StringComparison.OrdinalIgnoreCase))
        {
            baseDuty = Math.Clamp(settings.ManualDuty, HotkeyDefaults.ManualDutyMin, HotkeyDefaults.ManualDutyMax);
        }
        else
        {
            double average = (current.CpuTarget + current.GpuTarget) / 2.0;
            baseDuty = (int)Math.Round(average / HotkeyDefaults.ManualStep, MidpointRounding.AwayFromZero) * HotkeyDefaults.ManualStep;
            baseDuty = Math.Clamp(baseDuty, HotkeyDefaults.ManualDutyMin, HotkeyDefaults.ManualDutyMax);
        }

        int newDuty = Math.Clamp(baseDuty + delta, HotkeyDefaults.ManualDutyMin, HotkeyDefaults.ManualDutyMax);
        _settings.Update(s =>
        {
            s.Profile = ProfileNames.Manual;
            s.ManualDuty = newDuty;
        });

        Publish(current with { Profile = ProfileNames.Manual, Timestamp = DateTime.Now });
        Wake();

        int cpu = PreviewManualDuty(current, settings, true, newDuty);
        int gpu = PreviewManualDuty(current, settings, false, newDuty);
        _logger.Info($"Hotkey {(delta >= 0 ? "fan speed up" : "fan speed down")}: manual fan speed {newDuty}% (CPU {cpu}%, GPU {gpu}%).");

        return new HotkeyOutcome
        {
            Action = delta >= 0 ? HotkeyAction.FanUp : HotkeyAction.FanDown,
            Profile = ProfileNames.Manual,
            ManualDuty = newDuty,
            CpuPercent = cpu,
            GpuPercent = gpu,
            CpuHot = current.CpuHot || (current.CpuTempC.HasValue && current.CpuTempC.Value >= settings.CpuPanicC),
            GpuHot = current.GpuHot || (current.GpuTempC.HasValue && current.GpuTempC.Value >= settings.GpuPanicC)
        };
    }

    private static int PreviewManualDuty(ControllerState state, AppSettings settings, bool cpu, int manualDuty)
    {
        if (!state.HardwareReady)
            return manualDuty;
        if (state.SensorFault || state.WmiFault || state.MaxTestRunning)
            return 100;

        double? temp = cpu ? state.CpuTempC : state.GpuTempC;
        double panic = cpu ? settings.CpuPanicC : settings.GpuPanicC;
        return temp.HasValue && temp.Value >= panic ? 100 : manualDuty;
    }

    private HotkeyOutcome CycleProfileFromHotkey()
    {
        AppSettings settings = _settings.Snapshot();
        string current = settings.Profile;
        string next = current switch
        {
            ProfileNames.Silent => ProfileNames.Balanced,
            ProfileNames.Balanced => ProfileNames.Max,
            ProfileNames.Max => ProfileNames.Silent,
            ProfileNames.Manual => NextCyclicProfile(_lastNonManualProfile),
            _ => ProfileNames.Silent
        };

        _lastNonManualProfile = next;
        _settings.Update(s => s.Profile = next);
        ControllerState state = State;
        Publish(state with { Profile = next, Timestamp = DateTime.Now });
        Wake();

        (int cpu, int gpu) = PreviewProfileDuty(next, state, settings);
        _logger.Info($"Hotkey cycle profile: {next} (CPU {cpu}%, GPU {gpu}%).");

        return new HotkeyOutcome
        {
            Action = HotkeyAction.CycleProfile,
            Profile = next,
            CpuPercent = cpu,
            GpuPercent = gpu,
            CpuHot = state.CpuHot || (state.CpuTempC.HasValue && state.CpuTempC.Value >= settings.CpuPanicC),
            GpuHot = state.GpuHot || (state.GpuTempC.HasValue && state.GpuTempC.Value >= settings.GpuPanicC)
        };
    }

    private static string NextCyclicProfile(string? current) => current switch
    {
        ProfileNames.Silent => ProfileNames.Balanced,
        ProfileNames.Balanced => ProfileNames.Max,
        ProfileNames.Max => ProfileNames.Silent,
        _ => ProfileNames.Silent
    };

    private (int Cpu, int Gpu) PreviewProfileDuty(string profileName, ControllerState state, AppSettings settings)
    {
        if (!state.HardwareReady)
            return (state.CpuDuty, state.GpuDuty);
        if (state.SensorFault || state.WmiFault || state.MaxTestRunning ||
            string.Equals(profileName, ProfileNames.Max, StringComparison.OrdinalIgnoreCase))
        {
            return (100, 100);
        }

        FanProfile profile = _profiles.GetProfile(profileName);
        return (PreviewChannelDuty(profile.CpuCurve, state.CpuTempC, settings.CpuPanicC),
                PreviewChannelDuty(profile.GpuCurve, state.GpuTempC, settings.GpuPanicC));
    }

    private static int PreviewChannelDuty(IReadOnlyList<FanCurvePoint> curve, double? tempC, double panicC)
    {
        if (!tempC.HasValue || !double.IsFinite(tempC.Value))
            return 100;
        if (tempC.Value >= panicC)
            return 100;
        return Math.Clamp((int)Math.Round(CurveEngine.Interpolate(curve, tempC.Value), MidpointRounding.AwayFromZero), 0, 100);
    }

    public void Wake()
    {
        if (_disposed || _cts.IsCancellationRequested)
            return;
        try
        {
            _wake.Release();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SemaphoreFullException)
        {
        }
    }

    public void StartMaxTest()
    {
        lock (_testGate)
        {
            if (_maxTestActive)
                return;
            _maxTestActive = true;
            _maxTestEndUtc = DateTime.UtcNow.AddSeconds(MaxTestDurationSeconds);
            _testPeakCpu = 0;
            _testPeakGpu = 0;
        }

        ControllerState current = State;
        if (current.HardwareReady)
        {
            Publish(current with
            {
                MaxTestRunning = true,
                MaxTestSecondsLeft = MaxTestDurationSeconds,
                Timestamp = DateTime.Now
            });
        }

        Wake();
    }

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                RunCycle();
            }
            catch (Exception ex)
            {
                _logger.Error($"Control loop error: {ex.Message}");
                _emergency = true;
                _guard.ForceMax("control loop exception");
                ControllerState current = State;
                Publish(current with
                {
                    WmiFault = true,
                    CpuDuty = 100,
                    GpuDuty = 100,
                    CpuTarget = 100,
                    GpuTarget = 100,
                    MaxTestRunning = false,
                    Timestamp = DateTime.Now
                });
            }

            try
            {
                await _wake.WaitAsync(TimeSpan.FromMilliseconds(1000), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            while (!token.IsCancellationRequested && _wake.Wait(0))
            {
            }
        }
    }

    /// <summary>
    /// One control step. Internal so tests can drive it with controlled time.
    /// </summary>
    internal ControllerState RunCycle(TimeSpan? elapsedOverride = null)
    {
        IFanHardware? hardware = _hardware;
        AppSettings settings = _settings.Snapshot();

        if (hardware is null || !hardware.IsReady)
            return Publish(BuildUnavailableState());

        DateTime now = DateTime.UtcNow;
        double dt;
        lock (_testGate)
        {
            dt = elapsedOverride?.TotalSeconds
                 ?? (_lastCycleUtc == DateTime.MinValue
                     ? 1.0
                     : Math.Clamp((now - _lastCycleUtc).TotalSeconds, 0.0, 5.0));
            _lastCycleUtc = now;
        }

        if (_emergency)
        {
            bool forced = _guard.ForceMax("emergency fallback active");
            return Publish(new ControllerState
            {
                HardwareReady = true,
                HardwareDescription = hardware.Description,
                HardwareError = _hardwareError,
                SensorError = "Emergency fail-safe active",
                Profile = settings.Profile,
                CpuRpm = SafeGetRpm(0),
                GpuRpm = SafeGetRpm(GpuFanIndex),
                CpuDuty = 100,
                GpuDuty = 100,
                CpuTarget = 100,
                GpuTarget = 100,
                SensorFault = true,
                WmiFault = !forced,
                LastTestCpuRpm = settings.LastTestCpuRpm,
                LastTestGpuRpm = settings.LastTestGpuRpm,
                MaxCpuRpm = Math.Max(settings.MaxCpuRpm, _observedMaxCpu),
                MaxGpuRpm = Math.Max(settings.MaxGpuRpm, _observedMaxGpu),
                Timestamp = DateTime.Now
            });
        }

        // Read temperatures.
        SensorSnapshot sensor = new(false, double.NaN, false, double.NaN);
        string? sensorError = _sensorError;
        if (_sensors is not null)
        {
            try
            {
                sensor = _sensors.Read();
            }
            catch (Exception ex)
            {
                sensorError = ex.Message;
                sensor = new SensorSnapshot(false, double.NaN, false, double.NaN);
            }
        }

        bool sensorOk = _sensors is not null && sensor.BothOk;
        if (!sensorOk && string.IsNullOrWhiteSpace(sensorError))
            sensorError = "Temperature sensor read failed.";

        // Read live RPM.
        int cpuRpm = SafeGetRpm(0);
        int gpuRpm = SafeGetRpm(GpuFanIndex);

        // Max test timing. The test holds both fans at 100% for 10 seconds.
        bool testActive;
        bool testJustEnded = false;
        int testSecondsLeft = 0;
        int testPeakCpu = 0;
        int testPeakGpu = 0;

        lock (_testGate)
        {
            if (_maxTestActive)
            {
                if (now >= _maxTestEndUtc)
                {
                    _maxTestActive = false;
                    testJustEnded = true;
                    testActive = false;
                }
                else
                {
                    testActive = true;
                    testSecondsLeft = Math.Max(1, (int)Math.Ceiling((_maxTestEndUtc - now).TotalSeconds));
                }
            }
            else
            {
                testActive = false;
            }

            if (testActive || testJustEnded)
            {
                if (cpuRpm > _testPeakCpu)
                    _testPeakCpu = cpuRpm;
                if (gpuRpm > _testPeakGpu)
                    _testPeakGpu = gpuRpm;
                testPeakCpu = _testPeakCpu;
                testPeakGpu = _testPeakGpu;
            }
        }

        if (testJustEnded)
        {
            _settings.Update(s =>
            {
                s.LastTestCpuRpm = testPeakCpu;
                s.LastTestGpuRpm = testPeakGpu;
                s.MaxCpuRpm = Math.Max(s.MaxCpuRpm, testPeakCpu);
                s.MaxGpuRpm = Math.Max(s.MaxGpuRpm, testPeakGpu);
            });
            lock (_testGate)
            {
                _observedMaxCpu = Math.Max(_observedMaxCpu, testPeakCpu);
                _observedMaxGpu = Math.Max(_observedMaxGpu, testPeakGpu);
            }
            settings = _settings.Snapshot();
            _logger.Info($"Max test finished: CPU {testPeakCpu} RPM, GPU {testPeakGpu} RPM.");
        }

        // Track the highest RPM ever seen; it is written to settings on test end and on shutdown.
        lock (_testGate)
        {
            bool changed = false;
            if (cpuRpm > _observedMaxCpu)
            {
                _observedMaxCpu = cpuRpm;
                changed = true;
            }
            if (gpuRpm > _observedMaxGpu)
            {
                _observedMaxGpu = gpuRpm;
                changed = true;
            }
            if (changed)
                _observedMaxDirty = true;
        }

        // Compute the desired duty.
        bool wmiFault = false;
        int cpuDuty;
        int gpuDuty;
        int cpuTarget;
        int gpuTarget;
        bool cpuHot;
        bool gpuHot;
        bool maxTestActiveNow = testActive;

        if (!sensorOk)
        {
            // Fail-safe: a missing temperature must never leave fans at low speed.
            _engine.ForceMaxForFault(_engineState);
            cpuDuty = 100;
            gpuDuty = 100;
            cpuTarget = 100;
            gpuTarget = 100;
            cpuHot = sensor.CpuOk && sensor.CpuTempC >= settings.CpuPanicC;
            gpuHot = sensor.GpuOk && sensor.GpuTempC >= settings.GpuPanicC;

            if (!_sensorFaultLogged)
            {
                _logger.Warn($"Temperature sensor fault: {sensorError}. Fans forced to 100%.");
                _sensorFaultLogged = true;
            }

            if (!_guard.ForceMax("temperature sensor fault"))
                wmiFault = true;
        }
        else
        {
            _sensorFaultLogged = false;

            if (maxTestActiveNow)
            {
                _engine.ForceMaxForFault(_engineState);
                cpuDuty = gpuDuty = 100;
                cpuTarget = gpuTarget = 100;
                cpuHot = sensor.CpuTempC >= settings.CpuPanicC;
                gpuHot = sensor.GpuTempC >= settings.GpuPanicC;
            }
            else
            {
                EngineOutput output;
                if (string.Equals(settings.Profile, ProfileNames.Manual, StringComparison.OrdinalIgnoreCase))
                {
                    output = CurveEngine.StepManual(
                        _engineState,
                        settings.ManualDuty,
                        sensor.CpuTempC,
                        sensor.GpuTempC,
                        dt,
                        settings.CpuPanicC,
                        settings.GpuPanicC);
                }
                else
                {
                    FanProfile profile = _profiles.GetProfile(settings.Profile);
                    output = CurveEngine.Step(
                        _engineState,
                        profile,
                        sensor.CpuTempC,
                        sensor.GpuTempC,
                        dt,
                        settings.CpuPanicC,
                        settings.GpuPanicC);
                }

                cpuDuty = (int)Math.Round(output.Cpu.Duty, MidpointRounding.AwayFromZero);
                gpuDuty = (int)Math.Round(output.Gpu.Duty, MidpointRounding.AwayFromZero);
                cpuTarget = (int)Math.Round(output.Cpu.Target, MidpointRounding.AwayFromZero);
                gpuTarget = (int)Math.Round(output.Gpu.Target, MidpointRounding.AwayFromZero);
                cpuHot = output.Cpu.Panic;
                gpuHot = output.Gpu.Panic;
            }

            // Apply to both fans every cycle. This re-applies control if AWCC or
            // another tool changes the boost between cycles.
            if (!SetBoth(hardware, cpuDuty, gpuDuty))
            {
                wmiFault = true;
                if (!_wmiFaultLogged)
                {
                    _logger.Warn("WMI fan write failed. Applying fail-safe.");
                    _wmiFaultLogged = true;
                }

                _guard.ForceMax("WMI fan write failed");
                _engine.ForceMaxForFault(_engineState);
                cpuDuty = gpuDuty = 100;
                cpuTarget = gpuTarget = 100;
            }
            else
            {
                _wmiFaultLogged = false;
            }
        }

        // Check read-back to detect AWCC or another service overwriting the boost.
        int readCpu = SafeGetBoost(0);
        int readGpu = SafeGetBoost(GpuFanIndex);
        bool cpuMismatch = readCpu is >= 0 and <= 100 && Math.Abs(readCpu - cpuDuty) > OverwriteTolerance;
        bool gpuMismatch = readGpu is >= 0 and <= 100 && Math.Abs(readGpu - gpuDuty) > OverwriteTolerance;
        bool mismatch = cpuMismatch || gpuMismatch;

        if (mismatch)
        {
            if (++_overwriteStreak >= AwccConflictThreshold)
            {
                if (!_awccConflict)
                {
                    _logger.Warn("AWCC conflict detected: fan boost was overwritten. Re-applying manual control each cycle.");
                    _awccConflict = true;
                }

                // Ask for manual mode again while the conflict lasts.
                hardware.UnlockManualControl();
            }
        }
        else
        {
            _overwriteStreak = Math.Max(0, _overwriteStreak - 1);
            if (_awccConflict && _overwriteStreak == 0)
            {
                _logger.Info("AWCC conflict cleared.");
                _awccConflict = false;
            }
        }

        double? cpuTemp = sensor.CpuOk && double.IsFinite(sensor.CpuTempC) ? sensor.CpuTempC : null;
        double? gpuTemp = sensor.GpuOk && double.IsFinite(sensor.GpuTempC) ? sensor.GpuTempC : null;

        var state = new ControllerState
        {
            HardwareReady = true,
            HardwareDescription = hardware.Description,
            HardwareError = _hardwareError,
            SensorError = sensorOk ? null : sensorError,
            Profile = settings.Profile,
            CpuTempC = cpuTemp,
            GpuTempC = gpuTemp,
            CpuRpm = cpuRpm,
            GpuRpm = gpuRpm,
            CpuDuty = cpuDuty,
            GpuDuty = gpuDuty,
            CpuTarget = cpuTarget,
            GpuTarget = gpuTarget,
            CpuHot = cpuHot,
            GpuHot = gpuHot,
            SensorFault = !sensorOk,
            WmiFault = wmiFault,
            AwccConflict = _awccConflict,
            MaxTestRunning = maxTestActiveNow,
            MaxTestSecondsLeft = testSecondsLeft,
            LastTestCpuRpm = settings.LastTestCpuRpm,
            LastTestGpuRpm = settings.LastTestGpuRpm,
            MaxCpuRpm = Math.Max(settings.MaxCpuRpm, _observedMaxCpu),
            MaxGpuRpm = Math.Max(settings.MaxGpuRpm, _observedMaxGpu),
            Timestamp = DateTime.Now
        };

        // One sample per minute, keeping the last 7 days.
        if (_lastSampleLogUtc == DateTime.MinValue || (now - _lastSampleLogUtc).TotalSeconds >= 60.0)
        {
            _logger.Sample(
                DateTime.Now,
                cpuTemp,
                gpuTemp,
                cpuRpm >= 0 ? cpuRpm : null,
                gpuRpm >= 0 ? gpuRpm : null,
                cpuDuty,
                gpuDuty,
                settings.Profile,
                !sensorOk || wmiFault || _awccConflict);
            _lastSampleLogUtc = now;
        }

        return Publish(state);
    }

    private static bool SetBoth(IFanHardware hardware, int cpuDuty, int gpuDuty)
    {
        int gpuIndex = hardware.FanCount >= 2 ? 1 : 0;
        try
        {
            bool cpuOk = hardware.SetBoost(0, cpuDuty);
            bool gpuOk = hardware.SetBoost(gpuIndex, gpuDuty);
            return cpuOk && gpuOk;
        }
        catch
        {
            return false;
        }
    }

    private int SafeGetRpm(int fan)
    {
        try
        {
            return _hardware?.GetRpm(fan) ?? -1;
        }
        catch
        {
            return -1;
        }
    }

    private int SafeGetBoost(int fan)
    {
        try
        {
            return _hardware?.GetBoost(fan) ?? -1;
        }
        catch
        {
            return -1;
        }
    }

    private ControllerState Publish(ControllerState state)
    {
        lock (_stateGate)
        {
            _state = state;
        }

        try
        {
            StateChanged?.Invoke(state);
        }
        catch (Exception ex)
        {
            _logger.Error($"State listener failed: {ex.Message}");
        }

        return state;
    }

    /// <summary>
    /// Stops the loop and applies the configured exit behavior. Idempotent.
    /// </summary>
    public void Shutdown(string reason)
    {
        lock (_shutdownGate)
        {
            if (_shutdownDone)
                return;
            _shutdownDone = true;
        }

        try
        {
            _cts.Cancel();
        }
        catch
        {
        }

        Wake();
        try
        {
            _loopTask?.Wait(3000);
        }
        catch
        {
            // The loop can already be finishing.
        }

        try
        {
            lock (_testGate)
            {
                if (_observedMaxDirty)
                {
                    int cpu = _observedMaxCpu;
                    int gpu = _observedMaxGpu;
                    _settings.Update(s =>
                    {
                        s.MaxCpuRpm = Math.Max(s.MaxCpuRpm, cpu);
                        s.MaxGpuRpm = Math.Max(s.MaxGpuRpm, gpu);
                    });
                    _observedMaxDirty = false;
                }
            }

            AppSettings settings = _settings.Snapshot();
            bool ok = _guard.RestoreOrMax(settings.ExitBehavior, reason);
            ControllerState current = State;
            Publish(current with
            {
                MaxTestRunning = false,
                WmiFault = !ok,
                Timestamp = DateTime.Now
            });
        }
        catch (Exception ex)
        {
            _logger.Error($"Shutdown restore error: {ex.Message}");
            _guard.ForceMax("shutdown restore error");
        }
    }

    /// <summary>
    /// Stops normal control and forces both fans to 100%. Used for crashes and
    /// unhandled exceptions. No thermal-mode restore is attempted here.
    /// </summary>
    public void EmergencyFallback(string reason)
    {
        _emergency = true;
        try
        {
            _cts.Cancel();
        }
        catch
        {
        }

        bool ok = _guard.ForceMax(reason);
        _logger.Error($"Emergency fallback: {reason}");
        ControllerState current = State;
        Publish(current with
        {
            CpuDuty = 100,
            GpuDuty = 100,
            CpuTarget = 100,
            GpuTarget = 100,
            MaxTestRunning = false,
            WmiFault = !ok,
            Timestamp = DateTime.Now
        });
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _cts.Cancel();
        }
        catch
        {
        }

        _sensors?.Dispose();
        _hardware?.Dispose();
        _cts.Dispose();
        _wake.Dispose();
    }
}
