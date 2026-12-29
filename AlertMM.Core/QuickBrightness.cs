namespace AlertMM.Core;

// A DDC/CI level can carry more precision than its displayed percentage.
public sealed class QuickBrightness(uint minimum, Func<(uint Level, int Percent)> read, Func<uint, int> write)
{
    private (uint Level, int Percent)? _previous;
    private uint? _beforeAlarm;
    public int? RestorePercent => _previous?.Percent;

    public int Toggle()
    {
        // A manual action supersedes a failed alarm restoration.
        _beforeAlarm = null;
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

    public int? SetAlarm(int? target, Func<int, int> setPercent)
    {
        if (target is null)
        {
            if (_beforeAlarm is not { } level) return null;
            int restored = write(level);
            _beforeAlarm = null;
            return restored;
        }

        if (_beforeAlarm.HasValue) return null;
        var current = read();
        if (current.Percent >= target.Value) return null;
        _beforeAlarm = current.Level;
        return setPercent(target.Value);
    }

    public void Cancel()
    {
        _previous = null;
        _beforeAlarm = null;
    }
}
