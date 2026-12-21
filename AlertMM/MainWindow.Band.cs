using AlertMM.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace AlertMM;

public sealed partial class MainWindow
{
    private readonly List<FrameworkElement> _marks = [];

    private void BuildBand()
    {
        TraceBand.Children.Clear();
        _marks.Clear();
        TraceBand.Opacity = 1;
        double w = TraceBand.ActualWidth, h = TraceBand.ActualHeight;
        if (_closed || _contrast || w < 72 || h < 24) return;
        double mid = h / 2;
        var line = new Polyline { Stroke = _ink, StrokeLineJoin = PenLineJoin.Round, Opacity = .5 };
        if (_look.Theme is not (DashboardTheme.Radar or DashboardTheme.Ascii)) TraceBand.Children.Add(line);
        switch (_look.Theme)
        {
            case DashboardTheme.Classic:
                foreach (var (x, y) in new[] { (0, mid), (w/2-24, mid), (w/2-16, mid-4), (w/2-9, mid+3),
                    (w/2, mid-10), (w/2+7, mid+8), (w/2+14, mid-3), (w/2+23, mid), (w, mid) })
                    line.Points.Add(new Point(x, y));
                break;
            case DashboardTheme.Winter:
                int spans = Math.Clamp((int)Math.Round(w / 230), 1, 5);
                double Wire(double t) => 5 + (h - 23) * Math.Abs(Math.Sin(t * spans * Math.PI));
                for (int i = 0; i <= 120; i++) line.Points.Add(new Point(i * w / 120, Wire(i / 120d)));
                int[] colors = [0xFFCD76, 0xFF8798, 0x83DEFF, 0x89F2CF, 0xD4A4FF];
                int bulbs = Math.Clamp((int)(w / 34), 2, 42);
                for (int i = 0; i < bulbs; i++)
                {
                    double t = (i + .5) / bulbs, x = w * t, y = Wire(t);
                    int color = colors[i % colors.Length];
                    TraceBand.Children.Add(new Line { X1 = x, X2 = x, Y1 = y, Y2 = y + 5, Stroke = _ink, StrokeThickness = 2 });
                    var lamp = new Canvas();
                    TraceBand.Children.Add(lamp);
                    Disc(lamp, x, y + 8, 27, Halo(color));
                    Disc(lamp, x, y + 8, 7, new SolidColorBrush(Tint(color))).Height = 9;
                    Disc(lamp, x - 1, y + 7, 2, new SolidColorBrush(Tint(0xFFFFFF)));
                    _marks.Add(lamp);
                }
                break;
            case DashboardTheme.Radar:
                int ticks = Math.Min(160, (int)(w / 9));
                for (int i = 0; i <= ticks; i++)
                {
                    double x = i * w / ticks, length = i % 10 == 0 ? 10 : i % 5 == 0 ? 6 : 3;
                    var tick = new Line { X1 = x, X2 = x, Y1 = mid - length, Y2 = mid + length, Stroke = _ink, StrokeThickness = 2 };
                    TraceBand.Children.Add(tick);
                    _marks.Add(tick);
                }
                break;
            case DashboardTheme.Ascii:
                const string code = "01  /<>/  10  [+]  11  ::  01  <=>  ";
                int count = Math.Min(120, (int)(w / 13));
                for (int i = 0; i < count; i++)
                {
                    var glyph = new TextBlock { Text = code[i % code.Length].ToString(), FontFamily = new FontFamily("Consolas"),
                        FontSize = 15, Foreground = _ink, IsTextScaleFactorEnabled = false };
                    AutomationProperties.SetAccessibilityView(glyph, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                    Canvas.SetLeft(glyph, (i + .5) * w / count - 4);
                    Canvas.SetTop(glyph, mid - 10);
                    TraceBand.Children.Add(glyph);
                    _marks.Add(glyph);
                }
                break;
            case DashboardTheme.Horizon:
                line.Opacity = .24;
                int stars = Math.Clamp((int)(w / 55), 3, 24);
                for (int i = 0; i < stars; i++)
                {
                    double x = (i + .5) * w / stars, y = mid + Math.Sin(2.4 * i) * 10;
                    line.Points.Add(new Point(x, y));
                    if (i % 3 == 1) Disc(TraceBand, x, y, 23, Halo(0x9079FF));
                    _marks.Add(Disc(TraceBand, x, y, i % 3 == 1 ? 5 : 3, _ink));
                }
                break;
        }
        DrawBand();
    }

    private void DrawBand()
    {
        if (_marks.Count == 0) return;
        bool moving = _look.Motion && _systemMotion;
        double t = moving ? _time : 0;
        double pulse = Math.Max(0, 1 - (_time - _pulse) / 1.5);
        TraceBand.Opacity = Math.Min(1, .48 + Power * .52 + .25 * pulse);
        for (int i = 0; i < _marks.Count; i++)
        {
            double x = i / (double)_marks.Count;
            _marks[i].Opacity = _look.Theme switch
            {
                DashboardTheme.Winter => Appearance.LampBrightness(t, i, _marks.Count),
                DashboardTheme.Horizon => .7 + .3 * Math.Sin(t * 1.3 + i * 4),
                _ => .32 + .68 * Math.Max(0, 1 - Math.Abs(x - ((t / 6 + .5) % 1.4 - .2)) * 6)
            };
        }
    }
}
