using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using Sunrise.Model;
using Sunrise.Native;
using Sunrise.Rendering;
using Sunrise.Services;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Sunrise.Recording;

/// <summary>
/// Captures the primary monitor with the Desktop Duplication API (GPU, no cursor baked in), converts to NV12
/// on the GPU and streams constant-frame-rate video to FFmpeg from a separate writer thread. The cursor is
/// sampled on the exact same tick as each frame, so the redrawn cursor is perfectly in sync with the video.
/// </summary>
internal sealed unsafe class ScreenCapture : IDisposable
{
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Left { get; private set; }
    public int Top { get; private set; }
    public int Fps { get; }
    public long StartTimestamp { get; private set; }
    public int FrameCount { get; private set; }
    public int DuplicatedFrames { get; private set; }
    public bool GpuConversion => _conv != null;
    /// <summary>Where the capture loop spent its time (diagnostics).</summary>
    public string Stats => $"acquire {_tAcq:0}ms, copy+submit {_tSub:0}ms, read {_tRead:0}ms, pool-wait {_tPool:0}ms, cursor {_tCur:0}ms, newFrames {_newFrames}, firstDup@{_firstDup}, gpu={_conv != null}";
    double _tAcq, _tSub, _tRead, _tPool, _tCur; int _newFrames, _firstDup = -1;
    static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
    public List<CursorSample> Cursor { get; } = new();
    public Exception? Error { get; private set; }
    public event Action<Exception>? Failed;

    IDXGIAdapter1? _adapter;
    IDXGIOutput1? _output;
    ID3D11Device? _device;
    ID3D11DeviceContext? _ctx;
    IDXGIOutputDuplication? _dup;
    ID3D11Texture2D? _staging;          // BGRA fallback path
    GpuNv12Converter? _conv;            // GPU path
    int _texW, _texH;

    Process? _ffmpeg;
    Stream? _stdin;
    StringBuilder? _ffErr;
    Thread? _thread, _writer;
    volatile bool _running;

    int _frameBytes;
    BlockingCollection<byte[]>? _pool, _queue;
    byte[]? _last;
    int _allocated, _maxBuffers;

    readonly RecordingClock _clock;

    public ScreenCapture(int fps, RecordingClock clock) { Fps = fps; _clock = clock; }

