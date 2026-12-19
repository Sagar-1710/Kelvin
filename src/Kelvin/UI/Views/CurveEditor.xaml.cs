using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Kelvin.Data;
using Kelvin.UI.Controls;

namespace Kelvin.UI.Views;

public partial class CurveEditor : UserControl
{
    private const double MinTempC = 30.0;
    private const double MaxTempC = 100.0;
    private const int MinPoints = 3;
    private const int MaxPoints = 8;

    private readonly ObservableCollection<CurvePointVm> _points = new();
    private FanChannel _channel = FanChannel.Cpu;
    private TemperatureUnit _unit = TemperatureUnit.Celsius;
    private bool _loading;

    public event EventHandler? CurveChanged;
    public event EventHandler? CurveCommitted;

    public CurveEditor()
    {
        InitializeComponent();
        RowsControl.ItemsSource = _points;
        Graph.PointsChanged += (_, _) => CurveChanged?.Invoke(this, EventArgs.Empty);
        Graph.DragCompleted += (_, _) => CurveCommitted?.Invoke(this, EventArgs.Empty);
        Graph.SelectionChanged += (_, _) => UpdateButtons();
    }

    public void LoadCurve(IReadOnlyList<FanCurvePoint> curve, FanChannel channel, TemperatureUnit unit)
    {
        _loading = true;
        _channel = channel;
        _unit = unit;

        _points.Clear();
        foreach (FanCurvePoint point in curve)
            _points.Add(new CurvePointVm(point.TempC, point.Duty, unit));

        Brush lineBrush = (Brush)FindResource(channel == FanChannel.Cpu ? "TextPrimaryBrush" : "TextSecondaryBrush");
        Graph.SetData(_points, unit, lineBrush);
        Graph.SetSelectedIndex(_points.Count > 0 ? 0 : -1);
        TempHeader.Text = "TEMP " + TemperatureMath.UnitSuffix(unit);
        _loading = false;
        UpdateButtons();
    }

    public List<FanCurvePoint> GetCurve() =>
        _points.Select(p => new FanCurvePoint(p.TempC, p.Duty)).ToList();

    private void UpdateButtons()
    {
        AddButton.IsEnabled = _points.Count < MaxPoints;
        RemoveButton.IsEnabled = _points.Count > MinPoints && Graph.SelectedIndex >= 0;
        HintText.Text = $"{_points.Count} / {MaxPoints} POINTS";
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_points.Count >= MaxPoints)
            return;

        int bestIndex = -1;
        double bestGap = 0;
        for (int i = 0; i < _points.Count - 1; i++)
        {
            double a = Math.Round(TemperatureMath.ToDisplay(_points[i].TempC, _unit), MidpointRounding.AwayFromZero);
            double b = Math.Round(TemperatureMath.ToDisplay(_points[i + 1].TempC, _unit), MidpointRounding.AwayFromZero);
            double gap = b - a;
            if (gap > bestGap)
            {
                bestGap = gap;
                bestIndex = i;
            }
        }

        if (bestIndex < 0 || bestGap < 2.0)
            return;

        CurvePointVm left = _points[bestIndex];
        CurvePointVm right = _points[bestIndex + 1];
        double leftDisplay = Math.Round(TemperatureMath.ToDisplay(left.TempC, _unit), MidpointRounding.AwayFromZero);
        double rightDisplay = Math.Round(TemperatureMath.ToDisplay(right.TempC, _unit), MidpointRounding.AwayFromZero);
        double newDisplay = Math.Clamp(Math.Round((leftDisplay + rightDisplay) / 2.0, MidpointRounding.AwayFromZero),
            leftDisplay + 1.0, rightDisplay - 1.0);
        double fraction = (newDisplay - leftDisplay) / (rightDisplay - leftDisplay);
        double newDuty = Math.Round(left.Duty + (right.Duty - left.Duty) * fraction, MidpointRounding.AwayFromZero);
        double newTempC = TemperatureMath.FromDisplay(newDisplay, _unit);

        _points.Insert(bestIndex + 1, new CurvePointVm(newTempC, newDuty, _unit));
        Graph.Refresh();
        Graph.SetSelectedIndex(bestIndex + 1);
        UpdateButtons();
        CurveChanged?.Invoke(this, EventArgs.Empty);
        CurveCommitted?.Invoke(this, EventArgs.Empty);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_points.Count <= MinPoints || Graph.SelectedIndex < 0)
            return;

        int index = Graph.SelectedIndex;
        _points.RemoveAt(index);
        Graph.Refresh();
        Graph.SetSelectedIndex(Math.Min(index, _points.Count - 1));
        UpdateButtons();
        CurveChanged?.Invoke(this, EventArgs.Empty);
        CurveCommitted?.Invoke(this, EventArgs.Empty);
    }

    private void Box_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
            CommitBox(box, false);
    }

    private void Box_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box)
            return;

        if (e.Key == Key.Enter)
        {
            CommitBox(box, true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (box.DataContext is CurvePointVm vm)
                vm.Refresh();
            e.Handled = true;
        }
    }

    private void CommitBox(TextBox box, bool selectAll)
    {
        if (_loading || box.DataContext is not CurvePointVm vm)
            return;

        int index = _points.IndexOf(vm);
        if (index < 0)
            return;

        double currentTempDisplay = Math.Round(TemperatureMath.ToDisplay(vm.TempC, _unit), MidpointRounding.AwayFromZero);
        double currentDuty = Math.Round(vm.Duty, MidpointRounding.AwayFromZero);

        if (!TryParseNumber(box.Text, out double typed))
        {
            vm.Refresh();
            return;
        }

        double newTempDisplay = currentTempDisplay;
        double newDuty = currentDuty;
        if (Equals(box.Tag, "TEMP"))
            newTempDisplay = typed;
        else
            newDuty = typed;

        double minDisplay = Math.Ceiling(TemperatureMath.ToDisplay(MinTempC, _unit));
        double maxDisplay = Math.Floor(TemperatureMath.ToDisplay(MaxTempC, _unit));
        if (index > 0)
        {
            double previous = Math.Ceiling(TemperatureMath.ToDisplay(_points[index - 1].TempC, _unit));
            minDisplay = Math.Max(minDisplay, previous + 1.0);
        }

        if (index < _points.Count - 1)
        {
            double next = Math.Floor(TemperatureMath.ToDisplay(_points[index + 1].TempC, _unit));
            maxDisplay = Math.Min(maxDisplay, next - 1.0);
        }

        if (minDisplay <= maxDisplay)
            newTempDisplay = Math.Clamp(Math.Round(newTempDisplay, MidpointRounding.AwayFromZero), minDisplay, maxDisplay);
        newDuty = Math.Clamp(Math.Round(newDuty, MidpointRounding.AwayFromZero), 0.0, 100.0);

        bool changed = Math.Abs(newTempDisplay - currentTempDisplay) > 1e-9 || Math.Abs(newDuty - currentDuty) > 1e-9;
        if (changed)
        {
            vm.SetFromDisplay(newTempDisplay, newDuty);
            Graph.SetSelectedIndex(index);
            Graph.Refresh();
            CurveChanged?.Invoke(this, EventArgs.Empty);
            CurveCommitted?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            vm.Refresh();
        }

        if (selectAll)
            box.SelectAll();
    }

    private static bool TryParseNumber(string text, out double value)
    {
        string trimmed = text.Trim().TrimEnd('%', '°', 'C', 'F').Trim();
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
               || double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }
}
