using System.Windows;
using System.Windows.Threading;
using Kelvin.Core;
using Kelvin.Data;
using Kelvin.Hardware;
using Kelvin.Tray;
using Kelvin.UI;

namespace Kelvin;

public partial class App : Application
{
    private const string MutexName = @"Local\Kelvin.SingleInstance";
    private const string ShowEventName = @"Local\Kelvin.ShowInstance";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private Thread? _showThread;
    private volatile bool _showThreadStop;

    private FanController? _controller;
    private TrayService? _tray;
    private MainWindow? _window;
    private Logger? _logger;
    private SettingsStore? _settingsStore;
    private ProfileStore? _profileStore;
    private HotkeyManager? _hotkeys;
    private HotkeyOverlay? _overlay;

    private volatile bool _shutdownCompleted;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool autoStart = e.Args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));
        _mutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            if (!autoStart)
                SignalExistingInstance();
            Shutdown();
            return;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        StartShowListener();

        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try
        {
            Bootstrap();
        }
        catch (Exception ex)
        {
            _logger?.Error("Startup failed: " + ex.Message);
            try
            {
                _controller?.EmergencyFallback("startup failure");
            }
            catch
            {
            }

            _shutdownCompleted = true;
            Shutdown(1);
        }
    }

    private void Bootstrap()
    {
        _settingsStore = SettingsStore.Load();
        _profileStore = ProfileStore.Load();
        _logger = new Logger();
        _logger.Info("Kelvin starting.");

        if (_settingsStore.Snapshot().StartWithWindows &&
            !AutoStartService.TrySetEnabled(true, out string taskMessage))
        {
            _logger.Warn("Auto-start registration failed: " + taskMessage);
            _settingsStore.Update(s => s.StartWithWindows = false);
        }

        IFanHardware? hardware = null;
        string? hardwareError = null;
        try
        {
            hardware = new AlienwareWmi();
        }
        catch (Exception ex)
        {
            hardwareError = ex.Message;
            _logger.Error("Alienware WMI init failed: " + ex.Message);
        }

        ISensorReader? sensors = null;
        string? sensorError = null;
        try
        {
            sensors = new SensorReader();
        }
        catch (Exception ex)
        {
            sensorError = ex.Message;
            _logger.Error("Sensor init failed: " + ex.Message);
        }

        _controller = new FanController(sensors, hardware, sensorError, hardwareError, _profileStore, _settingsStore, _logger);
        _hotkeys = new HotkeyManager(_settingsStore, _logger);
        _hotkeys.ActionPressed += OnHotkeyAction;
        _overlay = new HotkeyOverlay();
        _window = new MainWindow(_controller, _settingsStore, _profileStore, _logger, _hotkeys);
        _window.ExitRequested += (_, _) => RequestExit();
        MainWindow = _window;
        _tray = new TrayService(_controller, _settingsStore, ShowWindow, RequestExit, SetProfileFromTray);

        _controller.Start();
        _hotkeys.Start();

        bool startMinimized = _settingsStore.Snapshot().StartMinimized;
        if (!startMinimized || !_controller.State.HardwareReady)
            _window.Show();
    }

    private void StartShowListener()
    {
        _showThread = new Thread(() =>
        {
            while (!_showThreadStop)
            {
                try
                {
                    if (_showEvent is null || !_showEvent.WaitOne(250))
                        continue;
                    if (_exiting)
                        continue;
                    Dispatcher dispatcher = Dispatcher;
                    if (dispatcher.HasShutdownStarted)
                        break;
                    dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_exiting)
                            _window?.ShowFromTray();
                    }));
                }
                catch
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "KelvinShowListener"
        };
        _showThread.Start();
    }

    private void StopShowListener()
    {
        _showThreadStop = true;
        try
        {
            _showThread?.Join(500);
        }
        catch
        {
        }
    }

    private static void SignalExistingInstance()
    {
        for (int attempt = 0; attempt < 15; attempt++)
        {
            try
            {
                using EventWaitHandle existing = EventWaitHandle.OpenExisting(ShowEventName);
                existing.Set();
                return;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                Thread.Sleep(100);
            }
            catch
            {
                return;
            }
        }
    }

    private void ShowWindow()
    {
        if (_window is null)
            return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(ShowWindow));
            return;
        }

        _window.ShowFromTray();
    }

    private void SetProfileFromTray(string profile)
    {
        _controller?.SetProfile(profile);
    }

    private void OnHotkeyAction(HotkeyAction action)
    {
        if (_controller is null)
            return;

        try
        {
            HotkeyOutcome outcome = _controller.HandleHotkey(action);
            _overlay?.ShowOutcome(outcome);
        }
        catch (Exception ex)
        {
            _logger?.Error("Hotkey action failed: " + ex.Message);
        }
    }

    private void DisposeHotkeys()
    {
        if (_hotkeys is not null)
        {
            _hotkeys.ActionPressed -= OnHotkeyAction;
            _hotkeys.Dispose();
            _hotkeys = null;
        }

        if (_overlay is not null)
        {
            try
            {
                _overlay.ClosePermanently();
            }
            catch
            {
            }

            _overlay = null;
        }
    }

    private void RequestExit()
    {
        if (_exiting)
            return;
        _exiting = true;

        try
        {
            _controller?.Shutdown("application exit");
        }
        catch (Exception ex)
        {
            _logger?.Error("Shutdown error: " + ex.Message);
            try
            {
                _controller?.EmergencyFallback("shutdown error");
            }
            catch
            {
            }
        }

        _shutdownCompleted = true;
        DisposeHotkeys();

        try
        {
            _tray?.Dispose();
        }
        catch
        {
        }

        StopShowListener();

        if (_window is not null)
        {
            _window.AllowClose();
            _window.Close();
        }

        try
        {
            _controller?.Dispose();
        }
        catch
        {
        }

        _logger?.Info("Kelvin exited.");
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (_exiting)
            return;
        _exiting = true;

        try
        {
            _controller?.Shutdown("session ending");
        }
        catch (Exception ex)
        {
            _logger?.Error("Session-ending shutdown error: " + ex.Message);
            try
            {
                _controller?.EmergencyFallback("session ending");
            }
            catch
            {
            }
        }

        _shutdownCompleted = true;
        DisposeHotkeys();
        try
        {
            _tray?.Dispose();
        }
        catch
        {
        }

        StopShowListener();
        if (_window is not null)
        {
            _window.AllowClose();
            _window.Close();
        }

        try
        {
            _controller?.Dispose();
        }
        catch
        {
        }
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        string message = e.ExceptionObject is Exception ex ? ex.Message : "unknown error";
        _logger?.Error("Unhandled exception: " + message);
        if (!_shutdownCompleted)
        {
            try
            {
                _controller?.EmergencyFallback("unhandled exception: " + message);
            }
            catch
            {
            }
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger?.Error("UI exception: " + e.Exception.Message);
        if (_controller is not null && !_shutdownCompleted)
        {
            try
            {
                _controller.EmergencyFallback("UI exception: " + e.Exception.Message);
            }
            catch
            {
            }

            // Keep the tray alive with the fans locked at 100%.
            e.Handled = true;
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _logger?.Error("Background task exception: " + e.Exception.GetBaseException().Message);
        e.SetObserved();
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        if (!_shutdownCompleted)
        {
            try
            {
                _controller?.EmergencyFallback("process exit without shutdown");
            }
            catch
            {
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_shutdownCompleted && _controller is not null)
        {
            try
            {
                _controller.Shutdown("application exit");
            }
            catch
            {
                try
                {
                    _controller.EmergencyFallback("exit error");
                }
                catch
                {
                }
            }

            _shutdownCompleted = true;
        }

        try
        {
            _tray?.Dispose();
        }
        catch
        {
        }

        StopShowListener();
        DisposeHotkeys();
        try
        {
            _controller?.Dispose();
        }
        catch
        {
        }

        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;

        _showEvent?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
