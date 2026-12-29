namespace AlertMM.Core;

// A DDC/CI level can carry more precision than its displayed percentage.
public sealed class QuickBrightness(uint minimum, Func<(uint Level, int Percent)> read, Func<uint, int> write)
{
    private (uint Level, int Percent)? _previous;
    public int? RestorePercent => _previous?.Percent;

    public int Toggle()
    {
        if (_previous is { } saved)
        {
            int restored = write(saved.Level);
            _previous = null;
            return restored;
        }

        var current = read();
        if (current.Level == minimum) return current.Percent;
        // Keep a way back even if the monitor dims but times out confirming the write.
        _previous = current;
        return write(minimum);
    }

    public int RaiseForAlarm(int target, Func<int, int> setPercent)
    {
        var current = read();
        // An alarm or the laptop keys can end a quick dim. The next click should dim again.
        if (current.Level != minimum) Cancel();
        if (current.Percent >= target) return current.Percent;
        int applied = setPercent(target);
        if (applied > current.Percent) Cancel();
        return applied;
    }

    public void Cancel() => _previous = null;
}
