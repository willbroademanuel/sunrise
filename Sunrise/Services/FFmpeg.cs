using System.Diagnostics;
using System.IO;
using System.Text;

namespace Sunrise.Services;

public enum ExportQuality { Standard, High, Maximum }

internal static class FFmpeg
{
    public static string? ExePath { get; private set; }
    /// <summary>Best working H.264 encoder on this PC (hardware first, libx264 fallback).</summary>
    public static string Encoder { get; private set; } = "libx264";

    public static string EncoderDisplayName => Encoder switch
    {
        "h264_nvenc" => "NVIDIA NVENC",
        "h264_qsv" => "Intel Quick Sync",
        "h264_amf" => "AMD AMF",
        "h264_mf" => "Windows Media Foundation (hardware)",
        _ => "Software x264",
    };

    public static async Task InitAsync()
    {
        ExePath = Locate();
        if (ExePath == null) return;
        foreach (var enc in new[] { "h264_nvenc", "h264_qsv", "h264_amf", "h264_mf" })
        {
            if (await TestEncoderAsync(enc)) { Encoder = enc; return; }
        }
        Encoder = "libx264";
    }

    static string? Locate()
    {
        var candidates = new List<string> { Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe") };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir.Trim(), "ffmpeg.exe"));
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        candidates.Add(Path.Combine(local, "Microsoft", "WinGet", "Links", "ffmpeg.exe"));
        foreach (var c in candidates) if (File.Exists(c)) return c;

        var pkgs = Path.Combine(local, "Microsoft", "WinGet", "Packages");
        if (Directory.Exists(pkgs))
        {
            foreach (var d in Directory.GetDirectories(pkgs, "Gyan.FFmpeg*"))
            {
                var hit = Directory.GetFiles(d, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (hit != null) return hit;
            }
        }
        return null;
    }

    /// <summary>
    /// Installs the FFmpeg "essentials" build with winget (per user, no admin). It's a separate program under its own
    /// licence, so Sunrise doesn't ship it. Returns false with winget's last output line when it fails.
    /// </summary>
    public static async Task<(bool Ok, string Message)> InstallWithWingetAsync()
    {
        try
        {
            var psi = new ProcessStartInfo("winget",
                "install --id Gyan.FFmpeg.Essentials -e --silent --scope user --accept-source-agreements --accept-package-agreements --disable-interactivity")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            await p.WaitForExitAsync(cts.Token);
            var lines = ((await outTask) + "\n" + (await errTask)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Where(l => l.Any(char.IsLetter)).ToList();
            return (p.ExitCode == 0, lines.LastOrDefault() ?? $"winget exited with code {p.ExitCode}.");
        }
        catch (Exception ex)
        {
            return (false, "Windows Package Manager (winget) isn't available: " + ex.Message);
        }
    }

    static async Task<bool> TestEncoderAsync(string enc)
    {
        try
        {
            var p = Start($"-hide_banner -v error -f lavfi -i color=c=black:s=1280x720:r=30:d=0.5 -vf format=nv12 -c:v {enc} -f null -",
                          redirectIn: false, redirectOut: false, out _);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await p.WaitForExitAsync(cts.Token);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    public static Process Start(string args, bool redirectIn, bool redirectOut, out StringBuilder stderr)
    {
        if (ExePath == null) throw new InvalidOperationException("FFmpeg was not found. Install it with: winget install Gyan.FFmpeg.Essentials");
        var psi = new ProcessStartInfo(ExePath, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = redirectIn,
            RedirectStandardOutput = redirectOut,
            RedirectStandardError = true,
        };
        var p = new Process { StartInfo = psi };
        var err = new StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) { if (err.Length < 20000) err.AppendLine(e.Data); } };
        p.Start();
        p.BeginErrorReadLine();
        stderr = err;
        return p;
    }

    /// <summary>Converts BGRA input to properly tagged BT.709 video (avoids the washed-out colors many recorders produce).</summary>
    static string ColorArgs(string pixFmt) =>
        $"-vf scale=out_color_matrix=bt709:out_range=tv,format={pixFmt} -colorspace bt709 -color_primaries bt709 -color_trc bt709 -color_range tv";

    /// <summary>Input is already BT.709 limited-range NV12 (converted on the GPU): only tag it, no CPU conversion.</summary>
    const string Nv12Tags = "-colorspace bt709 -color_primaries bt709 -color_trc bt709 -color_range tv";

    /// <summary>Encoder arguments for the raw (intermediate) recording: fast, very high quality, 1 keyframe per second for scrubbing.</summary>
    public static string LiveVideoArgs(int fps, bool inputIsNv12)
    {
        string c(string pf) => inputIsNv12 ? Nv12Tags : ColorArgs(pf);
        return Encoder switch
        {
            "h264_nvenc" => $"{c("yuv420p")} -c:v h264_nvenc -preset p2 -rc vbr -cq 17 -b:v 0 -g {fps}",
            "h264_qsv" => $"{c("nv12")} -c:v h264_qsv -preset veryfast -global_quality 18 -g {fps}",
            "h264_amf" => $"{c("nv12")} -c:v h264_amf -quality speed -rc cqp -qp_i 17 -qp_p 19 -g {fps}",
            "h264_mf" => $"{c("nv12")} -c:v h264_mf -hw_encoding 1 -rate_control quality -quality 90 -g {fps}",
            _ => $"{c("yuv420p")} -c:v libx264 -preset ultrafast -crf 16 -g {fps}",
        };
    }

    public static string ExportVideoArgs(ExportQuality q, int fps, bool inputIsNv12)
    {
        string ColorArgs(string pf) => inputIsNv12 ? Nv12Tags : FFmpeg.ColorArgs(pf);
        int cq = q switch { ExportQuality.Standard => 23, ExportQuality.High => 19, _ => 16 };
        int crf = q switch { ExportQuality.Standard => 21, ExportQuality.High => 18, _ => 15 };
        int mfq = q switch { ExportQuality.Standard => 75, ExportQuality.High => 88, _ => 96 };
        int gop = fps * 2;
        return Encoder switch
        {
            "h264_nvenc" => $"{ColorArgs("yuv420p")} -c:v h264_nvenc -preset p6 -rc vbr -cq {cq} -b:v 0 -profile:v high -g {gop}",
            "h264_qsv" => $"{ColorArgs("nv12")} -c:v h264_qsv -preset slower -global_quality {cq} -profile:v high -g {gop}",
            "h264_amf" => $"{ColorArgs("nv12")} -c:v h264_amf -quality quality -rc cqp -qp_i {cq} -qp_p {cq + 2} -g {gop}",
            "h264_mf" => $"{ColorArgs("nv12")} -c:v h264_mf -hw_encoding 1 -rate_control quality -quality {mfq} -g {gop}",
            _ => $"{ColorArgs("yuv420p")} -c:v libx264 -preset medium -crf {crf} -profile:v high -g {gop}",
        };
    }

    public static string Q(string path) => "\"" + path.Replace("\"", "\\\"") + "\"";

    public static string Num(double v) => v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
}
