using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace AlertMM;

public sealed partial class MainWindow
{
    private static Ellipse Disc(Canvas canvas, double x, double y, double diameter, Brush fill)
    {
        var disc = new Ellipse { Width = diameter, Height = diameter, Fill = fill };
        Canvas.SetLeft(disc, x - diameter / 2);
        Canvas.SetTop(disc, y - diameter / 2);
        canvas.Children.Add(disc);
        return disc;
    }

    private static RadialGradientBrush Halo(int color) => new()
    {
        Center = new Point(.5, .5), GradientOrigin = new Point(.5, .5),
        RadiusX = .5, RadiusY = .5,
        GradientStops =
        {
            new GradientStop { Color = Tint(color, 225) },
            new GradientStop { Offset = .4, Color = Tint(color, 90) },
            new GradientStop { Offset = 1, Color = Tint(color, 0) }
        }
    };

    private void BuildHorizon(double w, double h, Random random)
    {
        var sky = new LinearGradientBrush { EndPoint = new Point(0, 1) };
        foreach (var (offset, color) in new[] { (0, 0x0A0A20), (.36, 0x1B1949), (.56, 0x54358E),
            (.72, 0xDA4C89), (.81, 0xFF9261), (.89, 0x633E77), (1, 0x231C47) })
            sky.GradientStops.Add(new GradientStop { Color = Tint(color), Offset = offset });
        Sky.Background = sky;
        for (int i = 0; i < Math.Min(320, w * h / 4800); i++)
        {
            double x = random.NextDouble() * w, y = random.NextDouble() * h * .63;
            Disc(Sky, x, y, i % 11 == 0 ? 3 : 1.6, _ink).Opacity = .3 + random.NextDouble() * .65;
        }

        double size = Math.Min(w, h);
        Disc(Sky, w * .74, h * .8, size * .67, Halo(0xFFAB55));
        var sun = new LinearGradientBrush { EndPoint = new Point(0, 1) };
        sun.GradientStops.Add(new GradientStop { Color = Tint(0xFFCD7B) });
        sun.GradientStops.Add(new GradientStop { Offset = 1, Color = Tint(0xFC7544) });
        Disc(Sky, w * .74, h * .81, size * .19, sun);

        // Stepped silhouettes keep the sunset visible through the message panels.
        foreach (var (level, color) in new[] { (.85, 0x724073), (.89, 0x392657), (.94, 0x14142D) })
        {
            var city = new Polygon { Fill = new SolidColorBrush(Tint(color)) };
            var windows = new GeometryGroup();
            city.Points.Add(new Point(0, h));
            for (double x = 0; x < w;)
            {
                double distance = Math.Min(1, Math.Abs(x / w - .74) * 4);
                double roof = Math.Round((level - (.025 + .09 * distance) * random.NextDouble()) * h);
                city.Points.Add(new Point(x, roof));
                int width = random.Next(14, 44);
                if (width >= 28 && random.Next(3) == 0)
                {
                    city.Points.Add(new Point(x + 7, roof));
                    city.Points.Add(new Point(x + 7, roof - 7));
                    city.Points.Add(new Point(x + 18, roof - 7));
                    city.Points.Add(new Point(x + 18, roof));
                }
                for (int j = 0; j < width / 10; j++)
                {
                    double y = roof + 6 + 7 * random.Next(6);
                    windows.Children.Add(new RectangleGeometry { Rect = new Rect(x + 5 + j * 8, y, 4, 2) });
                }
                x += width;
                city.Points.Add(new Point(x, roof));
            }
            city.Points.Add(new Point(w + 44, h));
            Sky.Children.Add(city);
            Sky.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = windows, Fill = new SolidColorBrush(Tint(0xFFCC9C, 165))
            });
        }
    }
}
