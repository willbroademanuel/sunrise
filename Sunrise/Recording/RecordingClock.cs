using System.Diagnostics;

namespace Sunrise.Recording;

/// <summary>
/// Wall clock with pauses taken out. Every recorder maps its Stopwatch timestamps through this one clock, so
/// video, cursor, clicks, mic and system audio all skip exactly the same paused spans and stay in sync.
/// </summary>
internal sealed class RecordingClock
{
    readonly object _lock = new();
    readonly List<(long Start, long End)> _pauses = new();
    long _pauseStart = -1, _pausedTicks;

    public bool IsPaused { get { lock (_lock) return _pauseStart >= 0; } }

    public void Pause()
    {
        lock (_lock) if (_pauseStart < 0) _pauseStart = Stopwatch.GetTimestamp();
    }

    public void Resume()
    {
        lock (_lock)
        {
            if (_pauseStart < 0) return;
            long now = Stopwatch.GetTimestamp();
            _pauses.Add((_pauseStart, now));
            _pausedTicks += now - _pauseStart;
            _pauseStart = -1;
        }
    }

    /// <summary>Total ticks of finished pauses, and whether a pause is going on now (read together, atomically).</summary>
    public long PausedTicks(out bool paused)
    {
        lock (_lock) { paused = _pauseStart >= 0; return _pausedTicks; }
    }

    /// <summary>Wall ticks from <paramref name="a"/> to <paramref name="b"/> that were not paused (negative if b &lt; a).</summary>
    public long Active(long a, long b)
    {
        if (b < a) return -Active(b, a);
        long t = b - a;
        lock (_lock)
        {
            foreach (var p in AllPauses()) t -= Overlap(a, b, p.Start, p.End);
        }
        return t;
    }

    /// <summary>The parts of [a, b] that were not paused, in order.</summary>
    public List<(long A, long B)> ActivePieces(long a, long b)
    {
        var pieces = new List<(long, long)>();
        long cur = a;
        lock (_lock)
        {
            foreach (var p in AllPauses())
            {
                if (p.End <= cur || p.Start >= b) continue;
                if (p.Start > cur) pieces.Add((cur, p.Start));
                cur = Math.Max(cur, p.End);
                if (cur >= b) break;
            }
        }
        if (cur < b) pieces.Add((cur, b));
        return pieces;
    }

    /// <summary>True if <paramref name="ts"/> falls inside a pause.</summary>
    public bool WasPaused(long ts)
    {
        lock (_lock) return AllPauses().Any(p => ts >= p.Start && ts < p.End);
    }

    /// <summary>Recording seconds (measured from <paramref name="origin"/>) at which each pause happened.</summary>
    public List<double> PausePoints(long origin)
    {
        lock (_lock) return _pauses.Select(p => Active(origin, p.Start) / (double)Stopwatch.Frequency).ToList();
    }

    // caller holds _lock
    IEnumerable<(long Start, long End)> AllPauses()
    {
        foreach (var p in _pauses) yield return p;
        if (_pauseStart >= 0) yield return (_pauseStart, long.MaxValue);
    }

    static long Overlap(long a, long b, long s, long e) => Math.Max(0, Math.Min(b, e) - Math.Max(a, s));
}
