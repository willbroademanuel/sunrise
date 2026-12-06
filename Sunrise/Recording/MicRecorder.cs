using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Sunrise.Recording;

/// <summary>
/// Records the microphone. The file is kept on the wall clock: if the device delivers nothing for a while (it was
/// unplugged, another app grabbed it, the PC stalled) the gap is filled with silence, and the track is padded to the
/// stop moment, so it always covers the whole recording and never drifts out of sync. Dropouts are reported in
/// <see cref="Problem"/> so the presenter hears about it right after recording instead of in the editor.
/// </summary>
internal sealed class MicRecorder : IDisposable
{
    MMDeviceEnumerator? _enum;
    WasapiCapture? _cap;
    WaveFileWriter? _writer;
    readonly ManualResetEventSlim _stopped = new();
    readonly object _lock = new();
    long _firstTs = -1, _framesWritten, _zeroRunStart = -1;
    int _blockAlign, _rate;
    readonly byte[] _zeros = new byte[64 * 1024];
    string? _deviceName;

    // first dropout seen, in seconds of the file (-1 = none)
    double _silentAt = -1, _gapAt = -1, _lostAt = -1;
    string? _lostReason;
    int _gapCount;
    long _gapFrames;

    /// <summary>For the self-test log: how often the device fell behind the wall clock.</summary>
    public string Stats => $"gaps filled {_gapCount} ({_gapFrames / (double)Math.Max(1, _rate):0.000}s), first gap@{_gapAt:0.00}s, silent@{_silentAt:0.00}s, lost@{_lostAt:0.00}s";

    /// <summary>A real mic never produces exact zeros; this long a run means it was muted or cut off.</summary>
    const double DigitalSilenceSeconds = 2.0;
    /// <summary>Shorter gaps are normal buffer jitter and are not filled (that would splice silence into speech).</summary>
    const double GapFillSeconds = 0.1;
    /// <summary>Gaps longer than this are worth telling the presenter about.</summary>
    const double GapReportSeconds = 1.0;

    readonly RecordingClock _clock;

    public MicRecorder(RecordingClock clock) { _clock = clock; }

    /// <summary>Stopwatch timestamp of the first recorded sample (-1 if no audio arrived).</summary>
    public long FirstSampleTimestamp => Interlocked.Read(ref _firstTs);

