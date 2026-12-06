using System.Diagnostics;
using NAudio.Wave;

namespace Sunrise.Rendering;

/// <summary>Plays one short mono sound for previews (sound pickers, the library, the trim dialog). One at a time.</summary>
internal static class ClipPlayer
{
    static WaveOutEvent? _out;
    static readonly Stopwatch Clock = new();
    static double _from, _to;

    public static bool IsPlaying => _out?.PlaybackState == PlaybackState.Playing;

    /// <summary>Current position in seconds within the played sound, or null when stopped.</summary>
    public static double? Position => IsPlaying ? Math.Min(_to, _from + Clock.Elapsed.TotalSeconds) : null;

    public static void Play(SoundClip clip, float gain = 1f) => Play(clip.Samples, 0, clip.Samples.Length, gain);

    public static void Play(float[] mono, int start, int end, float gain = 1f)
    {
        Stop();
        start = Math.Clamp(start, 0, mono.Length);
        end = Math.Clamp(end, start, mono.Length);
        if (end - start < 16) return;
        try
        {
            _out = new WaveOutEvent { DesiredLatency = 80 };
            _out.Init(new Slice(mono, start, end, gain));
            _from = start / (double)SoundFx.Rate;
            _to = end / (double)SoundFx.Rate;
            _out.Play();
            Clock.Restart();
        }
        catch { Stop(); /* no audio device: previews are optional */ }
    }

    public static void Stop()
    {
        _out?.Stop();
        _out?.Dispose();
        _out = null;
    }

    sealed class Slice(float[] data, int start, int end, float gain) : ISampleProvider
    {
        int _pos = start;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SoundFx.Rate, 1);
        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, end - _pos);
            for (int i = 0; i < n; i++) buffer[offset + i] = data[_pos + i] * gain;
            _pos += n;
            return n;
        }
    }
}
