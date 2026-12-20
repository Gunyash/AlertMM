using Microsoft.UI.Xaml.Automation;
using AlertMM.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace AlertMM;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _frames = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly UISettings _ui = new();
    private readonly AccessibilitySettings _access = new();
    private readonly SolidColorBrush _ink = new();
    private Appearance _look;
    private double _time, _pulse = -2;
    private readonly List<(FrameworkElement Node, double X, double Y, double Depth)> _stars = [];
    private Ellipse? _echo;

    private void InitializeAppearance()
    {
        try
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            values.TryGetValue("DashboardTheme", out var theme);
            values.TryGetValue("DashboardMotion", out var motion);
            values.TryGetValue("DashboardStrength", out var strength);
            _look = Appearance.Restore(theme, motion, strength);
        }
        catch (Exception e)
        {
            _look = Appearance.Restore(null, null, null);
            LogFailure("appearance.load", e);
        }
        ThemeChoice.SelectedIndex = (int)_look.Theme;
        Strength.Value = _look.Strength;
        MotionSwitch.IsOn = _look.Motion;
        ThemeChoice.SelectionChanged += (_, _) => ChangeAppearance();
        MotionSwitch.Toggled += (_, _) => ChangeAppearance();
        Strength.ValueChanged += (_, _) => ChangeAppearance();
        Sky.SizeChanged += (_, _) => BuildScene();
        TraceBand.SizeChanged += (_, _) => DrawSignal();
        _frames.Tick += OnFrame;
        AppWindow.Changed += OnDisplayChanged;
        Root.ActualThemeChanged += OnSystemThemeChanged;
        Activated += CheckMotionSettings;
        ApplyAppearance();
    }

    private void StopAppearance()
    {
        _frames.Stop();
        _frames.Tick -= OnFrame;
        AppWindow.Changed -= OnDisplayChanged;
        Root.ActualThemeChanged -= OnSystemThemeChanged;
        Activated -= CheckMotionSettings;
    }

    private void ChangeAppearance()
    {
        if (ThemeChoice.SelectedIndex < 0 || _closed) return;
        var previous = _look;
        _look = Appearance.Restore(ThemeChoice.SelectedIndex, MotionSwitch.IsOn, (int)Strength.Value);
        if (previous == _look) return;
        if (previous.Theme == _look.Theme && previous.Motion == _look.Motion)
        {
            StrengthLabel.Text = $"{_look.Strength} %";
            Sky.Opacity = .16 + Power * .68;
            DrawSignal();
        }
        else ApplyAppearance();
        try
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            if (previous.Theme != _look.Theme) values["DashboardTheme"] = (int)_look.Theme;
            if (previous.Motion != _look.Motion) values["DashboardMotion"] = _look.Motion;
            if (previous.Strength != _look.Strength) values["DashboardStrength"] = _look.Strength;
        }
        catch (Exception e)
        {
            LogFailure("appearance.save", e);
            ShowStorageWarning("Не удалось сохранить оформление.");
        }
    }

    private bool _contrast, _systemMotion;
    private void OnSystemThemeChanged(FrameworkElement sender, object args) => ApplyAppearance();
    private void CheckMotionSettings(object sender, WindowActivatedEventArgs args)
    {
        if (_contrast != _access.HighContrast || _systemMotion != _ui.AnimationsEnabled) ApplyAppearance();
    }

    private void ApplyAppearance()
    {
        if (_closed) return;
        var (background, panel, accent) = _look.Theme switch
        {
            DashboardTheme.Radar => (0x0B1519, 0x16282E, 0x63E1CD),
            DashboardTheme.Ascii => (0x101510, 0x1C261E, 0xBCED8C),
            DashboardTheme.Winter => (0x0C1426, 0x1A2942, 0xACDFFF),
            _ => (0x14181E, 0x1E242C, 0x91CAFF)
        };
        bool classic = _look.Theme == DashboardTheme.Classic;
        bool contrast = _contrast = _access.HighContrast;
        _systemMotion = _ui.AnimationsEnabled;
        StrengthRow.Visibility = classic ? Visibility.Collapsed : Visibility.Visible;
        Strength.IsEnabled = !contrast;
        MotionSwitch.IsEnabled = !classic && !contrast && _ui.AnimationsEnabled;
        StrengthLabel.Text = $"{_look.Strength} %";
        var resources = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries["Default"];
        static Color Tint(int rgb, byte alpha = 255) => Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        ((SolidColorBrush)resources["DashboardBackground"]).Color = Tint(background);
        ((SolidColorBrush)resources["DashboardPanel"]).Color = Tint(panel, classic ? (byte)255 : (byte)211);
        ((SolidColorBrush)resources["DashboardLine"]).Color = classic ? Tint(0xFFFFFF, 22) : Tint(accent, 42);
        ((SolidColorBrush)resources["DashboardAccent"]).Color = _ink.Color = Tint(accent);
        var font = new FontFamily(_look.Theme == DashboardTheme.Ascii ? "Consolas" : "Segoe UI Variable");
        LatestText.FontFamily = TelegramLatestText.FontFamily = font;
        SignalTrace.Stroke = _ink;
        _pulse = -2;
        BuildScene();
        UpdateFrames();
    }

    private void OnDisplayChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidVisibilityChange || args.DidPresenterChange || args.DidSizeChange) UpdateFrames();
    }

    private void UpdateFrames()
    {
        if (_closed) return;
        bool minimized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        if (_look.Animate(AppWindow.IsVisible, minimized, _ui.AnimationsEnabled, _access.HighContrast))
        {
            if (!_frames.IsEnabled) _frames.Start();
        }
        else _frames.Stop();
    }

    private void PulseSignal()
    {
        if (_frames.IsEnabled) _pulse = _time;
    }

    private void OnFrame(object? sender, object args)
    {
        _time += .04;
        DrawScene();
    }

    private const string Glyphs = ".:;+*/01<>#";
    private double Power => _look.Strength / 100.0;

    private void BuildScene()
    {
        Sky.Children.Clear();
        _stars.Clear();
        _echo = null;
        double w = Sky.ActualWidth, h = Sky.ActualHeight;
        bool active = !_closed && _look.Theme != DashboardTheme.Classic && !_access.HighContrast;
        SignalTrace.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active || w < 1 || h < 1) return;
        Sky.Clip = new RectangleGeometry { Rect = new Rect(0, 0, w, h) };
        Sky.Opacity = .16 + Power * .68;
        var random = new Random(2300);
        if (_look.Theme == DashboardTheme.Radar)
        {
            for (int x = 0; x < w; x += 44)
                Sky.Children.Add(new Line { X1 = x, X2 = x, Y2 = h, Stroke = _ink, Opacity = .19 });
            for (int y = 0; y < h; y += 44)
                Sky.Children.Add(new Line { Y1 = y, Y2 = y, X2 = w, Stroke = _ink, Opacity = .19 });
            double radius = Math.Min(w, h) * .55;
            double cx = w - radius * .48, cy = h - radius * .48;
            for (int i = 1; i <= 6; i++)
            {
                double r = radius * i / 6;
                var ring = new Ellipse { Width = 2*r, Height = 2*r, Stroke = _ink, Opacity = .48 };
                Canvas.SetLeft(ring, cx - r);
                Canvas.SetTop(ring, cy - r);
                Sky.Children.Add(ring);
            }
            for (int i = 0; i < 72; i++)
            {
                double angle = i * Math.Tau / 72;
                double dx = radius * Math.Cos(angle), dy = radius * Math.Sin(angle);
                double start = i % 9 == 0 ? 0 : i % 3 == 0 ? .94 : .975;
                Sky.Children.Add(new Line { X1 = cx + start*dx, Y1 = cy + start*dy,
                    X2 = cx + dx, Y2 = cy + dy, Stroke = _ink, Opacity = .52 });
            }
            _echo = new Ellipse { Width = radius*2, Height = radius*2, Stroke = _ink, StrokeThickness = 4,
                RenderTransformOrigin = new Point(.5, .5), RenderTransform = new ScaleTransform() };
            Canvas.SetLeft(_echo, cx - radius);
            Canvas.SetTop(_echo, cy - radius);
            Sky.Children.Add(_echo);
        }
        else
        {
            bool snow = _look.Theme == DashboardTheme.Winter;
            var (columns, rows) = Appearance.AsciiGrid(w, h);
            int count = snow ? (int)Math.Clamp(w * h / 4800, 55, 240) : columns * rows;
            for (int i = 0; i < count; i++)
            {
                double z = random.NextDouble();
                FrameworkElement node = snow && i % 9 != 0
                    ? new Ellipse { Fill = _ink, Width = 2 + z * 3, Height = 2 + z * 3 }
                    : new TextBlock { Text = snow ? "❄" : Glyphs[random.Next(Glyphs.Length)].ToString(),
                        FontSize = snow ? 12 + z * 10 : 15, FontFamily = new FontFamily(snow ? "Segoe UI Symbol" : "Consolas"), Foreground = _ink };
                node.RenderTransform = new TranslateTransform();
                AutomationProperties.SetAccessibilityView(node, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                Sky.Children.Add(node);
                _stars.Add((node, snow ? random.NextDouble() * w : (i % columns + .5) * w / columns - 4,
                    snow ? random.NextDouble() * h : (i / columns + .5) * h / rows - 9, z));
            }
        }
        DrawScene();
    }

    private void DrawScene()
    {
        double h = Sky.ActualHeight;
        if (_echo is not null)
        {
            double phase = _time % 8 / 2.8;
            var scale = (ScaleTransform)_echo.RenderTransform;
            scale.ScaleX = scale.ScaleY = Math.Min(1, phase);
            _echo.Opacity = _look.Motion && _systemMotion && phase < 1 ? Math.Sin(phase * Math.PI) : 0;
        }
        foreach (var (node, x, y, z) in _stars)
        {
            var move = (TranslateTransform)node.RenderTransform;
            if (_look.Theme == DashboardTheme.Winter)
            {
                move.X = x + Math.Sin(_time * .7 + y) * 16;
                move.Y = (y + _time * (16 + z * 34)) % (h + 24) - 24;
                node.Opacity = .36 + .62 * z;
            }
            else
            {
                double phase = (_time * .14 + z) % 1;
                var glyph = (TextBlock)node;
                char value = Glyphs[(int)(z * 100 + Math.Floor(_time * .14 + z)) % Glyphs.Length];
                if (glyph.Text[0] != value) glyph.Text = value.ToString();
                node.Opacity = .18 + z * .18 + .42 * Math.Max(0, 1 - phase * 10);
                move.X = x;
                move.Y = y;
            }
        }
        DrawSignal();
    }

    private void DrawSignal()
    {
        double w = TraceBand.ActualWidth, h = TraceBand.ActualHeight;
        if (SignalTrace.Visibility != Visibility.Visible || w < 64 || h < 10)
        {
            SignalTrace.Points = new PointCollection();
            return;
        }
        double boost = Math.Max(0, 1 - (_time - _pulse) / 1.5);
        var points = new PointCollection();
        for (int i = 0; i <= 160; i++)
        {
            double t = i / 160.0;
            double phase = t * Math.Tau;
            double wave = .7 * Math.Sin(phase * 3 - _time * 2.6) + .3 * Math.Sin(phase * 5 + _time * 1.8);
            double amplitude = Math.Sin(Math.PI * t) * (.22 + .22 * boost);
            points.Add(new Point(t * w, h * (.5 - wave * amplitude)));
        }
        SignalTrace.Points = points;
        SignalTrace.Opacity = .28 + Power * .7;
    }
}
