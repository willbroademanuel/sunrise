using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Sunrise.Recording;

internal sealed class MicRecorder : IDisposable
{
    MMDeviceEnumerator? _enum;
    WasapiCapture? _cap;
    WaveFileWriter? _writer;
    readonly ManualResetEventSlim _stopped = new();
    long _firstTs = -1;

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

        _cap = new WasapiCapture(dev);
        _writer = new WaveFileWriter(wavPath, _cap.WaveFormat);
        _cap.DataAvailable += (_, e) =>
        {
            if (_firstTs < 0 && e.BytesRecorded > 0)
            {
                double bufferSeconds = e.BytesRecorded / (double)_cap.WaveFormat.AverageBytesPerSecond;
                Interlocked.Exchange(ref _firstTs, Stopwatch.GetTimestamp() - (long)(bufferSeconds * Stopwatch.Frequency));
            }
            _writer.Write(e.Buffer, 0, e.BytesRecorded);
        };
        _cap.RecordingStopped += (_, _) => _stopped.Set();
        _cap.StartRecording();
    }

    public void Stop()
    {
        if (_cap == null) return;
        _cap.StopRecording();
        _stopped.Wait(3000);
        _writer?.Dispose();
        _writer = null;
    }

    public void Dispose()
    {
        Stop();
        _cap?.Dispose();
        _enum?.Dispose();
        _cap = null;
    }
}
