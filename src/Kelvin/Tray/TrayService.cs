using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Kelvin.Core;
using Kelvin.Data;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Kelvin.Tray;

/// <summary>
/// System tray icon with a custom WPF menu for profiles and exit.
/// Left click opens the main window. Right click opens the menu.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly FanController _controller;
    private readonly SettingsStore _settings;
    private readonly Action _show;
    private readonly Action _exit;
    private readonly Action<string> _setProfile;
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Drawing.Icon _icon;
    private readonly ContextMenu _menu;
    private readonly Dictionary<string, MenuItem> _profileItems = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public TrayService(FanController controller, SettingsStore settings, Action show, Action exit, Action<string> setProfile)
    {
        _controller = controller;
        _settings = settings;
        _show = show;
        _exit = exit;
        _setProfile = setProfile;

        _icon = TrayIconFactory.CreateIcon(32);
        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _icon,
            Text = "Kelvin",
            Visible = true
        };
        _notifyIcon.MouseUp += NotifyIcon_MouseUp;

        _menu = BuildMenu();
        _controller.StateChanged += OnStateChanged;
        ApplyState(_controller.State);
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu
        {
            Style = (Style)Application.Current.FindResource("TrayMenuStyle"),
            Placement = PlacementMode.MousePoint
        };

        menu.Items.Add(CreateItem("OPEN KELVIN", () => _show()));
        menu.Items.Add(CreateSeparator());

        foreach (string name in ProfileNames.All)
        {
            string profile = name;
            MenuItem item = CreateItem(profile.ToUpperInvariant(), () => _setProfile(profile));
            _profileItems[profile] = item;
            menu.Items.Add(item);
        }

        menu.Items.Add(CreateSeparator());
        menu.Items.Add(CreateItem("EXIT", () => _exit()));
        return menu;
    }

    private static MenuItem CreateItem(string header, Action action)
    {
        var item = new MenuItem
        {
            Header = header,
            Style = (Style)Application.Current.FindResource("TrayMenuItemStyle")
        };
        item.Click += (_, _) => action();
        return item;
    }

    private static Separator CreateSeparator() => new()
    {
        Style = (Style)Application.Current.FindResource("TrayMenuSeparatorStyle")
    };

    private void NotifyIcon_MouseUp(object? sender, Forms.MouseEventArgs e)
    {
        if (e.Button == Forms.MouseButtons.Left)
        {
            _show();
        }
        else if (e.Button == Forms.MouseButtons.Right)
        {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed)
                    return;
                try
                {
                    _menu.Placement = PlacementMode.MousePoint;
                    _menu.IsOpen = true;
                }
                catch
                {
                    // A tray menu failure must not stop fan control.
                }
            }));
        }
    }

    private void OnStateChanged(ControllerState state)
    {
        Application? app = Application.Current;
        if (app is null || app.Dispatcher.HasShutdownStarted)
            return;
        app.Dispatcher.BeginInvoke(new Action(() => ApplyState(state)));
    }

    private void ApplyState(ControllerState state)
    {
        if (_disposed)
            return;

        foreach (KeyValuePair<string, MenuItem> pair in _profileItems)
            pair.Value.IsChecked = string.Equals(pair.Key, state.Profile, StringComparison.OrdinalIgnoreCase);

        AppSettings settings = _settings.Snapshot();
        TemperatureUnit unit = settings.Unit;
        string cpu = state.CpuTempC.HasValue ? FormatTemp(state.CpuTempC.Value, unit) : "--";
        string gpu = state.GpuTempC.HasValue ? FormatTemp(state.GpuTempC.Value, unit) : "--";

        string text = $"Kelvin | CPU {cpu} GPU {gpu}";
        if (state.IsManual)
            text += $" | Manual {settings.ManualDuty}%";
        if (!state.HardwareReady)
            text = "Kelvin | fan control unavailable";
        else if (state.SensorFault)
            text += " | sensor fault";
        else if (state.WmiFault)
            text += " | WMI fault";
        else if (state.AwccConflict)
            text += " | AWCC conflict";

        if (text.Length > 63)
            text = text[..63];
        _notifyIcon.Text = text;
    }

    private static string FormatTemp(double celsius, TemperatureUnit unit) =>
        Math.Round(TemperatureMath.ToDisplay(celsius, unit), MidpointRounding.AwayFromZero)
            .ToString("0", CultureInfo.InvariantCulture);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _controller.StateChanged -= OnStateChanged;
        _notifyIcon.MouseUp -= NotifyIcon_MouseUp;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
        _menu.IsOpen = false;
    }
}
