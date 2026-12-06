using NAudio.Wave;
using System.Diagnostics;
using System.IO;
using Sunrise.Model;
using Sunrise.Recording;
using Sunrise.Rendering;

namespace Sunrise.Services;

/// <summary>
/// Headless end-to-end check:  Sunrise.exe --selftest &lt;folder&gt;
/// Records a few seconds, injects synthetic clicks + a zoom, exports, and writes selftest.log.
/// </summary>
internal static class SelfTest
{
    /// <summary>Times the per-frame compositing steps on an existing recording folder.</summary>
    public static unsafe int Bench(string sessionFolder)
    {
        var log = new StreamWriter(Path.Combine(sessionFolder, "bench.log")) { AutoFlush = true };
        var s = Session.Load(sessionFolder);
        var scene = new Scene(s);
        int W = s.Width, H = s.Height;
        var src = new byte[W * H * 4];
        new Random(1).NextBytes(src);
        var dst = new byte[W * H * 4];
        var srcInfo = new SkiaSharp.SKImageInfo(W, H, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque);
        var outInfo = new SkiaSharp.SKImageInfo(W, H, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        var fs = scene.Evaluate(s.Duration / 2);
        var srcRect = SkiaSharp.SKRect.Create((float)fs.ViewX, (float)fs.ViewY, (float)fs.ViewW, (float)fs.ViewH);
        var dstRect = SkiaSharp.SKRect.Create(0, 0, W, H);
        void Time(string name, Action<SkiaSharp.SKCanvas, SkiaSharp.SKImage> a)
        {
            fixed (byte* ps = src) fixed (byte* pd = dst)
            {
                using var img = SkiaSharp.SKImage.FromPixels(srcInfo, (IntPtr)ps, W * 4);
                using var surf = SkiaSharp.SKSurface.Create(outInfo, (IntPtr)pd, W * 4);
                a(surf.Canvas, img);
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < 20; i++) { a(surf.Canvas, img); surf.Canvas.Flush(); }
                log.WriteLine($"{name,-28} {sw.Elapsed.TotalMilliseconds / 20,7:0.00} ms/frame");
            }
        }
        log.WriteLine($"zoom at mid = {fs.Zoom:0.00}");
        Time("evaluate", (c, i) => scene.Evaluate(1.0));
        Time("drawImage Mitchell", (c, i) => c.DrawImage(i, srcRect, dstRect, new SkiaSharp.SKSamplingOptions(SkiaSharp.SKCubicResampler.Mitchell)));
        Time("drawImage CatmullRom", (c, i) => c.DrawImage(i, srcRect, dstRect, new SkiaSharp.SKSamplingOptions(SkiaSharp.SKCubicResampler.CatmullRom)));
        Time("drawImage Linear", (c, i) => c.DrawImage(i, srcRect, dstRect, new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear)));
        Time("overlay", (c, i) => OverlayRenderer.Draw(c, fs, s.Edit, dstRect));
        Time("memcpy frame", (c, i) => Buffer.BlockCopy(src, 0, dst, 0, src.Length));

