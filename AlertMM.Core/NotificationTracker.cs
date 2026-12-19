namespace AlertMM.Core;

public readonly record struct NotificationKey(uint Id, DateTimeOffset CreationTime);

public sealed class NotificationTracker(DateTimeOffset startedAt)
{
    private readonly HashSet<NotificationKey> _seen = [];

    public bool IsHistorical(DateTimeOffset createdAt) => createdAt < startedAt;

    public bool ShouldInspect(NotificationKey key) => !IsHistorical(key.CreationTime) && !_seen.Contains(key);

    public void MarkInspected(NotificationKey key) => _seen.Add(key);
}
