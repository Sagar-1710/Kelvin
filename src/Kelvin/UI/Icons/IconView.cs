using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Kelvin.UI.Icons;

/// <summary>
/// Draws one of the hand-authored 20x20 SVG line icons with a 1.5 px stroke.
/// The SVG files are embedded resources under UI/Icons/svg.
/// </summary>
public sealed class IconView : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(string), typeof(IconView),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(IconView),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Dictionary<string, Geometry> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CacheGate = new();
    private static readonly Regex PathRegex = new("<path[^>]*\\bd=\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public string Kind
    {
        get => (string)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public IconView()
    {
        Width = 20;
        Height = 20;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        Geometry? geometry = GetGeometry(Kind);
        if (geometry is null || ActualWidth <= 0 || ActualHeight <= 0)
            return;

        double scale = Math.Min(ActualWidth, ActualHeight) / 20.0;
        var pen = new Pen(Foreground ?? Brushes.White, 1.5)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };

        drawingContext.PushTransform(new TranslateTransform((ActualWidth - 20.0 * scale) / 2.0, (ActualHeight - 20.0 * scale) / 2.0));
        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        drawingContext.DrawGeometry(null, pen, geometry);
        drawingContext.Pop();
        drawingContext.Pop();
    }

    private static Geometry? GetGeometry(string kind)
    {
        if (string.IsNullOrWhiteSpace(kind))
            return null;

        lock (CacheGate)
        {
            if (Cache.TryGetValue(kind, out Geometry? cached))
                return cached;

            Geometry? geometry = LoadGeometry(kind);
            if (geometry is not null)
            {
                geometry.Freeze();
                Cache[kind] = geometry;
            }

            return geometry;
        }
    }

    private static Geometry? LoadGeometry(string kind)
    {
        try
        {
            Assembly assembly = typeof(IconView).Assembly;
            string resourceName = "Kelvin.Icons." + kind.ToLowerInvariant() + ".svg";
            using Stream? stream = assembly.GetManifestResourceStream(resourceName);
            if (stream is null)
                return null;

            using var reader = new StreamReader(stream);
            string svg = reader.ReadToEnd();
            MatchCollection matches = PathRegex.Matches(svg);
            if (matches.Count == 0)
                return null;

            var group = new GeometryGroup { FillRule = FillRule.Nonzero };
            foreach (Match match in matches)
                group.Children.Add(Geometry.Parse(match.Groups[1].Value));

            return group.Children.Count == 1 ? group.Children[0] : group;
        }
        catch
        {
            return null;
        }
    }
}
