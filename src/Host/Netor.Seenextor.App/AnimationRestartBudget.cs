namespace Netor.Seenextor.App;

// Monotonic milliseconds. Count actual automatic launches, not cancelled waits.
internal sealed class AnimationRestartBudget
{
    private readonly Queue<long> starts = new();

    public TimeSpan? NextDelay(long now)
    {
        while (starts.TryPeek(out var first) && now - first >= 60_000) starts.Dequeue();
        return starts.Count >= 3 ? null : TimeSpan.FromSeconds(1 << starts.Count);
    }

    public bool TryStart(long now)
    {
        if (NextDelay(now) == null) return false;
        starts.Enqueue(now);
        return true;
    }
}
