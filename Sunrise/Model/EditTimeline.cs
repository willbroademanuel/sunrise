namespace Sunrise.Model;

/// <summary>
/// Maps between source time (the raw recording) and output time (after trim and cuts).
/// Rebuild whenever trim or cuts change.
/// </summary>
public sealed class EditTimeline
{
    public IReadOnlyList<TimeRange> Kept { get; }
    /// <summary>Length of the finished video.</summary>
    public double Duration { get; }

    public EditTimeline(EditSettings e, double sourceDuration)
    {
        double a = Math.Clamp(e.TrimStart, 0, sourceDuration), b = Math.Clamp(e.TrimEnd, a, sourceDuration);
        var kept = new List<TimeRange>();
        double cursor = a;
        foreach (var c in e.Cuts.Where(c => c.End > a && c.Start < b).OrderBy(c => c.Start))
        {
            double cs = Math.Max(a, c.Start), ce = Math.Min(b, c.End);
            if (cs > cursor + 1e-6) kept.Add(new TimeRange { Start = cursor, End = cs });
            cursor = Math.Max(cursor, ce);
        }
        if (b > cursor + 1e-6) kept.Add(new TimeRange { Start = cursor, End = b });
        Kept = kept;
        Duration = kept.Sum(k => k.End - k.Start);
    }

    public bool IsKept(double src) => Kept.Any(k => src >= k.Start && src < k.End);

    /// <summary>Output time of a source time, or null if it was trimmed or cut away.</summary>
    public double? ToOutputIfKept(double src)
    {
        double acc = 0;
        foreach (var k in Kept)
        {
            if (src < k.Start) return null;
            if (src < k.End) return acc + (src - k.Start);
            acc += k.End - k.Start;
        }
        return null;
    }

    /// <summary>Output time of a source time; removed times snap to the next kept moment.</summary>
    public double ToOutput(double src)
    {
        double acc = 0;
        foreach (var k in Kept)
        {
            if (src < k.Start) return acc;
            if (src < k.End) return acc + (src - k.Start);
            acc += k.End - k.Start;
        }
        return acc;
    }

    public double ToSource(double output)
    {
        double acc = 0;
        foreach (var k in Kept)
        {
            double len = k.End - k.Start;
            if (output < acc + len) return k.Start + (output - acc);
            acc += len;
        }
        return Kept.Count > 0 ? Kept[^1].End : 0;
    }

    /// <summary>If src is inside a removed region, the start of the next kept range (null = past the end).</summary>
    public double? NextKept(double src)
    {
        foreach (var k in Kept)
        {
            if (src < k.Start) return k.Start;
            if (src < k.End) return src;
        }
        return null;
    }
}
