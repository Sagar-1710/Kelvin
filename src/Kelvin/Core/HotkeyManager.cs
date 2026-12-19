using System.Windows.Threading;
using Kelvin.Data;
using Kelvin.Hardware;

namespace Kelvin.Core;

public sealed record HotkeyLearningResult
{
    public bool Success { get; init; }
    public bool Cancelled { get; init; }
    public bool TimedOut { get; init; }
    public HotkeyBinding? Binding { get; init; }
    public string? Error { get; init; }
    public AwccConflictInfo? Conflict { get; init; }
}

/// <summary>
/// Runs key learning and key matching. Detection order is the low-level
/// keyboard hook and Raw Input first, then WMI events after a short grace
/// period. Matched keys are swallowed in the hook, a repeat never fires
/// twice, and learning finishes after ten seconds with no key.
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    public static readonly TimeSpan LearningTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WmiGracePeriod = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan DuplicateRawWindow = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan ActionCooldown = TimeSpan.FromMilliseconds(300);

    private readonly SettingsStore _settings;
    private readonly Logger _logger;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timeoutTimer;
    private readonly DispatcherTimer _wmiGraceTimer;
    private readonly AlienwareWmiKeyWatcher _wmi = new();
    private readonly Dictionary<string, DateTime> _recentHookKeys = new(StringComparer.Ordinal);
    private readonly HashSet<uint> _heldRawKeys = new();

    private KeyboardCapture? _keyboard;
    private HotkeyAction? _learningAction;
    private HotkeyBinding? _pendingCapture;
    private HotkeyBinding? _bufferedWmiBinding;
    private CapturedKey? _releaseToIgnore;
    private DateTime _suppressAllUntilUtc = DateTime.MinValue;
    private DateTime _lastActionUtc = DateTime.MinValue;
    private HotkeyAction? _lastAction;
    private int _learningGeneration;
    private bool _started;
    private bool _disposed;

    public event Action<HotkeyAction>? ActionPressed;
    public event Action<HotkeyLearningResult>? LearningFinished;

    public bool IsLearning => _learningAction.HasValue || _pendingCapture is not null;
    public HotkeyAction? LearningAction => _learningAction;

    public HotkeyManager(SettingsStore settings, Logger logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _dispatcher = Dispatcher.CurrentDispatcher;

        _timeoutTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = LearningTimeout
        };
        _timeoutTimer.Tick += (_, _) => OnLearningTimeout();

        _wmiGraceTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = WmiGracePeriod
        };
        _wmiGraceTimer.Tick += (_, _) => OnWmiGraceElapsed();

        _wmi.KeyEvent += OnWmiKeyEvent;
    }

    public void Start()
    {
        if (_started || _disposed)
            return;
        _started = true;

        try
        {
            _keyboard = new KeyboardCapture(HandleKeyboardEvent);
            KeyboardCaptureStartResult result = _keyboard.Start();
            string status = $"Hotkey capture started: hook={result.HookInstalled}, raw keyboard={result.RawKeyboardRegistered}, raw consumer={result.RawConsumerRegistered}, raw vendor={result.RawVendorRegistered}.";
            if (!string.IsNullOrEmpty(result.Error))
                _logger.Warn(status + " " + result.Error);
            else
                _logger.Info(status);
        }
        catch (Exception ex)
        {
            _logger.Error("Hotkey capture start failed: " + ex.Message);
        }
    }

    public void BeginLearning(HotkeyAction action)
    {
        if (_disposed)
            return;

        _learningGeneration++;
        _pendingCapture = null;
        _bufferedWmiBinding = null;
        _releaseToIgnore = null;
        _suppressAllUntilUtc = DateTime.MinValue;
        _learningAction = action;
        _wmiGraceTimer.Stop();
        _timeoutTimer.Stop();
        _timeoutTimer.Start();

        try
        {
            _wmi.BeginListening();
        }
        catch
        {
        }
    }

    public void CancelLearning()
    {
        if (_disposed || (_learningAction is null && _pendingCapture is null))
            return;

        _learningGeneration++;
        _learningAction = null;
        _pendingCapture = null;
        _bufferedWmiBinding = null;
        _releaseToIgnore = null;
        StopLearningInfrastructure();
        LearningFinished?.Invoke(new HotkeyLearningResult { Cancelled = true });
    }

    public bool DisableMapping(HotkeyAction action)
    {
        if (_disposed)
            return false;

        bool saved = _settings.Update(s =>
        {
            HotkeyBinding? slot = s.Hotkeys.FirstOrDefault(h => h.Action == action);
            slot?.MakeUnassigned();
        });

        if (saved)
            _logger.Info($"Hotkey disabled: {HotkeyActions.Title(action)}.");
        return saved;
    }

    private bool HandleKeyboardEvent(CapturedKey key)
    {
        try
        {
            return HandleKeyboardEventCore(key);
        }
        catch (Exception ex)
        {
            try
            {
                _logger.Error("Hotkey handling error: " + ex.Message);
            }
            catch
            {
            }

            return false;
        }
    }

    private bool HandleKeyboardEventCore(CapturedKey key)
    {
        if (_disposed)
            return false;

        bool fromHook = key.Source == HotkeySource.KeyboardHook;
        bool rawKeyboard = key.Source == HotkeySource.RawInput && string.IsNullOrEmpty(key.RawSignature);
        DateTime now = DateTime.UtcNow;

        if (_pendingCapture is not null)
            return fromHook;

        if (_releaseToIgnore is CapturedKey ignore)
        {
            if (SamePhysicalKey(ignore, key))
            {
                if (!key.IsKeyDown)
                    _releaseToIgnore = null;
                return fromHook;
            }
        }

        bool modifier = fromHook && HotkeyText.IsModifierKey(key.VirtualKey);

        if (_learningAction is HotkeyAction action)
        {
            if (!key.IsKeyDown)
                return fromHook && !modifier;
            if (modifier)
                return false;
            if (fromHook && key.IsRepeat)
                return true;

            if (key.VirtualKey == 0x1B && key.Modifiers == HotkeyModifiers.None)
            {
                _dispatcher.BeginInvoke(new Action(CancelLearning), DispatcherPriority.Input);
                return true;
            }

            CaptureLearningKey(key, action);
            return fromHook;
        }

        if (rawKeyboard)
        {
            uint id = RawKeyId(key);
            if (!key.IsKeyDown)
            {
                _heldRawKeys.Remove(id);
                return false;
            }

            if (!_heldRawKeys.Add(id))
                return false;
        }

        if (!key.IsKeyDown)
        {
            if (!fromHook)
                return false;
            HotkeyBinding? upBinding = HotkeyMatcher.Find(_settings.Snapshot().Hotkeys, key.ToInput());
            return upBinding is not null;
        }

        HotkeyBinding? match = HotkeyMatcher.Find(_settings.Snapshot().Hotkeys, key.ToInput());
        if (match is null)
        {
            if (fromHook)
                RememberHookKey(key, now);
            return false;
        }

        if (fromHook)
        {
            RememberHookKey(key, now);
            if (key.IsRepeat)
                return true;
        }
        else if (rawKeyboard && WasHandledByHookRecently(key, now))
        {
            return false;
        }

        if (now < _suppressAllUntilUtc)
            return fromHook;

        if (_lastAction == match.Action && (now - _lastActionUtc) < ActionCooldown)
            return fromHook;

        _lastAction = match.Action;
        _lastActionUtc = now;
        HotkeyAction actionToRun = match.Action;
        _logger.Info($"Hotkey pressed: {HotkeyActions.Title(actionToRun)} ({match.DisplayName}).");
        _dispatcher.BeginInvoke(new Action(() => ActionPressed?.Invoke(actionToRun)), DispatcherPriority.Input);
        return fromHook;
    }

    private void CaptureLearningKey(CapturedKey key, HotkeyAction action)
    {
        var binding = new HotkeyBinding { Action = action };

        if (!string.IsNullOrEmpty(key.RawSignature))
        {
            binding.Source = HotkeySource.RawInput;
            binding.RawSignature = key.RawSignature;
            binding.Modifiers = key.Modifiers;
        }
        else
        {
            binding.Source = key.Source == HotkeySource.RawInput ? HotkeySource.RawInput : HotkeySource.KeyboardHook;
            binding.ScanCode = key.ScanCode;
            binding.VirtualKey = key.VirtualKey;
            binding.Extended = key.ScanCode > 0 && key.Extended;
            binding.Modifiers = key.Modifiers;
        }

        binding.Normalize(action);
        if (!binding.IsAssigned)
            return;

        int generation = _learningGeneration;
        _learningAction = null;
        _pendingCapture = binding;
        _releaseToIgnore = string.IsNullOrEmpty(key.RawSignature) ? key : null;
        _suppressAllUntilUtc = string.IsNullOrEmpty(key.RawSignature)
            ? DateTime.MinValue
            : DateTime.UtcNow.AddMilliseconds(400);
        StopLearningInfrastructure();
        _dispatcher.BeginInvoke(new Action(() => FinishCapture(binding, generation)), DispatcherPriority.Input);
    }

    private void OnWmiKeyEvent(WmiKeyNotification notification)
    {
        if (_disposed)
            return;
        try
        {
            _dispatcher.BeginInvoke(new Action(() => BufferWmiKey(notification)), DispatcherPriority.Input);
        }
        catch
        {
        }
    }

    private void BufferWmiKey(WmiKeyNotification notification)
    {
        if (_disposed || _learningAction is null || _pendingCapture is not null)
            return;
        if (DateTime.UtcNow < _suppressAllUntilUtc)
            return;

        var binding = new HotkeyBinding
        {
            Action = _learningAction.Value,
            Source = HotkeySource.WmiEvent,
            WmiFingerprint = notification.Fingerprint,
            DisplayName = notification.DisplayName
        };
        binding.Normalize(binding.Action);
        if (!binding.IsAssigned)
            return;

        _bufferedWmiBinding = binding;
        _wmiGraceTimer.Stop();
        _wmiGraceTimer.Start();
    }

    private void OnWmiGraceElapsed()
    {
        _wmiGraceTimer.Stop();
        if (_disposed || _learningAction is null || _pendingCapture is not null ||
            _bufferedWmiBinding is not HotkeyBinding binding)
        {
            return;
        }

        int generation = _learningGeneration;
        HotkeyAction action = _learningAction.Value;
        binding.Action = action;
        binding.Normalize(action);
        _learningAction = null;
        _pendingCapture = binding;
        _bufferedWmiBinding = null;
        _suppressAllUntilUtc = DateTime.UtcNow.AddMilliseconds(400);
        StopLearningInfrastructure();
        _dispatcher.BeginInvoke(new Action(() => FinishCapture(binding, generation)), DispatcherPriority.Input);
    }

    private void FinishCapture(HotkeyBinding binding, int generation)
    {
        if (_disposed || generation != _learningGeneration)
            return;

        _learningGeneration++;
        _pendingCapture = null;
        _bufferedWmiBinding = null;

        AppSettings snapshot = _settings.Snapshot();
        HotkeyBinding? duplicate = snapshot.Hotkeys.FirstOrDefault(h =>
            h.Action != binding.Action && h.IsAssigned && h.SameKeyAs(binding));
        if (duplicate is not null)
        {
            _releaseToIgnore = null;
            string message = $"This key is already assigned to {HotkeyActions.Title(duplicate.Action).ToLowerInvariant()}.";
            _logger.Warn("Hotkey learning rejected: " + message);
            LearningFinished?.Invoke(new HotkeyLearningResult
            {
                Success = false,
                Binding = binding,
                Error = message
            });
            return;
        }

        bool saved = _settings.Update(s =>
        {
            HotkeyBinding? slot = s.Hotkeys.FirstOrDefault(h => h.Action == binding.Action);
            if (slot is null)
            {
                s.Hotkeys.Add(binding);
                return;
            }

            slot.Source = binding.Source;
            slot.ScanCode = binding.ScanCode;
            slot.VirtualKey = binding.VirtualKey;
            slot.Extended = binding.Extended;
            slot.Modifiers = binding.Modifiers;
            slot.RawSignature = binding.RawSignature;
            slot.WmiFingerprint = binding.WmiFingerprint;
            slot.DisplayName = binding.DisplayName;
        });

        if (!saved)
        {
            _releaseToIgnore = null;
            _logger.Error("Could not save the hotkey setting.");
            LearningFinished?.Invoke(new HotkeyLearningResult
            {
                Success = false,
                Binding = binding,
                Error = "Could not save the key setting."
            });
            return;
        }

        HotkeyBinding savedBinding = _settings.Snapshot().Hotkeys.First(h => h.Action == binding.Action);
        AwccConflictInfo? conflict = AwccConflictDetector.Check(savedBinding);
        _logger.Info($"Hotkey assigned: {HotkeyActions.Title(binding.Action)} = {savedBinding.DisplayName}." +
                     (conflict is null ? string.Empty : " " + conflict.Message));
        LearningFinished?.Invoke(new HotkeyLearningResult
        {
            Success = true,
            Binding = savedBinding,
            Conflict = conflict
        });
    }

    private void OnLearningTimeout()
    {
        _timeoutTimer.Stop();
        if (_disposed || (_learningAction is null && _pendingCapture is null))
            return;

        _learningGeneration++;
        _learningAction = null;
        _pendingCapture = null;
        _bufferedWmiBinding = null;
        _releaseToIgnore = null;
        _suppressAllUntilUtc = DateTime.MinValue;
        StopLearningInfrastructure();
        _logger.Warn("Hotkey learning timed out: this key is not visible to Windows.");
        LearningFinished?.Invoke(new HotkeyLearningResult { TimedOut = true });
    }

    private void StopLearningInfrastructure()
    {
        _timeoutTimer.Stop();
        _wmiGraceTimer.Stop();
        _bufferedWmiBinding = null;
        try
        {
            _wmi.StopListening();
        }
        catch
        {
        }
    }

    private static bool SamePhysicalKey(CapturedKey a, CapturedKey b)
    {
        if (!string.IsNullOrEmpty(a.RawSignature) || !string.IsNullOrEmpty(b.RawSignature))
            return string.Equals(a.RawSignature, b.RawSignature, StringComparison.Ordinal);
        if (a.ScanCode > 0 && b.ScanCode > 0)
            return a.ScanCode == b.ScanCode && a.Extended == b.Extended;
        return a.VirtualKey > 0 && a.VirtualKey == b.VirtualKey;
    }

    private static uint RawKeyId(CapturedKey key) =>
        (uint)(key.ScanCode | (key.VirtualKey << 8) | (key.Extended ? 1 << 16 : 0));

    private static string HookKeySignature(CapturedKey key) =>
        $"{key.ScanCode}:{key.VirtualKey}:{(key.Extended ? 1 : 0)}:{key.Modifiers}";

    private void RememberHookKey(CapturedKey key, DateTime now)
    {
        _recentHookKeys[HookKeySignature(key)] = now;
        if (_recentHookKeys.Count <= 32)
            return;

        DateTime cutoff = now.AddSeconds(-2);
        foreach (string stale in _recentHookKeys.Where(p => p.Value < cutoff).Select(p => p.Key).ToList())
            _recentHookKeys.Remove(stale);
    }

    private bool WasHandledByHookRecently(CapturedKey key, DateTime now) =>
        _recentHookKeys.TryGetValue(HookKeySignature(key), out DateTime seen) &&
        (now - seen) < DuplicateRawWindow;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _learningGeneration++;
        _learningAction = null;
        _pendingCapture = null;
        _bufferedWmiBinding = null;
        _releaseToIgnore = null;
        StopLearningInfrastructure();
        _timeoutTimer.Stop();
        _wmiGraceTimer.Stop();
        _wmi.KeyEvent -= OnWmiKeyEvent;
        _wmi.Dispose();
        _keyboard?.Dispose();
        _keyboard = null;
    }
}
