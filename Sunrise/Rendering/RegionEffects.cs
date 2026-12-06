using Sunrise.Model;

namespace Sunrise.Rendering;

/// <summary>
/// Blur / pixelate / solid cover for a region of the recorded screen. The same code runs on the export frames
/// and on the grabbed preview frames, and it works on the SOURCE pixels (before the camera zooms), so a region
/// stays on the same content at any zoom level.
/// </summary>
internal static unsafe class RegionEffects
{
    /// <summary>Cover colour of the solid style (B, G, R).</summary>
    static readonly byte[] Solid = { 0x1F, 0x18, 0x14 };

    // Sizes are in source pixels of a 1080p screen and scale with the screen, so 4K looks the same.
    static double Unit(int srcH) => Math.Max(0.5, srcH / 1080.0);
    static double Sigma(BlurRegion r, int srcH) => (4 + 44 * Math.Clamp(r.Strength, 0, 1)) * Unit(srcH);
    static double Block(BlurRegion r, int srcH) => (8 + 56 * Math.Clamp(r.Strength, 0, 1)) * Unit(srcH);
    static double Feather(BlurRegion r, int srcH) => Math.Clamp(r.Feather, 0, 1) * 48 * Unit(srcH);

    /// <summary>The part of the screen (source pixels) that can change: the box plus its soft edge.</summary>
    public static (int X, int Y, int W, int H) Area(BlurRegion r, int srcW, int srcH)
    {
        if (r.Outside) return (0, 0, srcW, srcH);
        double f = Feather(r, srcH);
        int x0 = Math.Clamp((int)Math.Floor(r.X - f), 0, srcW), y0 = Math.Clamp((int)Math.Floor(r.Y - f), 0, srcH);
        int x1 = Math.Clamp((int)Math.Ceiling(r.X + r.W + f), x0, srcW), y1 = Math.Clamp((int)Math.Ceiling(r.Y + r.H + f), y0, srcH);
        return (x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>
    /// Applies a region to a BGRA buffer showing the source rectangle that starts at (originX, originY),
    /// at `scale` buffer pixels per source pixel (export: 0, 0, 1).
    /// patch = false: blends into the buffer. patch = true: turns the buffer into a premultiplied overlay that is
    /// transparent where the region has no effect (preview).
    /// </summary>
    public static void Apply(byte* px, int w, int h, int stride, BlurRegion r, int srcW, int srcH,
                             double scale = 1, double originX = 0, double originY = 0, bool patch = false)
    {
        if (w <= 0 || h <= 0) return;
        double rx0 = (r.X - originX) * scale, ry0 = (r.Y - originY) * scale;
        double rx1 = rx0 + r.W * scale, ry1 = ry0 + r.H * scale;
        double feather = Feather(r, srcH) * scale;

        // pixels whose value can change
        int ax0 = 0, ay0 = 0, ax1 = w, ay1 = h;
        if (!r.Outside)
        {
            ax0 = Math.Clamp((int)Math.Floor(rx0 - feather), 0, w); ax1 = Math.Clamp((int)Math.Ceiling(rx1 + feather), ax0, w);
            ay0 = Math.Clamp((int)Math.Floor(ry0 - feather), 0, h); ay1 = Math.Clamp((int)Math.Ceiling(ry1 + feather), ay0, h);
        }
        if (ax1 <= ax0 || ay1 <= ay0)
        {
            if (patch) for (int y = 0; y < h; y++) new Span<byte>(px + (long)y * stride, w * 4).Clear();
            return;
        }

        // effect pixels for the area (plus a margin the blur / block average reads from)
        byte[]? fx = null;
        int ex0 = 0, ey0 = 0, ew = 0, eh = 0;
        if (r.Style != BlurStyle.Solid)
        {
            double block = Math.Max(2, Block(r, srcH) * scale), sigma = Math.Max(0.6, Sigma(r, srcH) * scale);
            int margin = (int)Math.Ceiling(r.Style == BlurStyle.Blur ? sigma * 3 : block);
            ex0 = Math.Max(0, ax0 - margin); ey0 = Math.Max(0, ay0 - margin);
            ew = Math.Min(w, ax1 + margin) - ex0; eh = Math.Min(h, ay1 + margin) - ey0;
            fx = new byte[ew * eh * 4];
            fixed (byte* d = fx)
                for (int y = 0; y < eh; y++)
                    Buffer.MemoryCopy(px + (long)(ey0 + y) * stride + ex0 * 4, d + (long)y * ew * 4, ew * 4, ew * 4);
            if (r.Style == BlurStyle.Blur) Blur(fx, ew, eh, sigma);
            else Pixelate(fx, ew, eh, block, rx0 - ex0, ry0 - ey0);   // grid anchored to the region, so it never crawls
        }

        double cx = (rx0 + rx1) / 2, cy = (ry0 + ry1) / 2;
        double a = Math.Max(0.5, (rx1 - rx0) / 2), b = Math.Max(0.5, (ry1 - ry0) / 2);
        for (int y = patch ? 0 : ay0; y < (patch ? h : ay1); y++)
        {
            byte* row = px + (long)y * stride;
            for (int x = patch ? 0 : ax0; x < (patch ? w : ax1); x++)
            {
                double m = 0;
                if (x >= ax0 && x < ax1 && y >= ay0 && y < ay1)
                {
                    // distance outside the shape, in buffer pixels (0 inside)
                    double dist;
                    if (r.Ellipse)
                    {
                        double qx = (x + 0.5 - cx) / a, qy = (y + 0.5 - cy) / b;
                        dist = Math.Max(0, (Math.Sqrt(qx * qx + qy * qy) - 1) * Math.Min(a, b));
                    }
                    else
                    {
                        double dx = Math.Max(0, Math.Max(rx0 - x - 0.5, x + 0.5 - rx1));
                        double dy = Math.Max(0, Math.Max(ry0 - y - 0.5, y + 0.5 - ry1));
                        dist = Math.Sqrt(dx * dx + dy * dy);
                    }
                    m = feather > 0.5 ? Math.Clamp(1 - dist / feather, 0, 1) : dist <= 0 ? 1 : 0;
                    if (r.Outside) m = 1 - m;
                }

                int mi = (int)(m * 256);
                byte* p = row + x * 4;
                if (mi <= 0) { if (patch) *(uint*)p = 0; continue; }

                byte eb, eg, er;
                if (fx == null) { eb = Solid[0]; eg = Solid[1]; er = Solid[2]; }
                else
                {
                    int o = ((y - ey0) * ew + (x - ex0)) * 4;
                    eb = fx[o]; eg = fx[o + 1]; er = fx[o + 2];
                }

                if (patch)
                {
                    p[0] = (byte)(eb * mi >> 8); p[1] = (byte)(eg * mi >> 8); p[2] = (byte)(er * mi >> 8);
                    p[3] = (byte)(255 * mi >> 8);
                }
                else
                {
                    p[0] = (byte)(p[0] + ((eb - p[0]) * mi >> 8));
                    p[1] = (byte)(p[1] + ((eg - p[1]) * mi >> 8));
                    p[2] = (byte)(p[2] + ((er - p[2]) * mi >> 8));
                }
            }
        }
    }

    /// <summary>A strong blur loses all fine detail anyway, so it is computed on a reduced copy (many times faster).</summary>
    static void Blur(byte[] img, int w, int h, double sigma)
    {
        int f = Math.Clamp((int)(sigma / 5), 1, 8);
        if (f == 1) { GaussianBlur(img, w, h, sigma); return; }
        int sw = (w + f - 1) / f, sh = (h + f - 1) / f;
        var small = new byte[sw * sh * 4];
        for (int y = 0; y < sh; y++)
            for (int x = 0; x < sw; x++)
            {
                int x1 = Math.Min(w, (x + 1) * f), y1 = Math.Min(h, (y + 1) * f), s0 = 0, s1 = 0, s2 = 0, n = 0;
                for (int j = y * f; j < y1; j++)
                    for (int i = x * f; i < x1; i++, n++)
                    {
                        int o = (j * w + i) * 4;
                        s0 += img[o]; s1 += img[o + 1]; s2 += img[o + 2];
                    }
                int d = (y * sw + x) * 4;
                small[d] = (byte)(s0 / n); small[d + 1] = (byte)(s1 / n); small[d + 2] = (byte)(s2 / n);
            }
        GaussianBlur(small, sw, sh, sigma / f);

        // enlarge again, bilinear (weights in 1/256)
        var left = new int[w]; var right = new int[w]; var wx = new int[w];
        for (int x = 0; x < w; x++)
        {
            double u = Math.Clamp((x + 0.5) / f - 0.5, 0, sw - 1);
            left[x] = (int)u; right[x] = Math.Min(sw - 1, left[x] + 1); wx[x] = (int)((u - left[x]) * 256);
        }
        for (int y = 0; y < h; y++)
        {
            double v = Math.Clamp((y + 0.5) / f - 0.5, 0, sh - 1);
            int top = (int)v, bottom = Math.Min(sh - 1, top + 1), wy = (int)((v - top) * 256);
            for (int x = 0; x < w; x++)
            {
                int a = (top * sw + left[x]) * 4, b = (top * sw + right[x]) * 4;
                int c = (bottom * sw + left[x]) * 4, d = (bottom * sw + right[x]) * 4, o = (y * w + x) * 4;
                for (int k = 0; k < 3; k++)
                {
                    int t = small[a + k] * (256 - wx[x]) + small[b + k] * wx[x];
                    int u2 = small[c + k] * (256 - wx[x]) + small[d + k] * wx[x];
                    img[o + k] = (byte)((t * (256 - wy) + u2 * wy) >> 16);
                }
            }
        }
    }

    /// <summary>Three box blurs approximate a Gaussian; edge pixels are repeated so borders don't fade.</summary>
    static void GaussianBlur(byte[] img, int w, int h, double sigma)
    {
        int radius = Math.Max(1, (int)Math.Round((Math.Sqrt(4 * sigma * sigma + 1) - 1) / 2));
        var tmp = new byte[img.Length];
        for (int pass = 0; pass < 3; pass++)
        {
            Box(img, tmp, h, w, radius, 4, w * 4);       // rows
            Box(tmp, img, w, h, radius, w * 4, 4);       // columns
        }
    }

    /// <summary>One running-average pass over `lines` lines of `len` pixels.</summary>
    static void Box(byte[] src, byte[] dst, int lines, int len, int radius, int step, int lineStep)
    {
        int size = radius * 2 + 1;
        long mul = (1L << 24) / size;
        for (int line = 0; line < lines; line++)
        {
            int start = line * lineStep;
            for (int c = 0; c < 3; c++)
            {
                int o = start + c, sum = 0;
                for (int i = -radius; i <= radius; i++) sum += src[o + Math.Clamp(i, 0, len - 1) * step];
                for (int i = 0; i < len; i++)
                {
                    dst[o + i * step] = (byte)((sum * mul + (1 << 23)) >> 24);
                    sum += src[o + Math.Min(i + radius + 1, len - 1) * step] - src[o + Math.Max(i - radius, 0) * step];
                }
            }
        }
    }

    static void Pixelate(byte[] img, int w, int h, double block, double gridX, double gridY)
    {
        double firstX = gridX - Math.Ceiling(gridX / block) * block, firstY = gridY - Math.Ceiling(gridY / block) * block;
        for (double by = firstY; by < h; by += block)
        {
            int y0 = Math.Max(0, (int)Math.Round(by)), y1 = Math.Min(h, (int)Math.Round(by + block));
            if (y1 <= y0) continue;
            for (double bx = firstX; bx < w; bx += block)
            {
                int x0 = Math.Max(0, (int)Math.Round(bx)), x1 = Math.Min(w, (int)Math.Round(bx + block));
                if (x1 <= x0) continue;
                long s0 = 0, s1 = 0, s2 = 0;
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        int o = (y * w + x) * 4;
                        s0 += img[o]; s1 += img[o + 1]; s2 += img[o + 2];
                    }
                int n = (y1 - y0) * (x1 - x0);
                byte c0 = (byte)(s0 / n), c1 = (byte)(s1 / n), c2 = (byte)(s2 / n);
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        int o = (y * w + x) * 4;
                        img[o] = c0; img[o + 1] = c1; img[o + 2] = c2;
                    }
            }
        }
    }
}
