using System.IO;
using Sunrise.Model;
using NAudio.Wave;

namespace Sunrise.Rendering;

/// <summary>Loudness envelope of the recorded audio (mic + system) for the timeline, 100 values per second of video.</summary>
internal static class Waveform
{
    public const int PerSecond = 100;

    public static float[]? Compute(Session s)
    {
        var env = new float[(int)(s.Duration * PerSecond) + 1];
        bool any = false;
        any |= AddFile(env, s.MicPath, s.MicOffset);
        any |= AddFile(env, s.SystemAudioPath, s.SystemAudioOffset);
        if (!any) return null;
        // perceptual scaling so quiet speech is still visible
        float max = 0;
        foreach (var v in env) max = Math.Max(max, v);
        if (max <= 1e-5f) return env;
        for (int i = 0; i < env.Length; i++) env[i] = (float)Math.Pow(env[i] / max, 0.6);
        return env;
    }

    static bool AddFile(float[] env, string? path, double offset)
    {
        if (path == null || !File.Exists(path)) return false;
        try
        {
            using var r = new AudioFileReader(path);
            int ch = r.WaveFormat.Channels;
            int block = r.WaveFormat.SampleRate / PerSecond * ch;
            var buf = new float[block];
            long idx = 0;
            int startIndex = (int)Math.Round(offset * PerSecond);
            int n;
            while ((n = r.Read(buf, 0, block)) > 0)
            {
                double sum = 0;
                for (int i = 0; i < n; i++) sum += buf[i] * buf[i];
                float rms = (float)Math.Sqrt(sum / Math.Max(1, n));
                long j = startIndex + idx++;
                if (j >= 0 && j < env.Length) env[j] = Math.Max(env[j], rms);
                if (j >= env.Length) break;
            }
            return true;
        }
        catch { return false; }
    }
}
