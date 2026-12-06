using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Sunrise.Views;

/// <summary>
/// Launcher illustration: a minimal sunrise over three layers of green mountains. Drawn in a fixed 1600x420 space
/// and scaled to fill, so it stays crisp at any size. Intentionally simple: sky, sun, mountains, fade.
/// The logo is this scene zoomed in on the sun: the same path data lives in App.xaml (LogoImage) and
/// installer/make-art.mjs (app icon, installer art), so change all three together.
/// </summary>
internal sealed class SunriseArt : Viewbox
{
    const double W = 1600, H = 420, SunX = 980, SunY = 300;

    public SunriseArt()
    {
        Stretch = Stretch.UniformToFill;
        var c = new Canvas { Width = W, Height = H, ClipToBounds = true };
        Child = c;

        // sky
        Add(c, new Rectangle { Width = W, Height = H, Fill = Vertical(
            (0.00, "#141B33"), (0.45, "#3A3160"), (0.72, "#C0606A"), (0.90, "#F59A63")) });

        // sun: soft glow + disc
        Add(c, new Ellipse { Width = 640, Height = 640, Fill = Radial(("#66FFD59A", 0), ("#22FFB070", 0.45), ("#00FF9060", 1)) },
            SunX - 320, SunY - 320);
        Add(c, new Ellipse { Width = 150, Height = 150, Fill = Radial(("#FFFFF6DC", 0), ("#FFFFD88A", 0.6), ("#FFFFB45A", 1)) },
            SunX - 75, SunY - 75);

        // far range
        Add(c, new Path { Fill = Vertical((0, "#4E8C7C"), (1, "#3A7063")), Data = Geometry.Parse(
            "M0,292 C160,250 260,236 380,256 C480,272 560,214 680,210 C800,206 860,262 980,262 " +
            "C1100,262 1180,212 1300,214 C1420,216 1500,254 1600,246 L1600,420 L0,420 Z") });

        // mid range
        Add(c, new Path { Fill = Vertical((0, "#259C6B"), (1, "#18684A")), Data = Geometry.Parse(
            "M0,330 C120,300 220,284 340,300 C460,316 540,270 660,272 C800,274 880,318 1010,314 " +
            "C1140,310 1220,276 1350,282 C1460,288 1540,308 1600,304 L1600,420 L0,420 Z") });

        // near range
        Add(c, new Path { Fill = Vertical((0, "#146246"), (1, "#0E4130")), Data = Geometry.Parse(
            "M0,366 C160,342 300,334 440,350 C580,366 700,338 840,340 C980,342 1080,364 1220,358 " +
            "C1360,352 1480,340 1600,348 L1600,420 L0,420 Z") });

        // fade into the app background
        Add(c, new Rectangle { Width = W, Height = 110, Fill = Vertical((0, "#000D1117"), (1, "#FF0D1117")) }, 0, 310);
    }

    static void Add(Canvas c, UIElement e, double x = 0, double y = 0)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        c.Children.Add(e);
    }

    static LinearGradientBrush Vertical(params (double offset, string color)[] stops)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
        foreach (var (o, col) in stops) b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(col), o));
        b.Freeze();
        return b;
    }

    static RadialGradientBrush Radial(params (string color, double offset)[] stops)
    {
        var b = new RadialGradientBrush();
        foreach (var (col, o) in stops) b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(col), o));
        b.Freeze();
        return b;
    }
}
