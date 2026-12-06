using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Channels;
using Sunrise.Model;
using Sunrise.Services;
using SkiaSharp;

namespace Sunrise.Rendering;

public sealed class ExportOptions
{
    public int Width { get; init; }
    public int Height { get; init; }
    public int Fps { get; init; }
    public ExportQuality Quality { get; init; }
    public string OutputPath { get; init; } = "";
}

public sealed record ExportProgress(double Fraction, double FramesPerSecond, TimeSpan Remaining);

/// <summary>
/// FFmpeg decodes the raw recording -> worker threads composite each frame with Skia (zoom/pan crop, cursor,
/// ripples, badges) and convert it to NV12 -> one writer feeds the hardware encoder in order.
/// </summary>
public static class Exporter
{
    /// <summary>
    /// Exact-size reusable buffers. ArrayPool.Shared keeps only a few multi-megabyte arrays, so under parallel
    /// load it falls back to fresh 8 MB allocations and gen-2 garbage collections that serialize the workers.
    /// </summary>
    sealed class BufferPool(int size)
    {
        readonly System.Collections.Concurrent.ConcurrentBag<byte[]> _bag = new();
        public byte[] Rent() => _bag.TryTake(out var b) ? b : new byte[size];
        public void Return(byte[] b) => _bag.Add(b);
    }

    /// <summary>Timing breakdown of the last export (diagnostics).</summary>
    public static string LastStats { get; private set; } = "";

