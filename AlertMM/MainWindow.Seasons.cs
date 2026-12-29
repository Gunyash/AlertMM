using AlertMM.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace AlertMM;

public sealed partial class MainWindow
{
    private static readonly Point[] Petal =
    [
        new(0, 7), new(-3, 2), new(-4, -3), new(-2, -6), new(0, -5), new(2, -6), new(4, -3), new(3, 2)
    ];

    private static readonly Point[] Maple =
    [
        new(0, -10), new(2, -6), new(5, -7), new(4, -1), new(8, -4), new(8, -1), new(11, -1),
        new(6, 4), new(7, 6), new(1, 5), new(0, 10), new(-1, 5), new(-7, 6), new(-6, 4),
        new(-11, -1), new(-8, -1), new(-8, -4), new(-4, -1), new(-5, -7), new(-2, -6)
    ];

    private static Polygon Leaf(Point[] outline, int color)
    {
        var shape = new Polygon { Fill = new SolidColorBrush(Tint(color)) };
        foreach (var point in outline) shape.Points.Add(point);
        return shape;
    }

    private static Canvas Firefly()
    {
        var light = new Canvas();
        Disc(light, 0, 0, 22, Halo(0xF6DE53));
        Disc(light, 0, 0, 4, new SolidColorBrush(Tint(0xFFFAB4)));
        return light;
    }

    private void BuildSeasonBand(double width, double mid)
    {
        bool summer = _theme == DashboardTheme.Summer;
        bool spring = _theme == DashboardTheme.Spring;
        var branch = new Polyline { Stroke = new SolidColorBrush(Tint(summer ? 0x6DC9A5 : 0xE4AC83, 165)),
            StrokeThickness = 1.5 };
        TraceBand.Children.Add(branch);
        int count = Math.Clamp((int)(width / 44), 2, 36);
        double Height(double x) => mid + 5 * Math.Sin(x * Math.PI * 2 / 3);
        for (int i = 0; i <= count * 10; i++)
            branch.Points.Add(new Point(width * i / (count * 10), Height(i / 10d)));
        int[] colors = spring ? [0xFFE3E9, 0xFC9EBB, 0xFFC9D9] : [0xF6BA58, 0xEC7243, 0xF89A47];
        for (int i = 0; i < count; i++)
        {
            double x = (i + .5) * width / count, y = Height(i + .5);
            double side = i % 2 == 0 ? 1 : -1;
            var sprig = new Canvas();
            Canvas.SetLeft(sprig, x);
            Canvas.SetTop(sprig, y);
            TraceBand.Children.Add(sprig);
            var leaf = new Ellipse { Fill = new SolidColorBrush(Tint(summer ? 0x7BE1AE : spring ? 0xA3CD9E : 0xC88847)),
                Width = 14, Height = 5, RenderTransform = new RotateTransform { Angle = side * 32 } };
            sprig.Children.Add(leaf);
            var bud = summer ? Firefly() : new Canvas();
            if (spring)
            {
                for (int j = 0; j < 5; j++)
                {
                    var petal = Leaf(Petal, colors[i % colors.Length]);
                    petal.RenderTransform = new CompositeTransform { CenterY = 6, TranslateY = -6,
                        Rotation = 72 * j + i * 15, ScaleX = .8, ScaleY = .8 };
                    bud.Children.Add(petal);
                }
                Disc(bud, 0, 0, 5, new SolidColorBrush(Tint(0xFFB34F)));
            }
            else if (!summer)
            {
                var maple = Leaf(Maple, colors[i % colors.Length]);
                maple.RenderTransform = new RotateTransform { Angle = side * 38 };
                bud.Children.Add(maple);
            }
            Canvas.SetTop(bud, -side * 4);
            sprig.Children.Add(bud);
            _marks.Add(bud);
        }
    }

    private void BuildSeason(double w, double h, Random random)
    {
        bool spring = _theme == DashboardTheme.Spring;
        bool summer = _theme == DashboardTheme.Summer;
        int[] colors = spring ? [0xF996B3, 0xFFD1D9, 0xFDD2E9] : [0xFFAD48, 0xFD7345, 0xE05E38];
        var dusk = new LinearGradientBrush { EndPoint = new Point(0, 1) };
        dusk.GradientStops.Add(new GradientStop { Color = Tint(0, 0) });
        dusk.GradientStops.Add(new GradientStop { Color = Tint(spring ? 0xB04E79 : summer ? 0x12866B : 0xCE632D), Offset = .84 });
        dusk.GradientStops.Add(new GradientStop { Color = Tint(spring ? 0x422440 : summer ? 0x104A47 : 0x51302C), Offset = 1 });
        Sky.Background = dusk;
        for (int layer = 0; layer < 3; layer++)
        {
            var ridge = new Polygon { Fill = new SolidColorBrush(Tint(spring ? 0x32142F : summer ? 0x051F24 : 0x2D1617, 133)) };
            ridge.Points.Add(new Point(0, h));
            for (int i = 0; i <= 100; i++)
            {
                double y = .78 + .065 * layer + .053 * Math.Sin(i * .064 + layer * 2) + .013 * Math.Cos(i * .16);
                ridge.Points.Add(new Point(w * i / 100, h * y));
            }
            ridge.Points.Add(new Point(w, h));
            Sky.Children.Add(ridge);
        }

        int count = (int)Math.Clamp(w * h / 11000, 36, 145);
        for (int i = 0; i < count; i++)
        {
            double z = random.NextDouble(), size = .42 + z * .7;
            FrameworkElement node = summer ? Firefly() : Leaf(spring ? Petal : Maple, colors[i % colors.Length]);
            node.RenderTransform = new CompositeTransform { ScaleX = size, ScaleY = size };
            Sky.Children.Add(node);
            _stars.Add((node, random.NextDouble() * w, random.NextDouble() * h, z));
        }
    }

    private void Drift(FrameworkElement node, CompositeTransform move, double x, double y, double z, double h)
    {
        double phase = _time * (.6 + z * .5) + x;
        move.TranslateX = x + 26 * Math.Sin(phase);
        if (_theme == DashboardTheme.Summer)
        {
            move.TranslateY = y + 18 * Math.Cos(phase * .8);
            node.Opacity = .5 + .4 * Math.Sin(phase * 2);
        }
        else
        {
            move.TranslateY = (y + _time * (12 + z * 24)) % (h + 32) - 16;
            move.Rotation = x + _time * 25 + 40 * Math.Sin(phase);
            node.Opacity = .32 + .48 * z;
        }
    }
}
