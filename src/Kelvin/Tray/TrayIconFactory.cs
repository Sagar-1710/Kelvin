using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using Imaging = System.Drawing.Imaging;

namespace Kelvin.Tray;

/// <summary>
/// Draws the four-blade fan icon for the tray at runtime. Same geometry as
/// UI/Icons/svg/fan.svg, in the off-white text color.
/// </summary>
internal static class TrayIconFactory
{
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Drawing.Icon CreateIcon(int size = 32)
    {
        using var bitmap = new Drawing.Bitmap(size, size, Imaging.PixelFormat.Format32bppArgb);
        using (Drawing.Graphics g = Drawing.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);

            float s = size / 20f;
            Drawing.PointF P(float x, float y) => new(x * s, y * s);

            using var pen = new Drawing.Pen(Drawing.Color.FromArgb(0xE8, 0xE4, 0xDD), 1.5f * s)
            {
                StartCap = Drawing2D.LineCap.Round,
                EndCap = Drawing2D.LineCap.Round,
                LineJoin = Drawing2D.LineJoin.Round
            };

            using var path = new Drawing2D.GraphicsPath();

            // Top blade.
            path.StartFigure();
            path.AddBezier(P(10, 10), P(12.5f, 7.5f), P(12.5f, 4f), P(11f, 3f));
            path.AddBezier(P(11f, 3f), P(8f, 4.5f), P(8f, 7.5f), P(10, 10));
            path.CloseFigure();

            // Right blade.
            path.StartFigure();
            path.AddBezier(P(10, 10), P(12.5f, 12.5f), P(15.5f, 12.5f), P(17f, 11f));
            path.AddBezier(P(17f, 11f), P(15.5f, 8f), P(12.5f, 8f), P(10, 10));
            path.CloseFigure();

            // Bottom blade.
            path.StartFigure();
            path.AddBezier(P(10, 10), P(7.5f, 12.5f), P(7.5f, 16f), P(9f, 17f));
            path.AddBezier(P(9f, 17f), P(12f, 15.5f), P(12f, 12.5f), P(10, 10));
            path.CloseFigure();

            // Left blade.
            path.StartFigure();
            path.AddBezier(P(10, 10), P(7.5f, 7.5f), P(4.5f, 7.5f), P(3f, 9f));
            path.AddBezier(P(3f, 9f), P(4.5f, 12f), P(7.5f, 12f), P(10, 10));
            path.CloseFigure();

            // Hub.
            path.StartFigure();
            path.AddEllipse(new Drawing.RectangleF(8.9f * s, 8.9f * s, 2.2f * s, 2.2f * s));

            g.DrawPath(pen, path);
        }

        IntPtr handle = bitmap.GetHicon();
        try
        {
            using Drawing.Icon temporary = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)temporary.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }
}
