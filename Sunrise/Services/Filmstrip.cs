using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sunrise.Model;

namespace Sunrise.Services;

/// <summary>
/// Thumbnails along the video for the timeline's video lane, made once per project with FFmpeg and cached as one
/// sprite image (filmstrip.jpg). Only keyframes are decoded (one per second in a recording), so it's quick even for
/// long recordings.
/// </summary>
internal static class Filmstrip
{
    const int TileH = 160; // pixels: sharp on the tallest video lane (110 px) at 150 % display scaling

    public sealed record Strip(ImageSource[] Tiles, double Interval);

    static string PathOf(Session s) => Path.Combine(s.Folder, "filmstrip.jpg");

    static int TileW(Session s) => Math.Max(2, (int)Math.Round(TileH * s.Width / (double)Math.Max(1, s.Height) / 2) * 2);

    static bool HasTileHeight(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelHeight == TileH;
        }
        catch { return false; }
    }

    public static Task<Strip?> LoadAsync(Session s) => Task.Run(() =>
    {
        try
        {
            var path = PathOf(s);
            if (File.Exists(path) && !HasTileHeight(path)) File.Delete(path); // made by an older version at another size
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                if (FFmpeg.ExePath == null) return null;
                int n = Math.Clamp((int)Math.Round(s.Duration / 1.5), 6, 160);
                var tmp = path + ".tmp.jpg";
                var p = FFmpeg.Start($"-hide_banner -v error -skip_frame nokey -i {FFmpeg.Q(s.VideoPath)} " +
                                     $"-vf fps={FFmpeg.Num(n / Math.Max(0.1, s.Duration))},scale={TileW(s)}:{TileH},tile={n}x1 " +
                                     $"-frames:v 1 -q:v 4 -y {FFmpeg.Q(tmp)}", false, false, out _);
                if (!p.WaitForExit(120_000)) { try { p.Kill(); } catch { } return null; }
                if (!File.Exists(tmp)) return null;
                File.Move(tmp, path, true);
            }
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.UriSource = new Uri(path);
            img.EndInit();
            img.Freeze();
            int tw = TileW(s), count = img.PixelWidth / tw;
            if (count < 1) return null;
            var tiles = new ImageSource[count];
            for (int i = 0; i < count; i++)
            {
                var c = new CroppedBitmap(img, new System.Windows.Int32Rect(i * tw, 0, tw, Math.Min(TileH, img.PixelHeight)));
                c.Freeze();
                tiles[i] = c;
            }
            return new Strip(tiles, s.Duration / count);
        }
        catch { return null; } // the filmstrip is cosmetic
    });
}
