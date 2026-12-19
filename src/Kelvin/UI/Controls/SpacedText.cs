using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Kelvin.UI.Controls;

/// <summary>
/// Small-caps label renderer with wide letter spacing. WPF TextBlock has no
/// character-spacing property, so each character is drawn in turn.
/// </summary>
public sealed class SpacedText : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(SpacedText),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LetterSpacingProperty = DependencyProperty.Register(
        nameof(LetterSpacing), typeof(double), typeof(SpacedText),
        new FrameworkPropertyMetadata(1.6, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(
        typeof(SpacedText),
        new FrameworkPropertyMetadata(new FontFamily("Segoe UI Variable Text"), FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(
        typeof(SpacedText),
        new FrameworkPropertyMetadata(10.0, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(
        typeof(SpacedText),
        new FrameworkPropertyMetadata(FontWeights.SemiBold, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(SpacedText),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public double LetterSpacing
    {
        get => (double)GetValue(LetterSpacingProperty);
        set => SetValue(LetterSpacingProperty, value);
    }

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontWeight FontWeight
    {
        get => (FontWeight)GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public SpacedText()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    private double PixelsPerDip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    private FormattedText MakeText(string text) => new(
        text,
        CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight,
        new Typeface(FontFamily, FontStyles.Normal, FontWeight, FontStretches.Normal),
        FontSize,
        Foreground ?? Brushes.White,
        PixelsPerDip);

    protected override Size MeasureOverride(Size availableSize)
    {
        string text = (Text ?? string.Empty).ToUpperInvariant();
        if (text.Length == 0)
            return new Size(0, FontSize * 1.4);

        double x = 0;
        double height = 0;
        foreach (char c in text)
        {
            if (c == ' ')
            {
                x += FontSize * 0.34 + LetterSpacing;
                continue;
            }

            FormattedText ft = MakeText(c.ToString());
            x += ft.WidthIncludingTrailingWhitespace + LetterSpacing;
            height = Math.Max(height, ft.Height);
        }

        if (x > 0)
            x -= LetterSpacing;

        return new Size(Math.Ceiling(Math.Max(0, x)), Math.Ceiling(height));
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        string text = (Text ?? string.Empty).ToUpperInvariant();
        if (text.Length == 0)
            return;

        double x = 0;
        foreach (char c in text)
        {
            if (c == ' ')
            {
                x += FontSize * 0.34 + LetterSpacing;
                continue;
            }

            FormattedText ft = MakeText(c.ToString());
            drawingContext.DrawText(ft, new Point(x, 0));
            x += ft.WidthIncludingTrailingWhitespace + LetterSpacing;
        }
    }
}
