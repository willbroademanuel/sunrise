using System.Diagnostics;
using System.IO;
using Sunrise.Model;
using Sunrise.Services;

namespace Sunrise.Recording;

/// <summary>Runs screen capture, input hooks, the optional microphone and system audio together and produces a Session.</summary>
internal sealed class RecordingSession : IDisposable
{
    readonly AppSettings _settings;
    readonly ScreenCapture _capture;
    readonly RecordingClock _clock = new();
    readonly InputTracker _input;
    MicRecorder? _mic;
    SystemAudioRecorder? _sys;
    string _folder = "";

    public event Action? StopRequested { add => _input.StopRequested += value; remove => _input.StopRequested -= value; }
    public event Action? PauseRequested { add => _input.PauseRequested += value; remove => _input.PauseRequested -= value; }
    public event Action<double>? ZoomLevelChanged { add => _input.ZoomLevelChanged += value; remove => _input.ZoomLevelChanged -= value; }
    public event Action<Exception>? Failed { add => _capture.Failed += value; remove => _capture.Failed -= value; }
    public string? AudioWarning { get; private set; }
    public string CaptureStats => _capture.Stats;
    public string? MicStats => _mic?.Stats;

    public RecordingSession(AppSettings settings)
    {
        _settings = settings;
        _capture = new ScreenCapture(settings.RecordFps, _clock);
        _input = new InputTracker(_clock);
    }

    public bool IsPaused => _clock.IsPaused;
    public void Pause() => _clock.Pause();
    public void Resume() => _clock.Resume();

    public void SetExcludedWindow(IntPtr hwnd) => _input.SetExcludedWindow(hwnd);

    public void Start()
    {
        _folder = Path.Combine(AppSettings.RecordingsRoot, "Recording " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"));
        Directory.CreateDirectory(_folder);

        if (_settings.UseMic)
        {
            try
            {
                _mic = new MicRecorder(_clock);
                _mic.Start(Path.Combine(_folder, "mic.wav"), _settings.MicDeviceId);
            }
            catch (Exception ex)
            {
                AudioWarning = "Microphone could not be started: " + ex.Message;
                _mic?.Dispose();
                _mic = null;
            }
        }
        if (_settings.UseSystemAudio)
        {
            try
            {
                _sys = new SystemAudioRecorder(_clock);
                _sys.Start(Path.Combine(_folder, "system.wav"));
            }
            catch (Exception ex)
            {
                AudioWarning = (AudioWarning == null ? "" : AudioWarning + "\n") + "System audio could not be recorded: " + ex.Message;
                _sys?.Dispose();
                _sys = null;
            }
        }

        _capture.Start(Path.Combine(_folder, "screen.mp4"));
        _input.Start(_capture.Left, _capture.Top);
    }

    public Session Stop()
    {
        _clock.Resume();   // stopping while paused: the pause simply ends the recording
        _capture.Stop();
        _input.Stop();
        _mic?.Stop();
        _sys?.Stop();

        if (_capture.Error != null) throw new IOException("Recording failed: " + _capture.Error.Message, _capture.Error);

        var s = new Session
        {
            Folder = _folder,
            Name = "Tutorial " + DateTime.Now.ToString("MMM d, HH:mm"),
            Width = _capture.Width,
            Height = _capture.Height,
            Fps = _capture.Fps,
            FrameCount = _capture.FrameCount,
            DuplicatedFrames = _capture.DuplicatedFrames,
            Cursor = _capture.Cursor,
        };
        _input.Drain(_capture.StartTimestamp, s.Duration, s);

        double f = Stopwatch.Frequency;
        if (_mic != null && _mic.FirstSampleTimestamp > 0)
        {
            s.MicFile = "mic.wav";
            s.MicOffset = _clock.Active(_capture.StartTimestamp, _mic.FirstSampleTimestamp) / f;
        }
        if (_mic?.Problem(s.MicOffset, s.Duration) is { } micProblem)
            AudioWarning = (AudioWarning == null ? "" : AudioWarning + "\n") + micProblem;
        if (_sys != null)
        {
            s.SystemAudioFile = "system.wav";
            s.SystemAudioOffset = _clock.Active(_capture.StartTimestamp, _sys.StartTimestamp) / f;
        }

        var prefs = AppSettings.Current;
        s.Edit.ClickSound = prefs.ClickSound;
        s.Edit.ZoomInSound = prefs.ZoomInSound;
        s.Edit.ZoomOutSound = prefs.ZoomOutSound;
        s.Edit.TrimStart = 0;
        s.Edit.TrimEnd = s.Duration;
        // Show each pause as a split on the timeline, so the joins are easy to find and tidy up.
        foreach (var t in _clock.PausePoints(_capture.StartTimestamp))
            if (t > 0.05 && t < s.Duration - 0.05) s.Edit.Splits.Add(Math.Round(t, 3));
        s.Edit.Zooms = ZoomBuilder.FromWheel(s.Wheels, s.Duration);
        // If the presenter didn't zoom manually, start with auto-zoom on.
        s.Edit.AutoZoom = s.Wheels.Count == 0;
        ZoomBuilder.ApplyAuto(s);
        s.Save();
        Thumbnails.Create(s);
        return s;
    }

    public void Dispose()
    {
        _input.Dispose();
        _mic?.Dispose();
        _sys?.Dispose();
        _capture.Dispose();
    }
}
