namespace AlertMM.Core;

public sealed class CrossSourceAlarmTracker
{
    private const int Capacity = 4096;
    private readonly Dictionary<(string EventId, bool Recovery), (bool Telegram, string Source)> _alarms = new();
    private readonly Queue<(string EventId, bool Recovery)> _order = new();

    // Called for messages whose rules request an alarm, on the same thread that owns the alarm queue.
    public string? Register(string eventId, bool recovery, bool telegram, string source)
    {
        var key = (eventId, recovery);
        if (_alarms.TryGetValue(key, out var first))
            return first.Telegram == telegram ? null : first.Source;

        _alarms.Add(key, (telegram, source));
        _order.Enqueue(key);
        if (_order.Count > Capacity) _alarms.Remove(_order.Dequeue());
        return null;
    }
}
