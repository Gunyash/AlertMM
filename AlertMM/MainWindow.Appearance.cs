using Microsoft.UI.Xaml.Automation;
using AlertMM.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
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
    private Point _cursor = new(-500, -500);
    private double _time, _pulse = -2;
    private readonly List<(FrameworkElement Node, double X, double Y, double Depth)> _stars = [];
    private Line? _sweep;
    private readonly PointerEventHandler _motionHandler;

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
        Root.AddHandler(UIElement.PointerMovedEvent, _motionHandler, true);
        Root.PointerExited += (_, _) => _cursor = new(-500, -500);
        Sky.SizeChanged += (_, _) => BuildScene();
        TraceBand.SizeChanged += (_, _) => DrawSignal();
        _frames.Tick += OnFrame;
        AppWindow.Changed += OnDisplayChanged;
        Root.ActualThemeChanged += OnSystemThemeChanged;
        Activated += CheckMotionSettings;
        ApplyAppearance();
    }

    private void TrackCursor(object sender, PointerRoutedEventArgs args)
    {
        if (_frames.IsEnabled) _cursor = args.GetCurrentPoint(Sky).Position;
    }

    private void StopAppearance()
    {
        _frames.Stop();
        _frames.Tick -= OnFrame;
        Root.RemoveHandler(UIElement.PointerMovedEvent, _motionHandler);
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
        var (background, panel, accent, hint) = _look.Theme switch
        {
            DashboardTheme.Radar => (0x0B1519, 0x16282E, 0x63E1CD, "Радар следует за курсором. При новом сообщении по верхней панели проходит волна."),
            DashboardTheme.Ascii => (0x101510, 0x1C261E, 0xBCED8C, "Символы рядом с курсором меняются и складываются в светлый след."),
            DashboardTheme.Winter => (0x0C1426, 0x1A2942, 0xACDFFF, "Снежинки разлетаются в стороны при движении курсора."),
            _ => (0x14181E, 0x1E242C, 0x91CAFF, "Спокойный графитовый фон без эффектов.")
        };
        bool classic = _look.Theme == DashboardTheme.Classic;
        bool contrast = _contrast = _access.HighContrast;
        _systemMotion = _ui.AnimationsEnabled;
        ThemeHint.Text = contrast ? "В режиме высокой контрастности фон отключён." :
            !classic && !_ui.AnimationsEnabled ? "Анимация отключена в параметрах Windows." : hint;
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
        _cursor = new(-500, -500);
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
        _sweep = null;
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
            for (int d = 96; d <= 480; d += 96)
            {
                var ring = new Ellipse { Width = d, Height = d, Stroke = _ink, Opacity = .58 - d / 1200.0, RenderTransform = new TranslateTransform() };
                Sky.Children.Add(ring);
                _stars.Add((ring, 0, 0, d));
            }
            _sweep = new Line { Stroke = _ink, StrokeThickness = 2, Opacity = .74 };
            Sky.Children.Add(_sweep);
        }
        else
        {
            bool snow = _look.Theme == DashboardTheme.Winter;
            int columns = Math.Max(1, (int)(w / 32));
            int count = snow ? (int)Math.Clamp(w * h / 4800, 55, 240) : Math.Min(720, columns * (int)(h / 32));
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
                _stars.Add((node, snow ? random.NextDouble() * w : 12 + i % columns * 32,
                    snow ? random.NextDouble() * h : 8 + i / columns * 32, z));
            }
        }
        DrawScene();
    }

    private void DrawScene()
    {
        double w = Sky.ActualWidth, h = Sky.ActualHeight;
        double cx = _cursor.X, cy = _cursor.Y;
        if (_sweep is not null)
        {
            if (cx < 0) { cx = w * .73; cy = h * .44; }
            _sweep.X1 = cx;
            _sweep.Y1 = cy;
            _sweep.X2 = cx + 240 * Math.Cos(_time);
            _sweep.Y2 = cy + 240 * Math.Sin(_time);
        }
        foreach (var (node, x, y, z) in _stars)
        {
            var move = (TranslateTransform)node.RenderTransform;
            if (_sweep != null)
            {
                move.X = cx - z / 2;
                move.Y = cy - z / 2;
                continue;
            }
            bool snow = _look.Theme == DashboardTheme.Winter;
            double px = snow ? x + Math.Sin(_time * .7 + y) * 16 : x;
            double py = snow ? (y + _time * (16 + z * 34)) % (h + 24) - 24 : y;
            double dx = px - cx, dy = py - cy;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            double near = Math.Max(0, 1 - distance / 170);
            if (snow)
            {
                double push = near * near * 90 * Power / Math.Max(1, distance);
                move.X = px + dx * push;
                move.Y = py + dy * push;
                node.Opacity = .36 + .62 * z;
            }
            else
            {
                if (near > 0 || _time == 0)
                {
                    var glyph = (TextBlock)node;
                    char value = Glyphs[(int)(z * 100 + _time * 6 + distance / 26) % Glyphs.Length];
                    if (glyph.Text[0] != value) glyph.Text = value.ToString();
                }
                node.Opacity = .12 + z * .22 + near * .65;
                move.X = x;
                move.Y = y - near * Power * 10;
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
        double age = _time - _pulse;
        double center = age < 1.2 ? age / 1.2 : _cursor.X >= 0 ? Math.Clamp(_cursor.X / Math.Max(1, Sky.ActualWidth), .1, .9) : .5;
        var points = new PointCollection();
        for (int i = 0; i <= 96; i++)
        {
            double t = i / 96.0, dx = (t - center) * 16;
            double wave = Math.Exp(-dx * dx * .45) * Math.Sin(dx * 4);
            points.Add(new Point(t * w, h * (.5 - wave * (age < 1.2 ? .46 : .33))));
        }
        SignalTrace.Points = points;
        SignalTrace.Opacity = .28 + Power * .7;
    }
}