    public void Start(string outputPath)
    {
        InitD3D();

        _frameBytes = _conv != null ? _conv.FrameBytes : Width * Height * 4;
        _pool = new BlockingCollection<byte[]>();
        // Buffers grow on demand up to ~1.5 s of video, so hardware-encoder start-up (~0.5 s) or a hiccup never
        // stalls capture timing; memory is only used when actually needed.
        for (int i = 0; i < 8; i++) _pool.Add(new byte[_frameBytes]);
        _allocated = 8;
        _maxBuffers = Math.Max(16, Fps * 3 / 2);
        _queue = new BlockingCollection<byte[]>();

        string input = _conv != null
            ? $"-f rawvideo -pix_fmt nv12 -color_range tv -colorspace bt709 -video_size {Width}x{Height} -framerate {Fps} -i pipe:0"
            : $"-f rawvideo -pix_fmt bgra -video_size {Width}x{Height} -framerate {Fps} -i pipe:0";
        var args = $"-hide_banner -v error {input} {FFmpeg.LiveVideoArgs(Fps, inputIsNv12: _conv != null)} -an -movflags +faststart -y {FFmpeg.Q(outputPath)}";
        _ffmpeg = FFmpeg.Start(args, redirectIn: true, redirectOut: false, out _ffErr);
        _stdin = _ffmpeg.StandardInput.BaseStream;

        _running = true;
        _writer = new Thread(WriterLoop) { IsBackground = true, Name = "CaptureWriter" };
        _writer.Start();
        StartTimestamp = Stopwatch.GetTimestamp();
        _thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "ScreenCapture" };
        _thread.Start();
    }

    void InitD3D()
    {
        DXGI.CreateDXGIFactory1(out IDXGIFactory1? factory).CheckError();
        using (factory)
        {
            for (uint a = 0; factory!.EnumAdapters1(a, out IDXGIAdapter1 adapter).Success; a++)
            {
                for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput output).Success; o++)
                {
                    var d = output.Description;
                    bool primary = d.AttachedToDesktop && d.DesktopCoordinates.Left == 0 && d.DesktopCoordinates.Top == 0;
                    if (primary && _output == null)
                    {
                        _output = output.QueryInterface<IDXGIOutput1>();
                        _adapter = adapter;
                        Left = d.DesktopCoordinates.Left;
                        Top = d.DesktopCoordinates.Top;
                    }
                    output.Dispose();
                }
                if (_adapter != adapter) adapter.Dispose();
                if (_output != null) break;
            }
        }
        if (_output == null || _adapter == null) throw new InvalidOperationException("Could not find the primary monitor.");

        D3D11.D3D11CreateDevice(_adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out _device, out _ctx).CheckError();

        _dup = _output.DuplicateOutput(_device);
        var mode = _dup.Description.ModeDescription;
        _texW = (int)mode.Width; _texH = (int)mode.Height;
        Width = _texW & ~1;   // encoders need even dimensions
        Height = _texH & ~1;

        try
        {
            _conv = new GpuNv12Converter(_device!, _ctx!, _texW, _texH, Width, Height);
        }
        catch
        {
            _conv = null;
            _staging = _device!.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)_texW, (uint)_texH,
                arraySize: 1, mipLevels: 1, bindFlags: BindFlags.None, usage: ResourceUsage.Staging, cpuAccessFlags: CpuAccessFlags.Read));
        }
    }

    void Loop()
    {
        Win32.timeBeginPeriod(1);
        try
        {
            long freq = Stopwatch.Frequency;
            bool hasFrame = false, dirty = false;
            int n = 0;
            while (_running)
            {
                // Frame n is due n/fps after the start, plus however long the recording has been paused.
                long origin = StartTimestamp + _clock.PausedTicks(out bool paused);
                if (paused)
                {
                    // No frames while paused. Keep draining the duplication so it doesn't time out, and remember
                    // that the screen changed so the first frame after Resume shows it.
                    if (_dup == null) TryRecreateDuplication();
                    else
                    {
                        var pr = _dup.AcquireNextFrame(10, out var pinfo, out var pres);
                        if (pr.Success)
                        {
                            try
                            {
                                if (pinfo.LastPresentTime != 0)
                                {
                                    using var tex = pres!.QueryInterface<ID3D11Texture2D>();
                                    _ctx!.CopyResource(_conv != null ? _conv.InputTexture : _staging!, tex);
                                    _conv?.Submit();
                                    hasFrame = true;
                                    dirty = true;
                                }
                            }
                            finally { pres?.Dispose(); _dup.ReleaseFrame(); }
                        }
                        else if (pr.Code != Vortice.DXGI.ResultCode.WaitTimeout.Code) { _dup.Dispose(); _dup = null; }
                    }
                    Thread.Sleep(5);
                    continue;
                }
                long due = origin + (long)(n * (double)freq / Fps);
                long now = Stopwatch.GetTimestamp();
                int waitMs = (int)Math.Max(0, (due - now) * 1000 / freq);

                if (_dup == null)
                {
                    TryRecreateDuplication();
                    if (waitMs > 0) Thread.Sleep(Math.Min(waitMs, 5));
                }
                else
                {
                    long a0 = Stopwatch.GetTimestamp();
                    var r = _dup.AcquireNextFrame((uint)waitMs, out var info, out var res);
                    _tAcq += Ms(Stopwatch.GetTimestamp() - a0);
                    if (r.Success)
                    {
                        try
                        {
                            if (info.LastPresentTime != 0)
                            {
                                long s0 = Stopwatch.GetTimestamp();
                                _newFrames++;
                                using var tex = res!.QueryInterface<ID3D11Texture2D>();
                                _ctx!.CopyResource(_conv != null ? _conv.InputTexture : _staging!, tex);
                                // Start the GPU colour conversion now; it finishes while we wait for the frame's due time.
                                _conv?.Submit();
                                _tSub += Ms(Stopwatch.GetTimestamp() - s0);
                                hasFrame = true;
                                dirty = true;
                            }
                        }
                        finally
                        {
                            res?.Dispose();
                            _dup.ReleaseFrame();
                        }
                    }
                    else if (r.Code != Vortice.DXGI.ResultCode.WaitTimeout.Code)
                    {
                        // Access lost: resolution change, UAC prompt, full-screen switch... recreate and keep going.
                        _dup.Dispose();
                        _dup = null;
                    }
                }

                if (Stopwatch.GetTimestamp() < due) continue;

                dirty = EmitFrame(n, hasFrame, dirty);
                n++;

                // Fell behind (system hiccup)? Emit duplicates so video time stays equal to wall time.
                while (_running && Stopwatch.GetTimestamp() - (origin + (long)(n * (double)freq / Fps)) > 2 * freq / Fps)
                {
                    origin = StartTimestamp + _clock.PausedTicks(out paused);
                    if (paused) break;   // a pause began: the gap is paused time, not lag
                    dirty = EmitFrame(n, hasFrame, dirty);
                    n++;
                    DuplicatedFrames++;
                    if (_firstDup < 0) _firstDup = n;
                }
            }
            FrameCount = n;
        }
        catch (Exception ex)
        {
            Error = ex;
            _running = false;
            Failed?.Invoke(ex);
        }
        finally
        {
            _queue?.CompleteAdding();
            Win32.timeEndPeriod(1);
        }
    }

    void TryRecreateDuplication()
    {
        try { _dup = _output!.DuplicateOutput(_device!); }
        catch { _dup = null; }
    }

    /// <returns>True if the newest screen content has not been read yet, so the next frame must try again.</returns>
    bool EmitFrame(int n, bool hasFrame, bool dirty)
    {
        bool stale = false;
        long c0 = Stopwatch.GetTimestamp();
        SampleCursor(n / (double)Fps);
        long c1 = Stopwatch.GetTimestamp();
        if (!_pool!.TryTake(out var buf))
        {
            if (_allocated < _maxBuffers) { buf = new byte[_frameBytes]; _allocated++; }
            else buf = _pool.Take();   // encoder is more than 1.5 s behind: wait
        }
        long c2 = Stopwatch.GetTimestamp();
        _tCur += Ms(c1 - c0); _tPool += Ms(c2 - c1);

        if (!hasFrame)
        {
            if (_conv != null)
            {
                // black in NV12 limited range: Y=16, UV=128
                Array.Fill(buf, (byte)16, 0, Width * Height);
                Array.Fill(buf, (byte)128, Width * Height, Width * Height / 2);
            }
            else Array.Clear(buf);
        }
        else if (!dirty && _last != null)
        {
            Buffer.BlockCopy(_last, 0, buf, 0, _frameBytes);   // unchanged screen: reuse last converted frame
        }
        else if (_conv != null)
        {
            long r0 = Stopwatch.GetTimestamp();
            stale = !_conv.Read(buf);
            _tRead += Ms(Stopwatch.GetTimestamp() - r0);
        }
        else
        {
            var m = _ctx!.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                int rowBytes = Width * 4;
                fixed (byte* dst = buf)
                {
                    byte* src = (byte*)m.DataPointer;
                    for (int y = 0; y < Height; y++)
                        Buffer.MemoryCopy(src + (long)y * m.RowPitch, dst + (long)y * rowBytes, rowBytes, rowBytes);
                }
            }
            finally { _ctx.Unmap(_staging!, 0); }
        }
        _last = buf;
        _queue!.Add(buf);
        return stale;
    }

    void WriterLoop()
    {
        byte[]? prev = null;
        try
        {
            foreach (var buf in _queue!.GetConsumingEnumerable())
            {
                _stdin!.Write(buf, 0, _frameBytes);
                // Return the previous buffer only now: the capture thread may still be copying from `_last`.
                if (prev != null) _pool!.Add(prev);
                prev = buf;
            }
        }
        catch (Exception ex)
        {
            Error ??= new IOException("Video encoder stopped unexpectedly:\n" + _ffErr, ex);
            _running = false;
            // unblock the capture thread if it is waiting for a buffer
            for (int i = 0; i < 2; i++) _pool!.Add(new byte[_frameBytes]);
            Failed?.Invoke(Error);
        }
    }

    void SampleCursor(double t)
    {
        var ci = new Win32.CURSORINFO { cbSize = sizeof(Win32.CURSORINFO) };
        CursorKind kind = CursorKind.Arrow;
        float x = 0, y = 0;
        if (Win32.GetCursorInfo(ref ci))
        {
            kind = (ci.flags & 1) == 0 ? CursorKind.Hidden : Win32.ClassifyCursor(ci.hCursor);
            x = ci.ptScreenPos.X - Left;
            y = ci.ptScreenPos.Y - Top;
        }
        else if (Cursor.Count > 0)
        {
            var last = Cursor[^1];
            x = last.X; y = last.Y; kind = last.C;
        }
        Cursor.Add(new CursorSample { T = t, X = x, Y = y, C = kind });
    }

    /// <summary>Stops capture and waits for FFmpeg to finish writing the file.</summary>
    public void Stop()
    {
        _running = false;
        _thread?.Join();
        _writer?.Join();
        try { _stdin?.Flush(); _stdin?.Close(); } catch { /* ffmpeg may already be gone */ }
        if (_ffmpeg != null)
        {
            if (!_ffmpeg.WaitForExit(60000)) { try { _ffmpeg.Kill(); } catch { } }
            if (_ffmpeg.ExitCode != 0 && Error == null)
                Error = new IOException("FFmpeg failed while recording:\n" + _ffErr);
        }
    }

    public void Dispose()
    {
        _conv?.Dispose();
        _staging?.Dispose();
        _dup?.Dispose();
        _ctx?.Dispose();
        _device?.Dispose();
        _output?.Dispose();
        _adapter?.Dispose();
        _ffmpeg?.Dispose();
    }
}
