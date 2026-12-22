namespace BelayConnect.Core;

/// <summary>
/// Belay's time, carried forward on this computer's monotonic counter. The wall clock is never used to judge a command:
/// a person or program that moves it cannot revive an expired one. Unset until the first signed sync.
/// </summary>
public sealed class TrustedClock(TimeProvider time)
{
    /// <summary>A server time that took longer than this to arrive is too loose to judge a one-minute command by.</summary>
    public static readonly TimeSpan MaxRoundTrip = TimeSpan.FromSeconds(10);
    /// <summary>Without a fresh signed sync for this long, nothing is accepted: the endpoint may have been revoked.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    private readonly Lock _gate = new();
    private long _serverMs;
    private long _at;
    private bool _set;

    public long Mark() => time.GetTimestamp();

    public bool Set(long serverMs, long requestedAt)
    {
        var now = time.GetTimestamp();
        if (time.GetElapsedTime(requestedAt, now) > MaxRoundTrip) return false;
        lock (_gate)
        {
            (_serverMs, _at, _set) = (serverMs, now, true);
        }
        return true;
    }

    public bool TryNow(out long nowMs)
    {
        lock (_gate)
        {
            var age = _set ? time.GetElapsedTime(_at) : TimeSpan.MaxValue;
            nowMs = _set ? _serverMs + (long)age.TotalMilliseconds : 0;
            return _set && age <= MaxAge;
        }
    }

    public void Clear()
    {
        lock (_gate) _set = false;
    }
}
