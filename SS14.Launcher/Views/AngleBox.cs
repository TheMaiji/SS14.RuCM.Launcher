using System;
using Avalonia;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Visuals.Platform;

namespace SS14.Launcher.Views;

public class AngleBox : Shape
{
    public static readonly StyledProperty<double> CornerSizeProperty
        = AvaloniaProperty.Register<AngleBox, double>("CornerSize");

    public static readonly StyledProperty<AngleBoxSideStyle> SideStyleProperty
        = AvaloniaProperty.Register<AngleBox, AngleBoxSideStyle>("SideStyle");

    static AngleBox()
    {
        AffectsMeasure<AngleBox>(CornerSizeProperty, SideStyleProperty);
        AffectsGeometry<AngleBox>(BoundsProperty, CornerSizeProperty, SideStyleProperty);
    }

    public double CornerSize
    {
        get => GetValue(CornerSizeProperty);
        set => SetValue(CornerSizeProperty, value);
    }

    public AngleBoxSideStyle SideStyle
    {
        get => GetValue(SideStyleProperty);
        set => SetValue(SideStyleProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var style = SideStyle;
        var c = CornerSize;

        var size = new Size();
        if ((style & AngleBoxSideStyle.OpenRight) == 0)
            size += new Size(c, c);

        if ((style & AngleBoxSideStyle.OpenLeft) == 0)
            size += new Size(c, c);

        return size;
    }

    protected override Geometry CreateDefiningGeometry()
    {
        // SIGNAL: plain rounded corners instead of cut ones. An "open" side keeps square corners
        // so that buttons placed side by side still read as one segmented group.
        var style = SideStyle;
        var b = Bounds;
        var r = Math.Max(0, Math.Min(CornerSize, Math.Min(b.Width, b.Height) / 2));
        var left = (style & AngleBoxSideStyle.OpenLeft) == 0 ? r : 0;
        var right = (style & AngleBoxSideStyle.OpenRight) == 0 ? r : 0;

        var geometry = new PathGeometry();
        var context = new PathGeometryContext(geometry);

        context.BeginFigure(new(left, 0), isFilled: true);
        context.LineTo(new(b.Width - right, 0));
        if (right > 0)
            context.ArcTo(new(b.Width, right), new Size(right, right), 0, false, SweepDirection.Clockwise);
        context.LineTo(new(b.Width, b.Height - right));
        if (right > 0)
            context.ArcTo(new(b.Width - right, b.Height), new Size(right, right), 0, false, SweepDirection.Clockwise);
        context.LineTo(new(left, b.Height));
        if (left > 0)
            context.ArcTo(new(0, b.Height - left), new Size(left, left), 0, false, SweepDirection.Clockwise);
        context.LineTo(new(0, left));
        if (left > 0)
            context.ArcTo(new(left, 0), new Size(left, left), 0, false, SweepDirection.Clockwise);

        context.EndFigure(isClosed: true);

        return geometry;
    }
}

[Flags]
public enum AngleBoxSideStyle
{
    Full = 0,
    OpenLeft = 1 << 0,
    OpenRight = 1 << 1,
    OpenBoth = OpenLeft | OpenRight
}
