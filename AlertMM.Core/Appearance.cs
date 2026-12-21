namespace AlertMM.Core;

public enum DashboardTheme { Classic, Radar, Ascii, Winter, Horizon }

public readonly record struct Appearance(DashboardTheme Theme, bool Motion, int Strength)
{
    public static Appearance Restore(object? theme, object? motion, object? strength) =>
        new(theme is int n && Enum.IsDefined((DashboardTheme)n) ? (DashboardTheme)n : DashboardTheme.Classic,
            motion is not false, strength is int value ? Math.Clamp(value, 10, 100) : 60);

    public static (int Columns, int Rows) AsciiGrid(double width, double height)
    {
        double step = Math.Max(32, Math.Sqrt(width * height / 720));
        return (Math.Max(1, (int)Math.Ceiling(width / step)), Math.Max(1, (int)Math.Ceiling(height / step)));
    }

    public static double LampBrightness(double seconds, int index, int count)
    {
        int cycle = (int)(seconds / 11);
        int first = (cycle + count / 4) % count;
        double phase = seconds % 11 - 5;
        if (index == (first + count / 2) % count) phase -= .35;
        else if (index != first) return 1;
        return 1 - .32 * Math.Sin(Math.Clamp(phase / .85, 0, 1) * Math.PI);
    }

    public bool Animate(bool visible, bool minimized, bool systemMotion, bool highContrast) =>
        Theme != DashboardTheme.Classic && Motion && visible && !minimized && systemMotion && !highContrast;
}