    public static List<(string Id, string Name)> ListDevices()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            return en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
                     .Select(d => (d.ID, d.FriendlyName)).ToList();
        }
        catch { return new(); }
    }

    public void Start(string wavPath, string? deviceId)
    {
        _enum = new MMDeviceEnumerator();
        MMDevice? dev = null;
        if (!string.IsNullOrEmpty(deviceId))
        {
            try { dev = _enum.GetDevice(deviceId); } catch { dev = null; }
        }
        dev ??= _enum.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
        try { _deviceName = dev.FriendlyName; } catch { _deviceName = null; }

        // NAudio's default 100 ms buffer overflows (and Windows drops the audio) whenever the capture thread is held
        // up for longer - which screen capture + encoding on a laptop CPU did, losing ~25% of the voice. A 1 s buffer
        // adds no latency to the file (samples are timestamped, not played live) and absorbs those stalls.
        _cap = new WasapiCapture(dev, false, 1000);
        var fmt = _cap.WaveFormat;
        _blockAlign = fmt.BlockAlign;
        _rate = fmt.SampleRate;
        _writer = new WaveFileWriter(wavPath, fmt);
        _cap.DataAvailable += OnData;
        _cap.RecordingStopped += (_, e) =>
        {
            if (e.Exception != null)
                lock (_lock)
                {
                    if (_lostAt < 0) { _lostAt = WallFrames() / (double)_rate; _lostReason = e.Exception.Message; }
                }
            _stopped.Set();
        };
        _cap.StartRecording();
    }

    /// <summary>Frames the file should hold at <paramref name="ts"/>, from its first sample, paused time left out.</summary>
    long FramesAt(long ts)
    {
        long first = Interlocked.Read(ref _firstTs);
        if (first < 0) return 0;
        return (long)(_clock.Active(first, ts) / (double)Stopwatch.Frequency * _rate);
    }

    long WallFrames() => FramesAt(Stopwatch.GetTimestamp());

    void OnData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        lock (_lock)
        {
            if (_writer == null) return;
            long frames = e.BytesRecorded / _blockAlign;
            // The buffer ends about now; keep only the parts of it that weren't recorded during a pause.
            long now = Stopwatch.GetTimestamp(), f = Stopwatch.Frequency;
            long spanStart = now - frames * f / _rate;
            foreach (var (a, b) in _clock.ActivePieces(spanStart, now))
            {
                long f0 = Math.Clamp((a - spanStart) * _rate / f, 0, frames);
                long f1 = b == now ? frames : Math.Clamp((b - spanStart) * _rate / f, 0, frames);
                if (f1 <= f0) continue;
                Write(e.Buffer, (int)(f0 * _blockAlign), (int)((f1 - f0) * _blockAlign), a);
            }
        }
    }

    /// <summary>Writes one slice of a capture buffer whose first sample was taken at wall time <paramref name="ts"/>.</summary>
    void Write(byte[] buffer, int offset, int count, long ts)
    {
        long frames = count / _blockAlign;
        if (_firstTs < 0) Interlocked.Exchange(ref _firstTs, ts);
        else
        {
            // where this slice should START on the recording clock
            long gap = FramesAt(ts) - _framesWritten;
            if (gap > _rate * GapFillSeconds)
            {
                if (_gapAt < 0 && gap > _rate * GapReportSeconds) _gapAt = _framesWritten / (double)_rate;
                _gapCount++;
                _gapFrames += gap;
                WriteSilence(gap);
            }
        }

        bool allZero = buffer.AsSpan(offset, count).IndexOfAnyExcept((byte)0) < 0;
        if (!allZero) _zeroRunStart = -1;
        else
        {
            if (_zeroRunStart < 0) _zeroRunStart = _framesWritten;
            if (_silentAt < 0 && _framesWritten + frames - _zeroRunStart >= _rate * DigitalSilenceSeconds)
                _silentAt = _zeroRunStart / (double)_rate;
        }

        _writer!.Write(buffer, offset, count);
        _framesWritten += frames;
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
        try { _cap.StopRecording(); } catch { /* already stopped (device lost) */ }
        _stopped.Wait(3000);
        lock (_lock)
        {
            if (_writer == null) return;
            if (_firstTs >= 0)
            {
                // pad to the stop moment so the track covers the whole recording
                long missing = WallFrames() - _framesWritten;
                if (missing > _rate * GapReportSeconds && _gapAt < 0 && _lostAt < 0) _gapAt = _framesWritten / (double)_rate;
                if (missing > 0) WriteSilence(missing);
            }
            _writer.Dispose();
            _writer = null;
        }
    }

    /// <summary>
    /// After Stop: a one-line description of the first dropout, or null if the mic worked throughout.
    /// <paramref name="fileToVideo"/> is added to file times so they read as recording times; anything at or after
    /// <paramref name="videoDuration"/> (while the video was being finalized) doesn't matter and is ignored.
    /// </summary>
    public string? Problem(double fileToVideo, double videoDuration)
    {
        lock (_lock)
        {
            string name = _deviceName ?? "The microphone";
            if (_firstTs < 0) return $"{name} sent no audio, so this recording has no voice track.";
            static string At(double s) => TimeSpan.FromSeconds(Math.Max(0, s)).ToString(@"m\:ss");

            // report whichever went wrong first
            var issues = new List<(double T, string Text)>();
            if (_silentAt >= 0) issues.Add((_silentAt, $"{name} went silent at {At(_silentAt + fileToVideo)} (muted, unplugged or taken by another app)."));
            if (_gapAt >= 0) issues.Add((_gapAt, $"{name} stopped sending audio at {At(_gapAt + fileToVideo)}."));
            if (_lostAt >= 0) issues.Add((_lostAt, $"{name} was lost at {At(_lostAt + fileToVideo)}: {_lostReason}"));
            issues.RemoveAll(i => i.T + fileToVideo >= videoDuration - 0.5);
            if (issues.Count == 0) return null;
            var first = issues.MinBy(i => i.T);
            return first.Text + " The missing part was filled with silence so the voice stays in sync with the video.";
        }
    }

    public void Dispose()
    {
        Stop();
        _cap?.Dispose();
        _enum?.Dispose();
        _cap = null;
    }
}
