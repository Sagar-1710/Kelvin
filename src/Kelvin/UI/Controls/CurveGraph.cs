using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Kelvin.Data;

namespace Kelvin.UI.Controls;

/// <summary>
/// Editable fan curve. Points snap to whole numbers in the selected
/// temperature unit and stay ordered with at least one degree between them.
/// </summary>
public sealed class CurveGraph : FrameworkElement
{
    private const double LeftGutter = 32.0;
    private const double RightGutter = 10.0;
    private const double TopMargin = 12.0;
    private const double BottomMargin = 20.0;
    private const double HitRadius = 11.0;
    private const double MinTempC = 30.0;
    private const double MaxTempC = 100.0;

    private static readonly Brush GridBrush = Frozen(Color.FromRgb(0x2A, 0x2A, 0x2A));
    private static readonly Brush LabelBrush = Frozen(Color.FromRgb(0x8C, 0x87, 0x7F));
    private static readonly Brush PointFillBrush = Frozen(Color.FromRgb(0x14, 0x14, 0x14));
    private static readonly Typeface LabelTypeface = new(new FontFamily("Segoe UI Variable Text"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly double[] DutyTicks = { 0, 25, 50, 75, 100 };
    private static readonly double[] TempTicksC = { 40, 60, 80, 100 };

    private IList<CurvePointVm> _points = new List<CurvePointVm>();
    private TemperatureUnit _unit = TemperatureUnit.Celsius;
    private Brush _lineBrush = Brushes.White;
    private int _selectedIndex;
    private bool _dragging;
    private int _dragIndex = -1;
    private double _dragOffsetX;
    private double _dragOffsetY;

    public int SelectedIndex => _selectedIndex;

    public event EventHandler? PointsChanged;
    public event EventHandler? DragCompleted;
    public event EventHandler<int>? SelectionChanged;

    public CurveGraph()
    {
        Focusable = false;
    }

    public void SetData(IList<CurvePointVm> points, TemperatureUnit unit, Brush lineBrush)
    {
        _points = points;
        _unit = unit;
        _lineBrush = lineBrush;
        if (_points.Count == 0)
            _selectedIndex = -1;
        else if (_selectedIndex < 0 || _selectedIndex >= _points.Count)
            _selectedIndex = Math.Clamp(_selectedIndex, 0, _points.Count - 1);
        InvalidateVisual();
    }

    public void SetSelectedIndex(int index)
    {
        int clamped = _points.Count == 0 ? -1 : Math.Clamp(index, -1, _points.Count - 1);
        if (_selectedIndex == clamped)
            return;
        _selectedIndex = clamped;
        InvalidateVisual();
        SelectionChanged?.Invoke(this, clamped);
    }

    public void Refresh() => InvalidateVisual();

    private Rect PlotRect()
    {
        double width = ActualWidth;
        double height = ActualHeight;
        return new Rect(LeftGutter, TopMargin, Math.Max(0, width - LeftGutter - RightGutter), Math.Max(0, height - TopMargin - BottomMargin));
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width = ActualWidth;
        double height = ActualHeight;
        if (width < 80 || height < 60)
            return;

        // Transparent hit area so dragging works over the whole graph.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

        Rect plot = PlotRect();
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var gridPen = new Pen(GridBrush, 1.0);

        // Horizontal grid and duty labels.
        foreach (double duty in DutyTicks)
        {
            double y = DutyToY(duty, plot);
            dc.DrawLine(gridPen, new Point(plot.Left, Snap(y)), new Point(plot.Right, Snap(y)));
            FormattedText ft = MakeText(duty.ToString("0", CultureInfo.InvariantCulture), LabelBrush, 9.0, pixelsPerDip);
            dc.DrawText(ft, new Point(plot.Left - 6 - ft.Width, y - ft.Height / 2.0));
        }

        // Vertical grid and temperature labels in the active unit.
        foreach (double tempC in TempTicksC)
        {
            double x = TempToX(tempC, plot);
            dc.DrawLine(gridPen, new Point(Snap(x), plot.Top), new Point(Snap(x), plot.Bottom));
            string label = Math.Round(TemperatureMath.ToDisplay(tempC, _unit), MidpointRounding.AwayFromZero)
                .ToString("0", CultureInfo.InvariantCulture);
            FormattedText ft = MakeText(label, LabelBrush, 9.0, pixelsPerDip);
            double labelX = Math.Clamp(x - ft.Width / 2.0, 2.0, width - ft.Width - 2.0);
            dc.DrawText(ft, new Point(labelX, height - BottomMargin + 4));
        }

        FormattedText unitText = MakeText(TemperatureMath.UnitSuffix(_unit), LabelBrush, 9.0, pixelsPerDip);
        dc.DrawText(unitText, new Point(plot.Right - unitText.Width, 0));

        if (_points.Count == 0)
            return;

        // Curve line.
        var geometry = new StreamGeometry();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            for (int i = 0; i < _points.Count; i++)
            {
                Point p = PointCenter(_points[i], plot);
                if (i == 0)
                    ctx.BeginFigure(p, false, false);
                else
                    ctx.LineTo(p, true, true);
            }
        }

        geometry.Freeze();
        var linePen = new Pen(_lineBrush, 1.5)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        dc.DrawGeometry(null, linePen, geometry);

        // Point markers.
        var markerPen = new Pen(_lineBrush, 1.5);
        for (int i = 0; i < _points.Count; i++)
        {
            Point p = PointCenter(_points[i], plot);
            bool selected = i == _selectedIndex;
            double radius = selected ? 4.2 : 3.4;
            dc.DrawEllipse(selected ? _lineBrush : PointFillBrush, markerPen, p, radius, radius);
        }
    }

    private Point PointCenter(CurvePointVm point, Rect plot) =>
        new(TempToX(point.TempC, plot), DutyToY(point.Duty, plot));

    private static double TempToX(double tempC, Rect plot) =>
        plot.Left + plot.Width * ((tempC - MinTempC) / (MaxTempC - MinTempC));

    private double XToTempDisplay(double x, Rect plot)
    {
        double fraction = Math.Clamp((x - plot.Left) / plot.Width, 0.0, 1.0);
        double tempC = MinTempC + fraction * (MaxTempC - MinTempC);
        return TemperatureMath.ToDisplay(tempC, _unit);
    }

    private static double DutyToY(double duty, Rect plot) =>
        plot.Top + plot.Height * (1.0 - Math.Clamp(duty, 0.0, 100.0) / 100.0);

    private static double YToDuty(double y, Rect plot)
    {
        double fraction = 1.0 - Math.Clamp((y - plot.Top) / plot.Height, 0.0, 1.0);
        return fraction * 100.0;
    }

    private int HitTestPoint(Point position, Rect plot)
    {
        int best = -1;
        double bestDistance = HitRadius;
        for (int i = 0; i < _points.Count; i++)
        {
            Point center = PointCenter(_points[i], plot);
            double dx = position.X - center.X;
            double dy = position.Y - center.Y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance <= bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        return best;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Rect plot = PlotRect();
        if (plot.Width <= 0 || plot.Height <= 0 || _points.Count == 0)
            return;

        Point position = e.GetPosition(this);
        int hit = HitTestPoint(position, plot);
        if (hit < 0)
        {
            SetSelectedIndex(-1);
            return;
        }

        Point center = PointCenter(_points[hit], plot);
        _dragging = true;
        _dragIndex = hit;
        _dragOffsetX = position.X - center.X;
        _dragOffsetY = position.Y - center.Y;
        CaptureMouse();
        SetSelectedIndex(hit);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Rect plot = PlotRect();
        if (plot.Width <= 0 || plot.Height <= 0)
            return;

        Point position = e.GetPosition(this);
        if (_dragging && _dragIndex >= 0 && _dragIndex < _points.Count)
        {
            UpdateDrag(position, plot);
            e.Handled = true;
            return;
        }

        Cursor = HitTestPoint(position, plot) >= 0 ? Cursors.SizeAll : Cursors.Arrow;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging)
            return;

        Rect plot = PlotRect();
        if (plot.Width > 0 && plot.Height > 0)
            UpdateDrag(e.GetPosition(this), plot);

        EndDrag();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_dragging)
            EndDrag();
    }

