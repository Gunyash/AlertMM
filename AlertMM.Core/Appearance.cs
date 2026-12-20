namespace AlertMM.Core;

public enum DashboardTheme { Classic, Radar, Ascii, Winter }

public readonly record struct Appearance(DashboardTheme Theme, bool Motion, int Strength)
{
    public static Appearance Restore(object? theme, object? motion, object? strength) =>
        new(theme is int n && Enum.IsDefined((DashboardTheme)n) ? (DashboardTheme)n : DashboardTheme.Classic,
            motion is not false, strength is int value ? Math.Clamp(value, 10, 100) : 60);

    public bool Animate(bool visible, bool minimized, bool systemMotion, bool highContrast) =>
        Theme != DashboardTheme.Classic && Motion && visible && !minimized && systemMotion && !highContrast;
}
