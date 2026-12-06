using Sunrise.Model;
using Sunrise.Services;

namespace Sunrise.Rendering;

/// <summary>A mono 48 kHz sound and its hit point: the moment (seconds into the sound) that lands on the event.</summary>
public sealed record SoundClip(float[] Samples, double Hit)
{
    public double Length => Samples.Length / (double)SoundFx.Rate;
}

/// <summary>Built-in synthesized UI sounds (nothing to license or ship) and placing sounds on a timeline.</summary>
public static class SoundFx
{
    public const int Rate = 48000;

    /// <summary>One sound placed at an event time (source seconds). The clip's hit point lands on <see cref="Time"/>.</summary>
    public sealed record Hit(double Time, SoundClip Clip, float Gain = 1f);

    // ---- built-ins ----
    static SoundClip? _clickL, _clickR, _tap, _tapR, _whooshIn, _whooshOut, _swish;
    public static SoundClip ClassicClick => _clickL ??= new(MakeClick(1.0), 0);
    public static SoundClip ClassicClickRight => _clickR ??= new(MakeClick(0.8), 0);
    public static SoundClip SoftTap => _tap ??= new(MakeTap(1.0), 0);
    public static SoundClip SoftTapRight => _tapR ??= new(MakeTap(0.82), 0);
    // the loudest part of a whoosh lands 0.12 s in, i.e. mid-way through the zoom animation
    public static SoundClip WhooshIn => _whooshIn ??= new(MakeWhoosh(0.55, 300, 2400, 11, 0.55), 0.12);
    public static SoundClip WhooshOut => _whooshOut ??= new(MakeWhoosh(0.55, 2400, 300, 13, 0.55), 0.12);
    public static SoundClip SoftSwish => _swish ??= new(MakeWhoosh(0.34, 700, 1900, 17, 0.42), 0.08);

    public static List<Hit> Clicks(Session s)
    {
        var id = s.Edit.ClickSound;
        var left = SoundLibrary.Get(id, SoundKind.Click);
        // built-ins have a lower-pitched right click; custom sounds play a touch quieter instead
        var right = id switch
        {
            SoundLibrary.BuiltInClick => ClassicClickRight,
            SoundLibrary.BuiltInTap => SoftTapRight,
            _ => left,
        };
        float rightGain = ReferenceEquals(right, left) ? 0.8f : 1f;
        return s.Clicks.Where(c => !c.Up)
                .Select(c => c.B == ClickButton.Left ? new Hit(c.T, left) : new Hit(c.T, right, rightGain))
                .ToList();
    }

    public static List<Hit> Whooshes(Session s)
    {
        var zoomIn = SoundLibrary.Get(s.Edit.ZoomInSound, SoundKind.Whoosh);
        var zoomOut = SoundLibrary.Get(s.Edit.ZoomOutSound, SoundKind.Whoosh, SoundLibrary.BuiltInZoomOut);
        var hits = new List<Hit>();
        var segs = s.Edit.Zooms.OrderBy(z => z.Start).ToList();
        for (int i = 0; i < segs.Count; i++)
        {
            var z = segs[i];
            var prev = i > 0 && Math.Abs(segs[i - 1].End - z.Start) < 0.05 ? segs[i - 1] : null;
            var next = i + 1 < segs.Count && Math.Abs(segs[i + 1].Start - z.End) < 0.05 ? segs[i + 1] : null;
            if (prev == null) hits.Add(new Hit(z.Start, zoomIn));
            else if (Math.Abs(prev.Level - z.Level) > 0.01) hits.Add(new Hit(z.Start, z.Level > prev.Level ? zoomIn : zoomOut));
            if (next == null) hits.Add(new Hit(z.End, zoomOut));
        }
        return hits;
    }

    /// <summary>Mixes hits into a mono buffer. <paramref name="map"/> converts source time to buffer time (null = removed).</summary>
    public static float[] Render(IEnumerable<Hit> hits, Func<double, double?> map, double length, float gain = 1f)
    {
        var buf = new float[(int)(Math.Max(0, length) * Rate) + Rate / 2];
        foreach (var h in hits)
        {
            var mapped = map(h.Time);
            if (mapped == null) continue;
            int at = (int)Math.Round((mapped.Value - h.Clip.Hit) * Rate);
            var snd = h.Clip.Samples;
            float g = gain * h.Gain;
            for (int i = 0; i < snd.Length; i++)
            {
                int j = at + i;
                if (j < 0) continue;
                if (j >= buf.Length) break;
                buf[j] += snd[i] * g;
            }
        }
        for (int i = 0; i < buf.Length; i++) buf[i] = Math.Clamp(buf[i], -1f, 1f);
        return buf;
    }

    // ---- synthesis ----

    static float[] MakeClick(double pitch)
    {
        int len = (int)(0.045 * Rate);
        var o = new float[len];
        var rnd = new Random(7);
        double lp = 0;
        for (int i = 0; i < len; i++)
        {
            double t = i / (double)Rate;
            lp += (rnd.NextDouble() * 2 - 1 - lp) * 0.55;
            double v = lp * 0.5 * Math.Exp(-t * 220)
                     + Math.Sin(2 * Math.PI * 3400 * pitch * t) * 0.32 * Math.Exp(-t * 380)
                     + Math.Sin(2 * Math.PI * 1150 * pitch * t) * 0.30 * Math.Exp(-t * 140);
            o[i] = (float)(v * 0.75);
        }
        return o;
    }

    /// <summary>A rounder, quieter tap: a short pitched "tock" with a touch of air.</summary>
    static float[] MakeTap(double pitch)
    {
        int len = (int)(0.07 * Rate);
        var o = new float[len];
        var rnd = new Random(5);
        double lp = 0;
        for (int i = 0; i < len; i++)
        {
            double t = i / (double)Rate;
            lp += (rnd.NextDouble() * 2 - 1 - lp) * 0.25;
            double f = 620 * pitch * (1 + 0.6 * Math.Exp(-t * 300)); // slight downward chirp
            double v = Math.Sin(2 * Math.PI * f * t) * 0.55 * Math.Exp(-t * 75)
                     + lp * 0.35 * Math.Exp(-t * 400);
            o[i] = (float)(v * 0.7 * Math.Min(1, i / (0.0008 * Rate)));
        }
        return o;
    }

    /// <summary>Air whoosh: noise through a resonant band-pass whose centre sweeps from f0 to f1.</summary>
    static float[] MakeWhoosh(double dur, double f0, double f1, int seed, double level)
    {
        int len = (int)(dur * Rate);
        var o = new float[len];
        var rnd = new Random(seed);
        double low = 0, band = 0, low2 = 0, band2 = 0, peak = 0;
        for (int i = 0; i < len; i++)
        {
            double p = i / (double)len;
            double fc = f0 * Math.Pow(f1 / f0, p);
            double f = 2 * Math.Sin(Math.PI * fc / Rate);
            const double damp = 0.9;
            double input = rnd.NextDouble() * 2 - 1;
            // two cascaded state-variable band-passes for a smooth, airy tone
            double high = input - low - damp * band; band += f * high; low += f * band;
            double high2 = band - low2 - damp * band2; band2 += f * high2; low2 += f * band2;
            // swell that peaks a little before the middle, then fades out
            double env = Math.Pow(Math.Sin(Math.PI * Math.Pow(p, 0.8)), 1.6);
            o[i] = (float)(band2 * env);
            peak = Math.Max(peak, Math.Abs(o[i]));
        }
        float norm = (float)(level / Math.Max(1e-6, peak));
        for (int i = 0; i < len; i++) o[i] *= norm;
        return o;
    }
}
