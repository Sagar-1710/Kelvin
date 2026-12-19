using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kelvin.Core;
using Kelvin.Data;
using Kelvin.UI.Controls;

namespace Kelvin.UI.Views;

public partial class OverviewView : UserControl
{
    private readonly List<TempPoint> _samples = new();
    private FanController? _controller;
    private SettingsStore? _settings;
    private bool _suppressProfile;

    public OverviewView()
    {
        InitializeComponent();
    }

    public void Initialize(FanController controller, SettingsStore settings)
    {
        _controller = controller;
        _settings = settings;
        UpdateState(controller.State);
    }

    public void Refresh()
    {
        if (_controller is not null)
            UpdateState(_controller.State);
    }

    public void UpdateState(ControllerState s)
    {
        if (_settings is null)
            return;

        AppSettings settings = _settings.Snapshot();
        TemperatureUnit unit = settings.Unit;
        Brush primary = (Brush)FindResource("TextPrimaryBrush");
        Brush secondary = (Brush)FindResource("TextSecondaryBrush");
        Brush accent = (Brush)FindResource("AccentBrush");

        CpuTempText.Text = s.CpuTempC.HasValue ? FormatTemp(s.CpuTempC.Value, unit) : "--";
        GpuTempText.Text = s.GpuTempC.HasValue ? FormatTemp(s.GpuTempC.Value, unit) : "--";
        CpuUnitText.Text = TemperatureMath.UnitSuffix(unit);
        GpuUnitText.Text = TemperatureMath.UnitSuffix(unit);

        CpuRpmText.Text = FormatRpm(s.CpuRpm);
        GpuRpmText.Text = FormatRpm(s.GpuRpm);
        CpuDutyText.Text = $"{s.CpuDuty}%";
        GpuDutyText.Text = $"{s.GpuDuty}%";

        CpuDutyBar.Value = Math.Clamp(s.CpuDuty, 0, 100);
        GpuDutyBar.Value = Math.Clamp(s.GpuDuty, 0, 100);
        CpuDutyBar.Foreground = s.CpuHot ? accent : primary;
        GpuDutyBar.Foreground = s.GpuHot ? accent : primary;
        CpuTempText.Foreground = s.CpuHot ? accent : primary;
        GpuTempText.Foreground = s.GpuHot ? accent : primary;

        UpdateStatus(s, primary, secondary, accent);

        _suppressProfile = true;
        SilentRadio.IsChecked = s.Profile == ProfileNames.Silent;
        BalancedRadio.IsChecked = s.Profile == ProfileNames.Balanced;
        MaxRadio.IsChecked = s.Profile == ProfileNames.Max;
        CustomRadio.IsChecked = s.Profile == ProfileNames.Custom;
        _suppressProfile = false;

        _samples.Add(new TempPoint(s.CpuTempC ?? double.NaN, s.GpuTempC ?? double.NaN));
        while (_samples.Count > TemperatureGraph.MaxSamples)
            _samples.RemoveAt(0);
        Graph.SetUnit(unit);
        Graph.SetSamples(_samples);

        MaxTestButton.IsEnabled = s.HardwareReady && !s.MaxTestRunning;
        MaxTestButton.Content = s.MaxTestRunning ? $"{Math.Max(0, s.MaxTestSecondsLeft)}S" : "MAX TEST";
        if (s.MaxTestRunning)
            LastTestText.Text = "RUNNING";
        else if (s.LastTestCpuRpm > 0 || s.LastTestGpuRpm > 0)
            LastTestText.Text = string.Create(CultureInfo.InvariantCulture, $"CPU {s.LastTestCpuRpm:N0}  GPU {s.LastTestGpuRpm:N0}");
        else
            LastTestText.Text = "CPU --  GPU --";
    }

    private void UpdateStatus(ControllerState s, Brush primary, Brush secondary, Brush accent)
    {
        string text;
        Brush brush;

        if (!s.HardwareReady)
        {
            text = "FAN CONTROL UNAVAILABLE";
            brush = accent;
        }
        else if (s.SensorFault)
        {
            text = "SENSOR FAULT / FANS 100%";
            brush = accent;
        }
        else if (s.WmiFault)
        {
            text = "WMI FAULT / RETRYING";
            brush = accent;
        }
        else if (s.AwccConflict)
        {
            text = "AWCC CONFLICT / RE-APPLYING";
            brush = accent;
        }
        else if (s.MaxTestRunning)
        {
            text = "MAX TEST";
            brush = primary;
        }
        else if (s.IsManual && _settings is not null)
        {
            text = $"MANUAL {_settings.Snapshot().ManualDuty}%";
            brush = primary;
        }
        else
        {
            text = "LIVE";
            brush = secondary;
        }

        StatusText.Text = text;
        StatusText.Foreground = brush;
        StatusDot.Fill = brush;
    }

    private static string FormatTemp(double celsius, TemperatureUnit unit) =>
        Math.Round(TemperatureMath.ToDisplay(celsius, unit), MidpointRounding.AwayFromZero)
            .ToString("0", CultureInfo.InvariantCulture);

    private static string FormatRpm(int rpm) =>
        rpm < 0 ? "----" : rpm.ToString("N0", CultureInfo.InvariantCulture);

    private void Profile_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressProfile || _controller is null)
            return;
        if (sender is RadioButton { Tag: string name })
            _controller.SetProfile(name);
    }

    private void MaxTest_Click(object sender, RoutedEventArgs e)
    {
        _controller?.StartMaxTest();
    }
}
