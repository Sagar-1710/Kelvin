using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Kelvin.Core;
using Kelvin.Data;
using Kelvin.UI.Views;

namespace Kelvin.UI;

public partial class MainWindow : Window
{
    private readonly FanController _controller;
    private readonly SettingsStore _settings;
    private readonly ProfileStore _profiles;
    private readonly Logger _logger;
    private readonly OverviewView _overview;
    private readonly CurvesView _curves;
    private readonly LogView _log;
    private readonly SettingsView _settingsView;

    private bool _allowClose;
    private string _currentView = "Overview";

    public event EventHandler? ExitRequested;
    private DateTime _lastLogRefreshUtc = DateTime.MinValue;

    public MainWindow(FanController controller, SettingsStore settings, ProfileStore profiles, Logger logger, HotkeyManager? hotkeys = null)
    {
        _controller = controller;
        _settings = settings;
        _profiles = profiles;
        _logger = logger;

        InitializeComponent();

        _overview = new OverviewView();
        _curves = new CurvesView();
        _log = new LogView();
        _settingsView = new SettingsView();

        _overview.Initialize(controller, settings);
        _curves.Initialize(profiles, settings, logger, () => controller.Wake());
        _log.Initialize(logger, settings);
        _settingsView.Initialize(settings, logger, hotkeys);
        _settingsView.SettingsChanged += OnSettingsChanged;
        controller.StateChanged += OnControllerStateChanged;

        ShowView("Overview", false);
    }

    public void AllowClose()
    {
        _allowClose = true;
    }

    public void ShowFromTray()
    {
        if (_allowClose)
            return;
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Focus();
    }

    private void OnControllerStateChanged(ControllerState state)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(() => ApplyState(state)));
            return;
        }

        ApplyState(state);
    }

    private void ApplyState(ControllerState state)
    {
        _overview.UpdateState(state);

        if (_currentView == "Log" && (DateTime.UtcNow - _lastLogRefreshUtc).TotalSeconds >= 5.0)
        {
            _log.Refresh();
            _lastLogRefreshUtc = DateTime.UtcNow;
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        _overview.Refresh();
        _curves.RefreshFromSettings();
        _log.Refresh();
        _controller.Wake();
    }

    private void ShowView(string name, bool animate = true)
    {
        if (_currentView == "Settings" && name != "Settings")
            _settingsView.CancelHotkeyLearning();
        _currentView = name;
        NavOverview.IsChecked = name == "Overview";
        NavCurves.IsChecked = name == "Curves";
        NavLog.IsChecked = name == "Log";
        NavSettings.IsChecked = name == "Settings";

        FrameworkElement view;
        switch (name)
        {
            case "Curves":
                _curves.RefreshFromSettings();
                view = _curves;
                break;
            case "Log":
                _log.Refresh();
                _lastLogRefreshUtc = DateTime.UtcNow;
                view = _log;
                break;
            case "Settings":
                _settingsView.RefreshFromSettings();
                view = _settingsView;
                break;
            default:
                _overview.Refresh();
                view = _overview;
                break;
        }

        ViewHost.Content = view;
        if (animate)
        {
            var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(120));
            ViewHost.BeginAnimation(OpacityProperty, fade);
        }
        else
        {
            ViewHost.Opacity = 1.0;
        }
    }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string name })
            ShowView(name);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (WindowState == WindowState.Normal)
        {
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        _settingsView.CancelHotkeyLearning();
        WindowState = WindowState.Minimized;
    }

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        ToggleMaximize();
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        _settingsView.CancelHotkeyLearning();
        Hide();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        _settingsView.CancelHotkeyLearning();
        Hide();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
            return;

        // Closing the window hides it to the tray. Fan control keeps running.
        e.Cancel = true;
        _settingsView.CancelHotkeyLearning();
        Hide();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Q && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            ExitRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (MaximizeGlyph is null)
            return;

        bool maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.Data = Geometry.Parse(maximized
            ? "M2,0 L9,0 L9,7 M0,2 L7,2 L7,9 L0,9 Z"
            : "M0,0 L9,0 L9,9 L0,9 Z");
        MaximizeButton.ToolTip = maximized ? "Restore" : "Maximize";
    }

    protected override void OnClosed(EventArgs e)
    {
        _controller.StateChanged -= OnControllerStateChanged;
        _settingsView.SettingsChanged -= OnSettingsChanged;
        base.OnClosed(e);
    }
}
