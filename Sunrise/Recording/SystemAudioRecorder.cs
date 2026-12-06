using System.Diagnostics;
using NAudio.Wave;

namespace Sunrise.Recording;

/// <summary>
/// Records what the PC plays (WASAPI loopback). Windows delivers NO data while nothing is playing, which would
/// silently shorten the file and drift it out of sync - so gaps are filled with silence based on the wall clock.
/// </summary>
internal sealed class SystemAudioRecorder : IDisposable
{
    WasapiLoopbackCapture? _cap;
    WaveFileWriter? _writer;
    readonly ManualResetEventSlim _stopped = new();
    readonly object _lock = new();
    long _startTs, _framesWritten;
    int _blockAlign, _rate;
    byte[] _zeros = new byte[64 * 1024];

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

    void OnData(object? sender, WaveInEventArgs e)
    {
        lock (_lock)
        {
            if (_writer == null) return;
            long frames = e.BytesRecorded / _blockAlign;
            // where this buffer should END on the wall clock
            long expectedEnd = (long)((Stopwatch.GetTimestamp() - _startTs) / (double)Stopwatch.Frequency * _rate);
            long gap = expectedEnd - frames - _framesWritten;
            if (gap > _rate / 50) WriteSilence(gap);          // > 20 ms of missing audio: fill it
            _writer.Write(e.Buffer, 0, e.BytesRecorded);
            _framesWritten += frames;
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
                long expected = (long)((Stopwatch.GetTimestamp() - _startTs) / (double)Stopwatch.Frequency * _rate);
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