        // GPU converter stages
        using (var conv = GpuNv12Converter.CreateStandalone(W, H))
        {
            var nv = new byte[conv.FrameBytes];
            void G(string name, Action a)
            {
                a();
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < 30; i++) a();
                log.WriteLine($"{name,-28} {sw.Elapsed.TotalMilliseconds / 30,7:0.00} ms/frame");
            }
            fixed (byte* ps = src)
            {
                byte* p = ps;
                G("gpu upload", () => conv.Upload(p, W * 4));
                G("gpu submit+read", () => conv.Convert(nv));
                fixed (byte* pn = nv) { byte* q = pn; G("cpu bgra->nv12", () => Nv12.FromBgra(p, W * 4, W, H, q)); }
            }
        }
        // decoder pipe throughput (no processing)
        Task.Run(FFmpeg.InitAsync).Wait();
        foreach (var fmt in new[] { "bgra", "nv12" })
        {
            int bytes = fmt == "bgra" ? W * H * 4 : W * H * 3 / 2;
            var p = FFmpeg.Start($"-hide_banner -v error -i {FFmpeg.Q(s.VideoPath)} -vf scale=in_color_matrix=bt709:in_range=tv,format={fmt} -f rawvideo -pix_fmt {fmt} pipe:1",
                                 false, true, out _);
            var buf = new byte[bytes];
            var stream = p.StandardOutput.BaseStream;
            var sw = Stopwatch.StartNew();
            int frames = 0;
            while (true)
            {
                int read = 0;
                while (read < bytes) { int n = stream.Read(buf, read, bytes - read); if (n == 0) break; read += n; }
                if (read < bytes) break;
                frames++;
            }
            log.WriteLine($"decoder pipe {fmt,-5}: {frames / sw.Elapsed.TotalSeconds,7:0.0} fps ({frames} frames)");
        }
        log.Dispose();
        return 0;
    }

    /// <summary>Plays a short 1 kHz beep without waiting for it (for the pause sync check).</summary>
    static void Beep()
    {
        var tone = new NAudio.Wave.SampleProviders.SignalGenerator(48000, 2) { Frequency = 1000, Gain = 0.3 }
            .Take(TimeSpan.FromMilliseconds(250));
        var output = new NAudio.Wave.WaveOutEvent();
        output.Init(tone);
        output.PlaybackStopped += (_, _) => output.Dispose();
        output.Play();
    }

    public static async Task<int> RunAsync(string folder, double seconds, int fps)
    {
        Directory.CreateDirectory(folder);
        AppSettings.RecordingsRootOverride = folder;
        var log = new StreamWriter(Path.Combine(folder, "selftest.log")) { AutoFlush = true };
        void L(string s) => log.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {s}");
        try
        {
            await FFmpeg.InitAsync();
            L($"ffmpeg: {FFmpeg.ExePath}");
            L($"encoder: {FFmpeg.Encoder}");

            // Worst case for capture: a large window that changes every single frame.
            var anim = new System.Windows.Window
            {
                Width = 900, Height = 600, Topmost = true, WindowStyle = System.Windows.WindowStyle.None,
                WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen, ShowInTaskbar = false,
            };
            var animClock = Stopwatch.StartNew();
            EventHandler tick = (_, _) =>
            {
                double t = animClock.Elapsed.TotalSeconds;
                anim.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(
                    (byte)(127 + 127 * Math.Sin(t * 3)), (byte)(127 + 127 * Math.Sin(t * 4 + 1)), (byte)(127 + 127 * Math.Sin(t * 5 + 2))));
            };
            System.Windows.Media.CompositionTarget.Rendering += tick;
            anim.Show();

            var settings = new AppSettings { RecordFps = fps, UseMic = Environment.GetEnvironmentVariable("BR_MIC") != null, UseSystemAudio = Environment.GetEnvironmentVariable("BR_NOSYS") == null };
            using var rec = new RecordingSession(settings);
            var sw = Stopwatch.StartNew();
            rec.Start();
            L($"started in {sw.ElapsedMilliseconds} ms");
            if (double.TryParse(Environment.GetEnvironmentVariable("BR_PAUSE"), System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out double pause) && pause > 0)
            {
                // record a third, pause, record the rest: the video and audio should come out `pause` seconds shorter.
                // Beeps 1 s before the pause, mid-pause and 1 s after resuming check the system audio stays in sync:
                // only the first and last may be in system.wav, at recording times third-1 and third+1.
                double third = seconds / 3;
                await Task.Delay(TimeSpan.FromSeconds(third - 1));
                Beep();
                await Task.Delay(TimeSpan.FromSeconds(1));
                rec.Pause();
                await Task.Delay(TimeSpan.FromSeconds(pause / 2));
                Beep();
                await Task.Delay(TimeSpan.FromSeconds(pause / 2));
                rec.Resume();
                await Task.Delay(TimeSpan.FromSeconds(1));
                Beep();
                await Task.Delay(TimeSpan.FromSeconds(seconds - third - 1));
                L($"paused {pause:0.0}s after {third:0.0}s; expect duration ~{seconds:0.0}s, beeps at {third - 1:0.0}s and {third + 1:0.0}s only");
            }
            else await Task.Delay(TimeSpan.FromSeconds(seconds));
            sw.Restart();
            var s = rec.Stop();
            System.Windows.Media.CompositionTarget.Rendering -= tick;
            anim.Close();
            L($"stopped/finalized in {sw.ElapsedMilliseconds} ms");
            L($"size {s.Width}x{s.Height} @ {s.Fps}  frames={s.FrameCount} duration={s.Duration:0.000}s duplicated={s.DuplicatedFrames} cursorSamples={s.Cursor.Count}");
            L("capture: " + rec.CaptureStats);
            if (s.MicPath != null)
                using (var mic = new NAudio.Wave.WaveFileReader(s.MicPath))
                    L($"mic: {mic.TotalTime.TotalSeconds:0.000}s offset={s.MicOffset:0.000}s (video {s.Duration:0.000}s) {rec.MicStats}");
            if (rec.AudioWarning != null) L("audio warning: " + rec.AudioWarning.Replace('\n', ' '));
            if (s.Edit.Splits.Count > 0) L("pause splits at " + string.Join(", ", s.Edit.Splits.Select(t => t.ToString("0.000"))));
            L($"real clicks={s.Clicks.Count} keys={s.Keys.Count} wheels={s.Wheels.Count}");

            // synthetic interaction
            double d = s.Duration;
            s.Clicks.Add(new ClickEvent { T = d * 0.3, X = s.Width * 0.3f, Y = s.Height * 0.3f });
            s.Clicks.Add(new ClickEvent { T = d * 0.3 + 0.1, X = s.Width * 0.3f, Y = s.Height * 0.3f, Up = true });
            s.Clicks.Add(new ClickEvent { T = d * 0.6, X = s.Width * 0.7f, Y = s.Height * 0.6f, B = ClickButton.Right });
            s.Keys.Add(new KeyEvent { T = d * 0.5, Kind = KeyKind.Shortcut, Label = "Ctrl+S" });
            s.Edit.Zooms = new List<ZoomSegment> { new() { Start = d * 0.2, End = d * 0.8, Level = 2 } };
            s.Edit.TrimStart = 0.2;
            s.Edit.TrimEnd = d - 0.2;
            s.Edit.Cuts.Add(new TimeRange { Start = d * 0.4, End = d * 0.45 });
            // synthetic fast cursor sweep (exercises tilt + cursor motion blur)
            for (int ci = 0; ci < s.Cursor.Count; ci++)
            {
                double ct = ci / (double)s.Fps, p = Math.Clamp((ct - d * 0.5) / 0.6, 0, 1);
                double ease = p * p * (3 - 2 * p);
                s.Cursor[ci].X = (float)(s.Width * (0.2 + 0.6 * ease));
                s.Cursor[ci].Y = (float)(s.Height * 0.5);
                s.Cursor[ci].C = CursorKind.Arrow;
            }
            s.Save();

            // cursor tracking: how far the cursor sits from the middle of the view during the sweep, per camera mode
            foreach (var mode in new[] { CameraFollow.Centered, CameraFollow.EdgePan })
            {
                s.Edit.Follow = mode;
                var scene = new Rendering.Scene(s);
                var offs = new List<double>();
                for (double t = d * 0.5; t < Math.Min(d * 0.8, d * 0.5 + 1.0); t += 1.0 / s.Fps)
                {
                    var f = scene.Evaluate(t);
                    // compare with the best possible centre (the view can't go past the screen's edge)
                    double ideal = Math.Clamp(f.CursorX, f.ViewW / 2, s.Width - f.ViewW / 2);
                    if (f.Zoom > 1.8) offs.Add(Math.Abs(ideal - (f.ViewX + f.ViewW / 2)) / f.ViewW);
                }
                if (offs.Count > 0) L($"tracking {mode}: cursor off-centre avg {offs.Average():P0}, max {offs.Max():P0} of view width ({offs.Count} frames)");
            }
            s.Edit.Follow = CameraFollow.Centered;

            // per-block camera: the zoom block overrides the clip (clip stays Centered throughout)
            {
                var zb = s.Edit.Zooms[0];
                double Track(Rendering.Scene sc)
                {
                    var offs = new List<double>();
                    for (double t = d * 0.5; t < Math.Min(d * 0.8, d * 0.5 + 1.0); t += 1.0 / s.Fps)
                    {
                        var f = sc.Evaluate(t);
                        double ideal = Math.Clamp(f.CursorX, f.ViewW / 2, s.Width - f.ViewW / 2);
                        if (f.Zoom > 1.8) offs.Add(Math.Abs(ideal - (f.ViewX + f.ViewW / 2)) / f.ViewW);
                    }
                    return offs.Count > 0 ? offs.Average() : double.NaN;
                }
                zb.Focus = ZoomFocus.EdgePan;
                L($"block override EdgePan (clip Centered): cursor off-centre avg {Track(new Rendering.Scene(s)):P0}  (should match tracking EdgePan above)");

                // fixed framing: the view must hold still while the cursor sweeps across the screen
                zb.Focus = ZoomFocus.Fixed;
                zb.FocusX = s.Width * 0.3; zb.FocusY = s.Height * 0.4;
                var fixedScene = new Rendering.Scene(s);
                double maxDev = 0, cursorTravel = 0, firstX = double.NaN;
                for (double t = d * 0.5; t < Math.Min(d * 0.8, d * 0.5 + 1.0); t += 1.0 / s.Fps)
                {
                    var f = fixedScene.Evaluate(t);
                    if (double.IsNaN(firstX)) firstX = f.CursorX;
                    cursorTravel = Math.Max(cursorTravel, Math.Abs(f.CursorX - firstX));
                    maxDev = Math.Max(maxDev, Math.Max(Math.Abs(f.ViewX + f.ViewW / 2 - zb.FocusX), Math.Abs(f.ViewY + f.ViewH / 2 - zb.FocusY)));
                }
                L($"block Fixed at ({zb.FocusX:0},{zb.FocusY:0}): view centre max {maxDev:0.0} px off while the cursor moved {cursorTravel:0} px  {(maxDev < 2 ? "OK" : "FAIL")}");

                // speed: time from the block's start until the zoom is 95 % of the way in
                double ZoomInTime(double? speed)
                {
                    zb.Focus = null; zb.Speed = speed;
                    var sc = new Rendering.Scene(s);
                    for (double t = zb.Start; t < zb.End; t += 1.0 / s.Fps)
                        if (sc.Evaluate(t).Zoom >= 1 + (zb.Level - 1) * 0.95) return t - zb.Start;
                    return double.NaN;
                }
                double slow = ZoomInTime(0.5), clip = ZoomInTime(null), fast = ZoomInTime(2);
                L($"block speed: zoom-in 95% after {slow:0.00}s (0.5x), {clip:0.00}s (clip {s.Edit.ZoomSpeed:0.0}x), {fast:0.00}s (2x)  {(slow > clip && clip > fast ? "OK" : "FAIL")}");
                zb.Speed = null;
            }

            foreach (var (style, name, mix) in new[] { (FrameStyle.None, "export-full.mp4", true), (FrameStyle.Padded, "export-framed.mp4", false) })
            {
                s.Edit.Frame = style;
                s.Edit.MixClicks = mix;
                s.Edit.MixWhooshes = mix;
                s.Edit.AutoFollow = !mix;
                s.Edit.MotionBlur = 1.0;
                var opts = new ExportOptions
                {
                    Width = s.Width, Height = s.Height, Fps = s.Fps, Quality = ExportQuality.High,
                    OutputPath = Path.Combine(folder, name),
                };
                sw.Restart();
                double lastFps = 0;
                var files = await Exporter.ExportAsync(s, opts, new Progress<ExportProgress>(p => lastFps = p.FramesPerSecond), CancellationToken.None);
                L($"export {name}: {sw.Elapsed.TotalSeconds:0.0}s for {new EditTimeline(s.Edit, s.Duration).Duration:0.0}s of video (~{lastFps:0} fps) -> {string.Join(", ", files.Select(Path.GetFileName))}");
                L("   " + Exporter.LastStats);
            }
            L("cues:\n" + File.ReadAllText(Path.Combine(folder, "export-full - sound cues.txt")));
            L("OK");
            return 0;
        }
        catch (Exception ex)
        {
            L("FAILED: " + ex);
            return 1;
        }
        finally { log.Dispose(); }
    }
}