    public static async Task<List<string>> ExportAsync(Session s, ExportOptions o, IProgress<ExportProgress> progress, CancellationToken ct)
    {
        var scene = new Scene(s);
        var e = s.Edit;
        var tl = new EditTimeline(e, s.Duration);
        if (tl.Duration < 0.1) throw new InvalidOperationException("Nothing to export: everything is trimmed or cut.");
        double t0 = tl.Kept[0].Start, srcDur = tl.Kept[^1].End - t0, outDur = tl.Duration;
        int totalFrames = (int)Math.Round(outDur * o.Fps);
        int W = s.Width, H = s.Height, OW = o.Width & ~1, OH = o.Height & ~1;
        // Decoder sends compact NV12 (3 MB vs 8 MB per 1080p frame: 2-4x faster through the pipe);
        // workers expand it to BGRA in parallel.
        int inBytes = Nv12.FrameBytes(W, H), outBytes = Nv12.FrameBytes(OW, OH);

        // Cue files + effect tracks first (cheap, and the effect tracks may be mixed into the video).
        var cueOut = SoundCues.WriteAll(s, o.OutputPath);
        var files = cueOut.Files;

        // ---- decoder (covers first kept moment to last; cut frames are dropped by the reader) ----
        string decArgs = $"-hide_banner -v error -ss {FFmpeg.Num(t0)} -t {FFmpeg.Num(srcDur)} -i {FFmpeg.Q(s.VideoPath)} " +
                         $"-vf fps={o.Fps},format=nv12 -f rawvideo -pix_fmt nv12 pipe:1";
        using var dec = FFmpeg.Start(decArgs, redirectIn: false, redirectOut: true, out var decErr);

        // ---- encoder + audio mix ----
        var enc = new StringBuilder();
        enc.Append($"-hide_banner -v error -f rawvideo -pix_fmt nv12 -color_range tv -colorspace bt709 -video_size {OW}x{OH} -framerate {o.Fps} -i pipe:0 ");
        var fc = new List<string>();
        var mixIn = new List<string>();
        int inputIndex = 0;

        // kept ranges relative to the decoder start (t0)
        var keptRel = tl.Kept.Select(k => (k.Start - t0, k.End - t0)).ToList();

        void AddRecordedTrack(string? path, double offset, double volume, string name, string extra)
        {
            if (path == null || !File.Exists(path) || volume <= 0.001) return;
            double seek = t0 - offset;
            enc.Append(seek >= 0 ? $"-ss {FFmpeg.Num(seek)} " : $"-itsoffset {FFmpeg.Num(-seek)} ");
            enc.Append($"-i {FFmpeg.Q(path)} ");
            int idx = ++inputIndex;
            // pad the start with silence if the track begins late, then normalise format
            string pre = $"[{idx}:a]aresample=48000:async=1:first_pts=0,aformat=sample_fmts=fltp:channel_layouts=stereo";
            string post = $"{extra}volume={FFmpeg.Num(volume)}";
            if (keptRel.Count == 1)
            {
                fc.Add($"{pre},atrim=start={FFmpeg.Num(keptRel[0].Item1)}:end={FFmpeg.Num(keptRel[0].Item2)},asetpts=PTS-STARTPTS,{post}[{name}]");
            }
            else
            {
                // remove the cut ranges: split, trim each kept piece, join back together
                var parts = string.Concat(Enumerable.Range(0, keptRel.Count).Select(i => $"[{name}s{i}]"));
                fc.Add($"{pre},asplit={keptRel.Count}{parts}");
                for (int i = 0; i < keptRel.Count; i++)
                    fc.Add($"[{name}s{i}]atrim=start={FFmpeg.Num(keptRel[i].Item1)}:end={FFmpeg.Num(keptRel[i].Item2)},asetpts=PTS-STARTPTS[{name}k{i}]");
                fc.Add($"{string.Concat(Enumerable.Range(0, keptRel.Count).Select(i => $"[{name}k{i}]"))}concat=n={keptRel.Count}:v=0:a=1,{post}[{name}]");
            }
            mixIn.Add($"[{name}]");
        }

        void AddEffectTrack(string path, bool enabled, double volume, string name)
        {
            if (!enabled || volume <= 0.001) return;
            enc.Append($"-i {FFmpeg.Q(path)} ");
            int idx = ++inputIndex;
            fc.Add($"[{idx}:a]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,volume={FFmpeg.Num(volume)}[{name}]");
            mixIn.Add($"[{name}]");
        }

        string voice = e.CleanVoice ? "highpass=f=80,afftdn=nf=-25,loudnorm=I=-16:TP=-1.5:LRA=11,aresample=48000," : "";
        AddRecordedTrack(s.MicPath, s.MicOffset, e.MicVolume, "mic", voice);
        AddRecordedTrack(s.SystemAudioPath, s.SystemAudioOffset, e.SystemVolume, "sys", "");
        AddEffectTrack(cueOut.ClickWav, e.MixClicks, e.ClickVolume, "clk");
        AddEffectTrack(cueOut.WhooshWav, e.MixWhooshes, e.WhooshVolume, "whs");

        if (mixIn.Count > 0)
        {
            fc.Add(mixIn.Count == 1
                ? $"{mixIn[0]}alimiter=limit=0.95:level=false[aout]"
                : $"{string.Concat(mixIn)}amix=inputs={mixIn.Count}:duration=longest:normalize=0,alimiter=limit=0.95:level=false[aout]");
            enc.Append($"-filter_complex \"{string.Join(";", fc)}\" -map 0:v -map [aout] -c:a aac -b:a 192k ");
        }
        else enc.Append("-map 0:v -an ");
        enc.Append($"{FFmpeg.ExportVideoArgs(o.Quality, o.Fps, inputIsNv12: true)} -t {FFmpeg.Num(outDur)} -movflags +faststart -y {FFmpeg.Q(o.OutputPath)}");
        using var encP = FFmpeg.Start(enc.ToString(), redirectIn: true, redirectOut: false, out var encErr);

        using var reg = ct.Register(() => { TryKill(dec); TryKill(encP); });

        var srcPool = new BufferPool(inBytes);
        var srcBgraPool = new BufferPool(W * H * 4);
        var bgraPool = new BufferPool(OW * OH * 4);
        var nv12Pool = new BufferPool(outBytes);

        var outRect = SKRect.Create(0, 0, OW, OH);
        var videoRect = OverlayRenderer.VideoRect(outRect, e.Frame);
        float radius = OverlayRenderer.CornerRadius(videoRect, e.Frame);

        int workers = Math.Clamp(Environment.ProcessorCount - 1, 1, 8);
        var channel = Channel.CreateBounded<Task<byte[]>>(new BoundedChannelOptions(workers * 2) { SingleReader = true, SingleWriter = true });

        // reader: decode frames and start compositing them in parallel, in order
        var reader = Task.Run(async () =>
        {
            try
            {
                var stdout = dec.StandardOutput.BaseStream;
                for (int i = 0; ; i++)
                {
                    var frame = srcPool.Rent();
                    if (!await ReadExactlyAsync(stdout, frame, inBytes, ct)) { srcPool.Return(frame); break; }
                    // frames inside a cut are simply dropped
                    if (!tl.IsKept(t0 + (i + 0.5) / o.Fps)) { srcPool.Return(frame); continue; }
                    int idx = i;
                    var job = Task.Run(() =>
                    {
                        try { return Composite(scene, frame, idx, W, H, OW, OH, t0, o.Fps, outRect, videoRect, radius, e, srcBgraPool, bgraPool, nv12Pool); }
                        finally { srcPool.Return(frame); }
                    }, ct);
                    await channel.Writer.WriteAsync(job, ct);
                }
            }
            finally { channel.Writer.TryComplete(); }
        }, ct);

        // writer: feed the encoder in order
        var sw = Stopwatch.StartNew();
        var swStage = new Stopwatch();
        double waitJob = 0, writeMs = 0, firstFrame = -1;
        var stdin = encP.StandardInput.BaseStream;
        int written = 0;
        try
        {
            await foreach (var job in channel.Reader.ReadAllAsync(ct))
            {
                swStage.Restart();
                var buf = await job;
                waitJob += swStage.Elapsed.TotalMilliseconds;
                if (firstFrame < 0) firstFrame = sw.Elapsed.TotalMilliseconds;
                try
                {
                    swStage.Restart();
                    await stdin.WriteAsync(buf.AsMemory(0, outBytes), ct);
                    writeMs += swStage.Elapsed.TotalMilliseconds;
                }
                finally { nv12Pool.Return(buf); }
                written++;
                if (written % 10 == 0 || written == totalFrames)
                {
                    double fps = written / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                    double frac = Math.Min(1, written / (double)Math.Max(1, totalFrames));
                    progress.Report(new ExportProgress(frac, fps, TimeSpan.FromSeconds(Math.Max(0, totalFrames - written) / Math.Max(0.1, fps))));
                }
            }
            await reader;
            LastStats = $"first frame after {firstFrame:0}ms, {written} frames in {sw.Elapsed.TotalMilliseconds:0}ms, " +
                        $"waiting for workers {waitJob:0}ms, pipe write {writeMs:0}ms, workers={workers}";
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (IOException ex)
        {
            // Broken pipe = one of the FFmpeg processes died; surface its own error message.
            TryKill(dec); TryKill(encP);
            await Task.Delay(200, CancellationToken.None);
            throw new IOException($"Rendering failed.\nEncoder: {encErr}\nDecoder: {decErr}", ex);
        }
        finally
        {
            try { stdin.Close(); } catch { }
            if (ct.IsCancellationRequested) { TryKill(dec); TryKill(encP); }
        }

        await encP.WaitForExitAsync(ct);
        await dec.WaitForExitAsync(ct);
        if (encP.ExitCode != 0) throw new IOException("Encoding failed:\n" + encErr);
        if (written == 0) throw new IOException("No frames were decoded:\n" + decErr);

        files.Insert(0, o.OutputPath);
        return files;
    }

    /// <returns>An NV12 frame rented from nv12Pool (caller returns it).</returns>
    static unsafe byte[] Composite(Scene scene, byte[] srcNv12, int idx, int W, int H, int OW, int OH, double t0, int fps,
                                   SKRect outRect, SKRect videoRect, float radius, EditSettings e,
                                   BufferPool srcBgraPool, BufferPool bgraPool, BufferPool nv12Pool)
    {
        var fs = scene.Evaluate(t0 + idx / (double)fps);
        int bgraBytes = OW * OH * 4;
        var src = srcBgraPool.Rent();
        var bgra = bgraPool.Rent();
        var nv12 = nv12Pool.Rent();
        try
        {
            var outInfo = new SKImageInfo(OW, OH, SKColorType.Bgra8888, SKAlphaType.Premul);
            var srcInfo = new SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Opaque);
            fixed (byte* pIn = srcNv12)
            fixed (byte* pSrc = src)
            fixed (byte* pDst = bgra)
            fixed (byte* pNv = nv12)
            {
                // camera motion during the shutter, in output pixels (largest corner displacement)
                double scale = videoRect.Width / fs.ViewW;
                double dx = fs.PrevViewX - fs.ViewX, dy = fs.PrevViewY - fs.ViewY, dw = fs.PrevViewW - fs.ViewW, dh = fs.PrevViewH - fs.ViewH;
                double camShift = Math.Max(Math.Max(Math.Abs(dx), Math.Abs(dy)), Math.Max(Math.Abs(dx + dw), Math.Abs(dy + dh))) * scale;
                int blurSamples = e.MotionBlur > 0.01 && camShift > 1.5 ? Math.Clamp((int)Math.Ceiling(camShift / 1.5), 2, 8) : 1;
                bool identity0 = e.Frame == FrameStyle.None && OW == W && OH == H && Math.Abs(fs.Zoom - 1) < 0.0005 && blurSamples == 1;
                // identity frames can expand straight into the output buffer
                Nv12.ToBgra(pIn, W, H, identity0 ? pDst : pSrc, W * 4);
                bool identity = identity0;
                // hide blur regions in the source pixels, before the camera crops, scales or motion-blurs them
                double time = t0 + idx / (double)fps;
                foreach (var region in e.Blurs)
                    if (region.IsActive(time, scene.Session.Duration))
                        RegionEffects.Apply(identity0 ? pDst : pSrc, W, H, W * 4, region, W, H);

                using (var surface = SKSurface.Create(outInfo, (IntPtr)pDst, OW * 4))
                {
                    var c = surface.Canvas;
                    if (!identity)
                    {
                        using var img = SKImage.FromPixels(srcInfo, (IntPtr)pSrc, W * 4);
                        if (e.Frame == FrameStyle.Padded)
                        {
                            OverlayRenderer.DrawBackground(c, outRect, videoRect, radius);
                            c.Save();
                            c.ClipRoundRect(new SKRoundRect(videoRect, radius), SKClipOperation.Intersect, true);
                        }
                        else c.Clear(SKColors.Black);

                        // Bilinear: ~9x faster than bicubic on CPU (8 ms vs 73 ms per 1080p frame), near-identical in motion.
                        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
                        if (blurSamples == 1)
                        {
                            var srcRect = SKRect.Create((float)fs.ViewX, (float)fs.ViewY, (float)fs.ViewW, (float)fs.ViewH);
                            c.DrawImage(img, srcRect, videoRect, sampling, null);
                        }
                        else
                        {
                            // Camera motion blur: average sub-frames across the shutter. Drawing sample i at
                            // opacity 1/(i+1) over the previous ones yields an exact running average.
                            using var paint = new SKPaint();
                            for (int sIdx = 0; sIdx < blurSamples; sIdx++)
                            {
                                double q = sIdx / (double)(blurSamples - 1);   // 0 = shutter open ... 1 = now
                                var r = SKRect.Create((float)(fs.PrevViewX - dx * q), (float)(fs.PrevViewY - dy * q),
                                                      (float)(fs.PrevViewW - dw * q), (float)(fs.PrevViewH - dh * q));
                                paint.Color = SKColors.White.WithAlpha((byte)Math.Round(255.0 / (sIdx + 1)));
                                c.DrawImage(img, r, videoRect, sampling, paint);
                            }
                        }
                        if (e.Frame == FrameStyle.Padded) c.Restore();
                    }
                    OverlayRenderer.Draw(c, fs, e, videoRect);
                    c.Flush();
                }
                Nv12.FromBgra(pDst, OW * 4, OW, OH, pNv);
            }
            return nv12;
        }
        catch
        {
            nv12Pool.Return(nv12);
            throw;
        }
        finally
        {
            bgraPool.Return(bgra);
            srcBgraPool.Return(src);
        }
    }

    static async Task<bool> ReadExactlyAsync(Stream s, byte[] buf, int count, CancellationToken ct)
    {
        int read = 0;
        while (read < count)
        {
            int n = await s.ReadAsync(buf.AsMemory(read, count - read), ct);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }

    static void TryKill(Process p) { try { if (!p.HasExited) p.Kill(true); } catch { } }
}
