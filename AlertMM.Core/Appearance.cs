namespace AlertMM.Core;

public enum DashboardTheme { Classic, Radar, Ascii, Winter, Horizon, Spring, Summer, Autumn, Seasonal }

public readonly record struct Appearance(DashboardTheme Theme, bool Motion, int Strength)
{
    public static Appearance Restore(object? theme, object? motion, object? strength) =>
        new(theme is int n && Enum.IsDefined((DashboardTheme)n) ? (DashboardTheme)n : DashboardTheme.Classic,
            motion is not false, strength is int value ? Math.Clamp(value, 10, 100) : 60);

    // Keep the saved choice separate from the theme currently on screen.
    public DashboardTheme ThemeOn(DateTime localDate) => Theme != DashboardTheme.Seasonal ? Theme : localDate.Month switch
    {
        3 or 4 or 5 => DashboardTheme.Spring,
        6 or 7 or 8 => DashboardTheme.Summer,
        9 or 10 or 11 => DashboardTheme.Autumn,
        _ => DashboardTheme.Winter
    };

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
        Motion && visible && !minimized && systemMotion && !highContrast;
}
