using System.Diagnostics;
using NAudio.Wave;

namespace Sunrise.Recording;

/// <summary>
/// Records what the PC plays (WASAPI loopback). Windows delivers NO data while nothing is playing, which would
/// silently shorten the file and drift it out of sync - so gaps are filled with silence based on the wall clock.
/// Paused time is left out, the same way as for the video.
/// </summary>
internal sealed class SystemAudioRecorder : IDisposable
{
    WasapiLoopbackCapture? _cap;
    WaveFileWriter? _writer;
    readonly ManualResetEventSlim _stopped = new();
    readonly object _lock = new();
    readonly RecordingClock _clock;
    long _startTs, _framesWritten;
    int _blockAlign, _rate;
    byte[] _zeros = new byte[64 * 1024];

    public SystemAudioRecorder(RecordingClock clock) { _clock = clock; }

    /// <summary>Stopwatch timestamp that sample 0 of the file corresponds to.</summary>
    public long StartTimestamp => _startTs;

    public void Start(string wavPath)
    {
        _cap = new WasapiLoopbackCapture();
        var fmt = _cap.WaveFormat;
        _blockAlign = fmt.BlockAlign;
        _rate = fmt.SampleRate;
        _writer = new WaveFileWriter(wavPath, fmt);
        _cap.DataAvailable += OnData;
        _cap.RecordingStopped += (_, _) => _stopped.Set();
        _startTs = Stopwatch.GetTimestamp();
        _cap.StartRecording();
    }

    /// <summary>Frames the file should hold at <paramref name="ts"/> (paused time left out).</summary>
    long FramesAt(long ts) => (long)(_clock.Active(_startTs, ts) / (double)Stopwatch.Frequency * _rate);

    void OnData(object? sender, WaveInEventArgs e)
    {
        lock (_lock)
        {
            if (_writer == null || e.BytesRecorded <= 0) return;
            long frames = e.BytesRecorded / _blockAlign;
            // the buffer ends about now; keep only the parts that weren't played during a pause
            long now = Stopwatch.GetTimestamp(), f = Stopwatch.Frequency;
            long spanStart = now - frames * f / _rate;
            foreach (var (a, b) in _clock.ActivePieces(spanStart, now))
            {
                long f0 = Math.Clamp((a - spanStart) * _rate / f, 0, frames);
                long f1 = b == now ? frames : Math.Clamp((b - spanStart) * _rate / f, 0, frames);
                if (f1 <= f0) continue;
                long gap = FramesAt(a) - _framesWritten;
                if (gap > _rate / 50) WriteSilence(gap);          // > 20 ms of missing audio: fill it
                _writer.Write(e.Buffer, (int)(f0 * _blockAlign), (int)((f1 - f0) * _blockAlign));
                _framesWritten += f1 - f0;
            }
        }
    }

    void WriteSilence(long frames)
    {
        long bytes = frames * _blockAlign;
        while (bytes > 0)
        {
            int n = (int)Math.Min(bytes, _zeros.Length);
            _writer!.Write(_zeros, 0, n);
            bytes -= n;
        }
        _framesWritten += frames;
    }

    public void Stop()
    {
        if (_cap == null) return;
        _cap.StopRecording();
        _stopped.Wait(3000);
        lock (_lock)
        {
            if (_writer != null)
            {
                // pad to the stop moment so the track covers the whole recording
                long expected = FramesAt(Stopwatch.GetTimestamp());
                if (expected > _framesWritten) WriteSilence(expected - _framesWritten);
                _writer.Dispose();
                _writer = null;
            }
        }
    }

    public void Dispose()
    {
        Stop();
        _cap?.Dispose();
        _cap = null;
    }
}
