using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Kelvin.Data;

namespace Kelvin.UI.Controls;

public readonly record struct TempPoint(double CpuC, double GpuC);

/// <summary>
/// Two-minute temperature history. Fixed 120 samples, 1.5 px lines,
/// off-white for CPU and warm grey for GPU. Flat, no fill or glow.
/// </summary>
public sealed class TemperatureGraph : FrameworkElement
{
    public const int MaxSamples = 120;
    private const double MinTempC = 20.0;
    private const double MaxTempC = 100.0;
    private const double LeftGutter = 30.0;
    private const double RightGutter = 8.0;
    private const double TopMargin = 8.0;
    private const double BottomMargin = 6.0;

    private static readonly Brush CpuBrush = Frozen(Color.FromRgb(0xE8, 0xE4, 0xDD));
    private static readonly Brush GpuBrush = Frozen(Color.FromRgb(0x8C, 0x87, 0x7F));
    private static readonly Brush GridBrush = Frozen(Color.FromRgb(0x2A, 0x2A, 0x2A));
    private static readonly Brush LabelBrush = Frozen(Color.FromRgb(0x8C, 0x87, 0x7F));
    private static readonly Typeface LabelTypeface = new(new FontFamily("Segoe UI Variable Text"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly double[] GridTicksC = { 40, 60, 80, 100 };

    private IReadOnlyList<TempPoint> _samples = Array.Empty<TempPoint>();
    private TemperatureUnit _unit = TemperatureUnit.Celsius;

    public void SetSamples(IReadOnlyList<TempPoint> samples)
    {
        _samples = samples;
        InvalidateVisual();
    }

    public void SetUnit(TemperatureUnit unit)
    {
        if (_unit == unit)
            return;
        _unit = unit;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width = ActualWidth;
        double height = ActualHeight;
        if (width < 60 || height < 36)
            return;

        var plot = new Rect(LeftGutter, TopMargin, width - LeftGutter - RightGutter, height - TopMargin - BottomMargin);
        if (plot.Width <= 0 || plot.Height <= 0)
            return;

        var gridPen = new Pen(GridBrush, 1.0);
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Horizontal grid lines and labels, one per 20 C from 40 C to 100 C.
        foreach (double tickC in GridTicksC)
        {
            double y = TempToY(tickC, plot);
            dc.DrawLine(gridPen, new Point(plot.Left, Snap(y)), new Point(plot.Right, Snap(y)));

            string label = Math.Round(TemperatureMath.ToDisplay(tickC, _unit), MidpointRounding.AwayFromZero)
                .ToString("0", CultureInfo.InvariantCulture);
            FormattedText ft = MakeText(label, LabelBrush, 9.0, pixelsPerDip);
            dc.DrawText(ft, new Point(plot.Left - 6 - ft.Width, y - ft.Height / 2.0));
        }

        dc.PushClip(new RectangleGeometry(plot));
        var cpuPen = new Pen(CpuBrush, 1.5) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var gpuPen = new Pen(GpuBrush, 1.5) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

        DrawSeries(dc, _samples, plot, true, gpuPen);
        DrawSeries(dc, _samples, plot, false, cpuPen);
        dc.Pop();
    }

    private void DrawSeries(DrawingContext dc, IReadOnlyList<TempPoint> samples, Rect plot, bool gpu, Pen pen)
    {
        int count = samples.Count;
        if (count == 0)
            return;
        if (count > MaxSamples)
            count = MaxSamples;

        var geometry = new StreamGeometry();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            bool open = false;
            for (int i = 0; i < count; i++)
            {
                TempPoint sample = samples[samples.Count - count + i];
                double temp = gpu ? sample.GpuC : sample.CpuC;
                if (!double.IsFinite(temp))
                {
                    open = false;
                    continue;
                }

                double slot = (MaxSamples - count) + i;
                double x = plot.Left + plot.Width * (slot / (MaxSamples - 1.0));
                double y = TempToY(Math.Clamp(temp, MinTempC, MaxTempC), plot);
                if (!open)
                {
                    ctx.BeginFigure(new Point(x, y), false, false);
                    open = true;
                }
                else
                {
                    ctx.LineTo(new Point(x, y), true, true);
                }
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static double TempToY(double tempC, Rect plot)
    {
        double fraction = (tempC - MinTempC) / (MaxTempC - MinTempC);
        return plot.Bottom - fraction * plot.Height;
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
