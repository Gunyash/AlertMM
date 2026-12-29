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

    private LinearGradientBrush? _sweep;
    private readonly List<Point> _wave = [];
    private readonly TranslateTransform _pulsePosition = new();

    private void BuildBand()
    {
        _sweep = null;
        _wave.Clear();
        TraceBand.Children.Clear();
        _marks.Clear();
        TraceBand.Opacity = 1;
        double w = TraceBand.ActualWidth, h = TraceBand.ActualHeight;
        if (_closed || _contrast || w < 72 || h < 24) return;
        double mid = h / 2;
        var line = new Polyline { Stroke = _ink, StrokeLineJoin = PenLineJoin.Round, Opacity = .5 };
        if (_theme is DashboardTheme.Classic or DashboardTheme.Winter or DashboardTheme.Horizon)
            TraceBand.Children.Add(line);
        switch (_theme)
        {
            case DashboardTheme.Classic:
                BuildCardiogram(line, w, mid);
                break;
            case DashboardTheme.Spring:
            case DashboardTheme.Summer:
            case DashboardTheme.Autumn:
                BuildSeasonBand(w, mid);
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
                const string code = "0101  <+>  1010  [=]  ";
                int count = Math.Min(136, (int)(w / 12));
                for (int i = 0; i < count; i++)
                {
                    var glyph = new TextBlock { Text = code[i % code.Length].ToString(), FontFamily = new FontFamily("Consolas"),
                        FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = _ink, IsTextScaleFactorEnabled = false };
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

    private void BuildCardiogram(Polyline line, double width, double mid)
    {
        _sweep = new LinearGradientBrush();
        foreach (var (offset, alpha) in new[] { (0d, 120), (.65, 196), (.84, 255), (1d, 120) })
            _sweep.GradientStops.Add(new GradientStop { Offset = offset,
                Color = alpha == 255 ? Tint(0xE6F6FF) : Tint(0x74C3FF, (byte)alpha) });
        line.Stroke = _sweep;
        line.StrokeThickness = 1.8;
        line.Opacity = 1;
        int beats = Math.Clamp((int)Math.Round(width / 156), 1, 12);
        double step = width / beats;
        (double X, double Y)[] beat = [(.13, 0), (.18, -3), (.22, 0), (.31, 0), (.35, 4),
            (.39, -14), (.43, 10), (.47, 0), (.58, 0), (.64, -4), (.69, -5), (.76, 0), (.88, 0), (1, 0)];
        _wave.Add(new Point(0, mid));
        for (int i = 0; i < beats; i++)
            foreach (var (x, y) in beat)
                _wave.Add(new Point((i + x) * step, mid + y));
        foreach (var point in _wave) line.Points.Add(point);
        Disc(TraceBand, 0, 0, 6, new SolidColorBrush(Tint(0xDDF4FF))).RenderTransform = _pulsePosition;
        for (int i = 0; i <= beats * 12; i++)
        {
            double x = i * step / 12;
            TraceBand.Children.Add(new Line { X1 = x, X2 = x, Y1 = mid + 17, Y2 = mid + (i % 3 == 0 ? 12 : 15),
                Stroke = _ink, Opacity = i % 3 == 0 ? .42 : .22 });
        }
    }

    private void DrawBand()
    {
        if (_marks.Count == 0 && _sweep == null) return;
        bool moving = _look.Motion && _systemMotion;
        double t = moving ? _time : 0;
        double pulse = Math.Max(0, 1 - (_time - _pulse) / 1.5);
        TraceBand.Opacity = Math.Min(1, .48 + Power * .52 + .25 * pulse);
        if (_sweep is not null)
        {
            // Follow the line segment by segment, slowing down at the narrow peaks.
            double position = ((t / 5 + .34) % 1) * (_wave.Count - 1);
            int index = (int)position;
            var a = _wave[index];
            var b = _wave[index + 1];
            _pulsePosition.X = a.X + (b.X - a.X) * (position - index);
            _pulsePosition.Y = a.Y + (b.Y - a.Y) * (position - index);
            double x = _pulsePosition.X / TraceBand.ActualWidth;
            _sweep.StartPoint = new Point(x - .336, 0);
            _sweep.EndPoint = new Point(x + .064, 0);
            return;
        }
        if (_theme == DashboardTheme.Ascii) TraceBand.Opacity = Math.Min(1, .82 + .18 * Power + .15 * pulse);
        double scan = (t / 6 + .5) % 1.4 - .2;
        for (int i = 0; i < _marks.Count; i++)
        {
            double x = i / (double)_marks.Count;
            _marks[i].Opacity = _theme switch
            {
                DashboardTheme.Winter => Appearance.LampBrightness(t, i, _marks.Count),
                DashboardTheme.Horizon => .7 + .3 * Math.Sin(t * 1.3 + i * 4),
                DashboardTheme.Spring or DashboardTheme.Autumn => .88 + .12 * Math.Sin(t * 1.5 + i * 2),
                DashboardTheme.Summer => .65 + .35 * Math.Sin(t * 1.7 + i * 3.7),
                DashboardTheme.Ascii => .62 + .38 * Math.Max(0, 1 - Math.Abs(x - scan) * 6),
                _ => .32 + .68 * Math.Max(0, 1 - Math.Abs(x - scan) * 6)
            };
        }
    }
}
