using System.ComponentModel;
using System.Globalization;
using Kelvin.Data;

namespace Kelvin.UI.Controls;

public sealed class CurvePointVm : INotifyPropertyChanged
{
    public TemperatureUnit Unit { get; }

    public double TempC { get; private set; }
    public double Duty { get; private set; }

    public string TempDisplay =>
        Math.Round(TemperatureMath.ToDisplay(TempC, Unit), MidpointRounding.AwayFromZero)
            .ToString("0", CultureInfo.InvariantCulture);

    public string DutyDisplay =>
        Math.Round(Duty, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    public CurvePointVm(double tempC, double duty, TemperatureUnit unit)
    {
        Unit = unit;
        TempC = tempC;
        Duty = Math.Clamp(duty, 0.0, 100.0);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetFromDisplay(double tempDisplay, double duty)
    {
        TempC = TemperatureMath.FromDisplay(tempDisplay, Unit);
        Duty = Math.Clamp(duty, 0.0, 100.0);
        Refresh();
    }

    public void Refresh()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TempDisplay)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DutyDisplay)));
    }
}
