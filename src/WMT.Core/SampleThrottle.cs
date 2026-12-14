using System.Diagnostics;

namespace WMT.Core;

/// <summary>Caps UI refresh (e.g. 10 Hz) so a fast data link doesn't make an older phone redraw faster than anyone can read.</summary>
public sealed class SampleThrottle(TimeSpan minInterval, Func<long>? clock = null)
{
    readonly Func<long> _now = clock ?? Stopwatch.GetTimestamp;
    readonly long _ticks = (long)(minInterval.TotalSeconds * (clock == null ? Stopwatch.Frequency : TimeSpan.TicksPerSecond));
    long _last; bool _first = true;

    public bool ShouldUpdate()
    {
        long t = _now();
        if (_first || t - _last >= _ticks) { _first = false; _last = t; return true; }
        return false;
    }
}
