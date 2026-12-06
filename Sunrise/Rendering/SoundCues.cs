using System.IO;
using System.Text;
using Sunrise.Model;
using NAudio.Wave;

namespace Sunrise.Rendering;

public sealed record Cue(double Time, double Length, string Kind, string Text);

/// <summary>
/// "Where do sounds go" for the rendered video (times already mapped through trim and cuts), written as a
/// plain-English cue sheet (.txt), an .srt marker track for CapCut / DaVinci / Premiere, and ready-made
/// click and whoosh .wav tracks aligned to the video.
/// </summary>
public static class SoundCues
{
    public static List<Cue> Build(Session s)
    {
        var e = s.Edit;
        var tl = new EditTimeline(e, s.Duration);
        var cues = new List<Cue>();
        void Add(double src, double len, string kind, string text)
        {
            var t = tl.ToOutputIfKept(src);
            if (t != null) cues.Add(new Cue(t.Value, len, kind, text));
        }

        // clicks (with double-click detection)
        var downs = s.Clicks.Where(c => !c.Up).OrderBy(c => c.T).ToList();
        for (int i = 0; i < downs.Count; i++)
        {
            var d = downs[i];
            string name = d.B switch { ClickButton.Right => "Right click", ClickButton.Middle => "Middle click", _ => "Click" };
            if (i + 1 < downs.Count && downs[i + 1].B == d.B && downs[i + 1].T - d.T < 0.4 &&
                Math.Abs(downs[i + 1].X - d.X) < 8 && Math.Abs(downs[i + 1].Y - d.Y) < 8)
            {
                name = "Double click";
                i++;
            }
            Add(d.T, 0.4, "click", name);
        }

        // zooms
        var segs = e.Zooms.OrderBy(z => z.Start).ToList();
        for (int i = 0; i < segs.Count; i++)
        {
            var z = segs[i];
            bool chainedFromPrev = i > 0 && Math.Abs(segs[i - 1].End - z.Start) < 0.05;
            bool chainedToNext = i + 1 < segs.Count && Math.Abs(segs[i + 1].Start - z.End) < 0.05;
            Add(z.Start, 0.6, "zoom", chainedFromPrev ? $"Whoosh - zoom to {z.Level:0.#}x" : $"Whoosh - zoom in ({z.Level:0.#}x)");
            if (!chainedToNext && z.End < e.TrimEnd - 0.05) Add(z.End, 0.6, "zoom", "Whoosh - zoom out");
        }

        // typing bursts + shortcuts
        var keys = s.Keys.Where(k => tl.ToOutputIfKept(k.T) != null).OrderBy(k => k.T).ToList();
        int b = 0;
        while (b < keys.Count)
        {
            if (keys[b].Kind == KeyKind.Shortcut)
            {
                Add(keys[b].T, 0.8, "shortcut", "Shortcut " + keys[b].Label);
                b++;
                continue;
            }
            int end = b, count = 1;
            while (end + 1 < keys.Count && keys[end + 1].Kind != KeyKind.Shortcut && keys[end + 1].T - keys[end].T < 1.0) { end++; count++; }
            double len = Math.Max(0.3, keys[end].T - keys[b].T);
            string text = count == 1 && keys[b].Kind == KeyKind.Special ? "Key " + keys[b].Label : $"Typing ({count} keys, {len:0.0}s)";
            Add(keys[b].T, len, "typing", text);
            b = end + 1;
        }

        return cues.OrderBy(c => c.Time).ToList();
    }

    public static string Clock(double t)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, t));
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 10:00}"
                                  : $"{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 10:00}";
    }

    static string SrtClock(double t)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, t));
        return $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00},{ts.Milliseconds:000}";
    }

    public sealed record Outputs(List<string> Files, string ClickWav, string WhooshWav);

    public static Outputs WriteAll(Session s, string videoPath)
    {
        var cues = Build(s);
        var tl = new EditTimeline(s.Edit, s.Duration);
        double dur = tl.Duration;
        string dir = Path.GetDirectoryName(videoPath)!;
        string baseName = Path.GetFileNameWithoutExtension(videoPath);
        var files = new List<string>();

        // 1) human-readable cue sheet
        var sb = new StringBuilder();
        sb.AppendLine($"SOUND CUES  -  {Path.GetFileName(videoPath)}");
        sb.AppendLine($"Project: {s.Name}    Video length: {Clock(dur)}    Created: {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine("Times match the rendered video (MM:SS.hundredths). Trims and cuts are already applied.");
        sb.AppendLine();
        sb.AppendLine("TIME        SOUND / EVENT");
        sb.AppendLine("----------  ------------------------------------------");
        foreach (var c in cues) sb.AppendLine($"{Clock(c.Time),-10}  {c.Text}");
        sb.AppendLine();
        sb.AppendLine($"Summary: {cues.Count(c => c.Kind == "click")} clicks, {cues.Count(c => c.Kind == "zoom")} whooshes (zoom moves), " +
                      $"{cues.Count(c => c.Kind == "typing")} typing moments, {cues.Count(c => c.Kind == "shortcut")} shortcuts.");
        sb.AppendLine();
        sb.AppendLine("Ready-made tracks next to this file:  '... click sounds.wav'  and  '... whoosh sounds.wav'.");
        sb.AppendLine("Tip: import the .srt into CapCut / DaVinci Resolve / Premiere Pro as captions - every cue then shows");
        sb.AppendLine("on the timeline exactly where the sound goes.");
        var txt = Path.Combine(dir, baseName + " - sound cues.txt");
        File.WriteAllText(txt, sb.ToString(), Encoding.UTF8);
        files.Add(txt);

        // 2) SRT marker track
        var srt = new StringBuilder();
        int n = 1;
        foreach (var c in cues)
        {
            double end = Math.Min(dur, c.Time + Math.Max(0.35, c.Length));
            srt.AppendLine((n++).ToString());
            srt.AppendLine($"{SrtClock(c.Time)} --> {SrtClock(end)}");
            srt.AppendLine("[" + c.Text.ToUpperInvariant() + "]");
            srt.AppendLine();
        }
        var srtPath = Path.Combine(dir, baseName + " - sound cues.srt");
        File.WriteAllText(srtPath, srt.ToString(), new UTF8Encoding(false));
        files.Add(srtPath);

        // 3) effect tracks, full volume, aligned to the rendered video
        var clickWav = Path.Combine(dir, baseName + " - click sounds.wav");
        WriteWav(clickWav, SoundFx.Render(SoundFx.Clicks(s), tl.ToOutputIfKept, dur));
        files.Add(clickWav);
        var whooshWav = Path.Combine(dir, baseName + " - whoosh sounds.wav");
        WriteWav(whooshWav, SoundFx.Render(SoundFx.Whooshes(s), tl.ToOutputIfKept, dur));
        files.Add(whooshWav);

        return new Outputs(files, clickWav, whooshWav);
    }

    static void WriteWav(string path, float[] samples)
    {
        using var w = new WaveFileWriter(path, new WaveFormat(SoundFx.Rate, 16, 1));
        w.WriteSamples(samples, 0, samples.Length);
    }
}