    private void EndDrag()
    {
        _dragging = false;
        _dragIndex = -1;
        if (IsMouseCaptured)
            ReleaseMouseCapture();
        DragCompleted?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateDrag(Point position, Rect plot)
    {
        if (_dragIndex < 0 || _dragIndex >= _points.Count)
            return;

        CurvePointVm vm = _points[_dragIndex];
        double tempDisplay = XToTempDisplay(position.X - _dragOffsetX, plot);
        double duty = YToDuty(position.Y - _dragOffsetY, plot);

        double minDisplay = Math.Ceiling(TemperatureMath.ToDisplay(MinTempC, _unit));
        double maxDisplay = Math.Floor(TemperatureMath.ToDisplay(MaxTempC, _unit));
        if (_dragIndex > 0)
        {
            double previous = Math.Ceiling(TemperatureMath.ToDisplay(_points[_dragIndex - 1].TempC, _unit));
            minDisplay = Math.Max(minDisplay, previous + 1.0);
        }

        if (_dragIndex < _points.Count - 1)
        {
            double next = Math.Floor(TemperatureMath.ToDisplay(_points[_dragIndex + 1].TempC, _unit));
            maxDisplay = Math.Min(maxDisplay, next - 1.0);
        }

        if (minDisplay > maxDisplay)
            return;

        double snappedTemp = Math.Clamp(Math.Round(tempDisplay, MidpointRounding.AwayFromZero), minDisplay, maxDisplay);
        double snappedDuty = Math.Clamp(Math.Round(duty, MidpointRounding.AwayFromZero), 0.0, 100.0);

        vm.SetFromDisplay(snappedTemp, snappedDuty);
        InvalidateVisual();
        PointsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static double Snap(double value) => Math.Round(value) + 0.5;

    private static FormattedText MakeText(string text, Brush brush, double size, double pixelsPerDip) => new(
        text,
        CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight,
        LabelTypeface,
        size,
        brush,
        pixelsPerDip);

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
