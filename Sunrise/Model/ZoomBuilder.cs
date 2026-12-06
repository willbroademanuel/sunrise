namespace Sunrise.Model;

public static class ZoomBuilder
{
    /// <summary>Zoom steps reachable with Ctrl + scroll (one wheel notch = one step).</summary>
    public static readonly double[] Levels = { 1.0, 1.5, 2.0, 2.5, 3.0 };

    /// <summary>Tracks the live zoom level while recording (shared by the recorder UI and the builder).</summary>
    public sealed class LevelTracker
    {
        int _acc;
        public int Index { get; private set; }
        public double Level => Levels[Index];

        /// <returns>true if the level changed.</returns>
        public bool Apply(int delta)
        {
            _acc += delta;
            int steps = _acc / 120;
            if (steps == 0) return false;
            _acc -= steps * 120;
            int next = Math.Clamp(Index + steps, 0, Levels.Length - 1);
            if (next == Index) return false;
            Index = next;
            return true;
        }
    }

    public static List<ZoomSegment> FromWheel(IReadOnlyList<WheelEvent> wheels, double duration)
    {
        var segs = new List<ZoomSegment>();
        var tracker = new LevelTracker();
        double segStart = 0;
        foreach (var w in wheels.OrderBy(w => w.T))
        {
            int before = tracker.Index;
            if (!tracker.Apply(w.Delta)) continue;
            if (before > 0) segs.Add(new ZoomSegment { Start = segStart, End = w.T, Level = Levels[before] });
            segStart = w.T;
        }
        if (tracker.Index > 0) segs.Add(new ZoomSegment { Start = segStart, End = duration, Level = tracker.Level });

        // Fast wheel spins create tiny intermediate steps (1.5x -> 2x -> 2.5x in 100 ms). Fold them into the next segment.
        for (int i = segs.Count - 2; i >= 0; i--)
        {
            if (segs[i].End - segs[i].Start < 0.25 && Math.Abs(segs[i].End - segs[i + 1].Start) < 1e-6)
            {
                segs[i + 1].Start = segs[i].Start;
                segs.RemoveAt(i);
            }
        }
        segs.RemoveAll(s => s.End - s.Start < 0.05);
        return segs;
    }

    /// <summary>
    /// Screen-Studio-style automatic zoom: clusters of clicks get a zoom that starts a moment before
    /// the first click and holds a little after the last. Never overlaps manual zooms.
    /// </summary>
    public static List<ZoomSegment> AutoFromClicks(IReadOnlyList<ClickEvent> clicks, double duration, double level,
                                                   IReadOnlyList<ZoomSegment> manual)
    {
        const double lead = 0.9, hold = 2.2, mergeGap = 1.2, minLen = 1.6;
        var result = new List<ZoomSegment>();
        var downs = clicks.Where(c => !c.Up).OrderBy(c => c.T).ToList();
        if (downs.Count == 0) return result;

        double start = downs[0].T - lead, end = downs[0].T + hold;
        void Flush()
        {
            double s = Math.Max(0, start), e = Math.Min(duration, end);
            if (e - s < minLen) e = Math.Min(duration, s + minLen);
            if (e - s < 0.5) return;
            if (manual.Any(m => !m.Auto && s < m.End && e > m.Start)) return;
            result.Add(new ZoomSegment { Start = s, End = e, Level = level, Auto = true });
        }
        for (int i = 1; i < downs.Count; i++)
        {
            if (downs[i].T - lead <= end + mergeGap) end = downs[i].T + hold;
            else { Flush(); start = downs[i].T - lead; end = downs[i].T + hold; }
        }
        Flush();
        return result;
    }

    /// <summary>Re-generate the auto zoom segments according to EditSettings.AutoZoom.</summary>
    public static void ApplyAuto(Session s)
    {
        var e = s.Edit;
        e.Zooms.RemoveAll(z => z.Auto);
        if (e.AutoZoom) e.Zooms.AddRange(AutoFromClicks(s.Clicks, s.Duration, e.AutoZoomLevel, e.Zooms));
        e.Zooms.Sort((a, b) => a.Start.CompareTo(b.Start));
    }
}
