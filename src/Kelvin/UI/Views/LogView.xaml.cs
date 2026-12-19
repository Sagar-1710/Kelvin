using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Kelvin.Data;

namespace Kelvin.UI.Views;

public partial class LogView : UserControl
{
    private Logger? _logger;
    private SettingsStore? _settings;

    public LogView()
    {
        InitializeComponent();
    }

    public void Initialize(Logger logger, SettingsStore settings)
    {
        _logger = logger;
        _settings = settings;
        Refresh();
    }

    public void Refresh()
    {
        if (_logger is null || _settings is null)
            return;

        TemperatureUnit unit = _settings.Snapshot().Unit;
        string suffix = TemperatureMath.UnitSuffix(unit);
        CpuTempHeader.Text = "CPU " + suffix;
        GpuTempHeader.Text = "GPU " + suffix;

        List<LogRow> rows = _logger.ReadRecentSamples(250).Select(s => new LogRow(
            s.Timestamp.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
            FormatTemp(s.CpuTempC, unit),
            FormatTemp(s.GpuTempC, unit),
            FormatRpm(s.CpuRpm),
            FormatRpm(s.GpuRpm),
            FormatDuty(s.CpuDuty),
            FormatDuty(s.GpuDuty))).ToList();

        RowsControl.ItemsSource = rows;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string FormatTemp(double? celsius, TemperatureUnit unit) =>
        celsius.HasValue
            ? Math.Round(TemperatureMath.ToDisplay(celsius.Value, unit), MidpointRounding.AwayFromZero)
                .ToString("0", CultureInfo.InvariantCulture)
            : "--";

    private static string FormatRpm(int? rpm) =>
        rpm.HasValue ? rpm.Value.ToString("N0", CultureInfo.InvariantCulture) : "--";

    private static string FormatDuty(int? duty) =>
        duty.HasValue ? duty.Value.ToString(CultureInfo.InvariantCulture) + "%" : "--";

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_logger is null)
            return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{_logger.DirectoryPath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.Warn("Could not open the log folder: " + ex.Message);
        }
    }

    private sealed record LogRow(string Time, string CpuTemp, string GpuTemp, string CpuRpm, string GpuRpm, string CpuDuty, string GpuDuty);
}
