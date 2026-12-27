using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Programın logosu olan altıgen. Resim dosyası kullanmaz, her boyutta net çizilir.</summary>
internal static class AssistantFigure
{
    private static readonly Color Glass = Color.FromArgb(255, 0xFF, 0xFD, 0xF5);

    /// <summary>Logo: içinden tarama çizgisi geçen altıgen; çizgi aynı zamanda onay işaretidir. Kurulum.xaml ve ekspertiz.ico ile aynı çizimdir.</summary>
    public static FrameworkElement Logo(double size)
    {
        double line = size <= 40 ? 9 : 5.5;
        var art = Hexagon("M106,44 L106,86.5 L60,113 L14,86.5 L14,33.5 L60,7 L87.5,22.8", line);
        art.Children.Add(Sharp(Draw("M36,58 L54,76 L108,22", null, Theme.Ink, line)));
        return Frame(art, size);
    }

    private static Canvas Hexagon(string outline, double thickness) =>
        new() { Width = 120, Height = 120, Children = { Sharp(Draw(outline, Glass, Theme.Accent, thickness)) } };

    private static Path Sharp(Path path)
    {
        path.StrokeStartLineCap = path.StrokeEndLineCap = PenLineCap.Flat;
        path.StrokeLineJoin = PenLineJoin.Miter;
        return path;
    }

    private static Viewbox Frame(Canvas art, double size)
    {
        var view = new Viewbox { Width = size, Height = size, Child = art };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(view, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return view;
    }

    public static Path Draw(string data, Color? fill, Color? stroke = null, double thickness = 0)
    {
        var path = new Path
        {
            Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data),
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
        };
        if (fill is { } f) path.Fill = Theme.Brush(f);
        if (stroke is { } s) { path.Stroke = Theme.Brush(s); path.StrokeThickness = thickness; }
        return path;
    }
}
