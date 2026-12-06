using Sunrise.Model;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Sunrise.Rendering;

/// <summary>
/// Editor playback audio: mic + system sound + click/whoosh effects, mixed live with the project's volumes,
/// positioned in SOURCE time (the editor jumps over cuts by calling Play again).
/// </summary>
internal sealed class AudioPreview : IDisposable
{
    static readonly WaveFormat Format = WaveFormat.CreateIeeeFloatWaveFormat(SoundFx.Rate, 2);

    readonly Session _s;
    WaveOutEvent? _out;
    readonly List<IDisposable> _open = new();
    float[]? _clicks, _whooshes;

    public AudioPreview(Session s) { _s = s; }

    /// <summary>Call when clicks/zooms change so the effect tracks are re-synthesized.</summary>
    public void InvalidateEffects() { _clicks = null; _whooshes = null; }

    public void Play(double sourceTime)
    {
        Stop();
        try
        {
            var mixer = new MixingSampleProvider(Format) { ReadFully = true };
            // volumes are read live from the project (undo may replace the Edit object)
            AddFile(mixer, _s.MicPath, _s.MicOffset, sourceTime, () => (float)_s.Edit.MicVolume);
            AddFile(mixer, _s.SystemAudioPath, _s.SystemAudioOffset, sourceTime, () => (float)_s.Edit.SystemVolume);

            _clicks ??= SoundFx.Render(SoundFx.Clicks(_s), t => t, _s.Duration);
            _whooshes ??= SoundFx.Render(SoundFx.Whooshes(_s), t => t, _s.Duration);
            mixer.AddMixerInput(new BufferSource(_clicks, sourceTime, () => _s.Edit.MixClicks ? (float)_s.Edit.ClickVolume : 0f));
            mixer.AddMixerInput(new BufferSource(_whooshes, sourceTime, () => _s.Edit.MixWhooshes ? (float)_s.Edit.WhooshVolume : 0f));

            _out = new WaveOutEvent { DesiredLatency = 100 };
            _out.Init(mixer);
            _out.Play();
        }
        catch
        {
            Stop(); // audio is a nice-to-have in preview; never break playback
        }
    }

    void AddFile(MixingSampleProvider mixer, string? path, double offset, double sourceTime, Func<float> volume)
    {
        if (path == null || !System.IO.File.Exists(path)) return;
        var reader = new AudioFileReader(path);
        _open.Add(reader);
        double pos = sourceTime - offset;
        double delay = 0;
        if (pos >= 0)
        {
            if (pos >= reader.TotalTime.TotalSeconds) return;
            reader.CurrentTime = TimeSpan.FromSeconds(pos);
        }
        else delay = -pos;

        ISampleProvider sp = reader;
        if (sp.WaveFormat.Channels == 1) sp = new MonoToStereoSampleProvider(sp);
        else if (sp.WaveFormat.Channels > 2) sp = new FirstTwoChannels(sp);
        if (sp.WaveFormat.SampleRate != SoundFx.Rate) sp = new WdlResamplingSampleProvider(sp, SoundFx.Rate);
        if (delay > 0) sp = new OffsetSampleProvider(sp) { DelayBy = TimeSpan.FromSeconds(delay) };
        mixer.AddMixerInput(new LiveVolume(sp, volume));
    }

    public void Stop()
    {
        _out?.Stop();
        _out?.Dispose();
        _out = null;
        foreach (var d in _open) d.Dispose();
        _open.Clear();
    }

    public void Dispose() => Stop();

    // ---------- small sample providers ----------

    sealed class LiveVolume(ISampleProvider src, Func<float> volume) : ISampleProvider
    {
        public WaveFormat WaveFormat => src.WaveFormat;
        public int Read(float[] buffer, int offset, int count)
        {
            int n = src.Read(buffer, offset, count);
            float v = volume();
            if (Math.Abs(v - 1f) > 1e-4) for (int i = 0; i < n; i++) buffer[offset + i] *= v;
            return n;
        }
    }

    /// <summary>Plays a mono effect buffer (source timeline) as stereo from a start time.</summary>
    sealed class BufferSource(float[] mono, double start, Func<float> volume) : ISampleProvider
    {
        long _pos = (long)(start * SoundFx.Rate);
        public WaveFormat WaveFormat => Format;
        public int Read(float[] buffer, int offset, int count)
        {
            float v = volume();
            int frames = count / 2;
            for (int i = 0; i < frames; i++)
            {
                long p = _pos + i;
                float s = p >= 0 && p < mono.Length ? mono[p] * v : 0f;
                buffer[offset + 2 * i] = s;
                buffer[offset + 2 * i + 1] = s;
            }
            _pos += frames;
            return frames * 2;
        }
    }

    sealed class FirstTwoChannels(ISampleProvider src) : ISampleProvider
    {
        readonly int _ch = src.WaveFormat.Channels;
        float[] _tmp = Array.Empty<float>();
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(src.WaveFormat.SampleRate, 2);
        public int Read(float[] buffer, int offset, int count)
        {
            int frames = count / 2;
            if (_tmp.Length < frames * _ch) _tmp = new float[frames * _ch];
            int n = src.Read(_tmp, 0, frames * _ch) / _ch;
            for (int i = 0; i < n; i++)
            {
                buffer[offset + 2 * i] = _tmp[i * _ch];
                buffer[offset + 2 * i + 1] = _tmp[i * _ch + 1];
            }
            return n * 2;
        }
    }
}
