using Sunrise.Model;
using SkiaSharp;

namespace Sunrise.Rendering;

/// <summary>
/// Draws the vector cursor, click ripples and shortcut badges. Used by BOTH the live preview and the
/// exporter, so what you preview is exactly what renders.
/// </summary>
public static class OverlayRenderer
{
    // ---------- layout (shared with the WPF preview) ----------

    public const float PaddingRatio = 0.065f;

    /// <summary>Where the screen video sits inside the output canvas.</summary>
    public static SKRect VideoRect(SKRect canvas, FrameStyle style)
    {
        if (style == FrameStyle.None) return canvas;
        float s = 1 - 2 * PaddingRatio;
        float w = canvas.Width * s, h = canvas.Height * s;
        return SKRect.Create(canvas.MidX - w / 2, canvas.MidY - h / 2, w, h);
    }

    public static float CornerRadius(SKRect video, FrameStyle style) => style == FrameStyle.None ? 0 : video.Height * 0.014f;

    public static readonly SKColor BgFrom = SKColor.Parse("#4F46E5"), BgTo = SKColor.Parse("#A855F7");

    public static void DrawBackground(SKCanvas c, SKRect canvas, SKRect video, float radius)
    {
        using var bg = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(canvas.Left, canvas.Top), new SKPoint(canvas.Right, canvas.Bottom),
                new[] { BgFrom, BgTo }, SKShaderTileMode.Clamp),
        };
        c.DrawRect(canvas, bg);
        using var shadow = new SKPaint
        {
            Color = new SKColor(0, 0, 0, 110),
            IsAntialias = true,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, video.Height * 0.02f),
        };
        var sr = video; sr.Offset(0, video.Height * 0.012f);
        c.DrawRoundRect(sr, radius, radius, shadow);
    }

    // ---------- cursor shapes (unit space, ~20 units tall, hotspot at origin) ----------

    static readonly SKPath ArrowPath = BuildArrow();
    static readonly SKPath HandPath = BuildHand();
    static readonly SKPath DoubleArrowPath = BuildDoubleArrow();
    static readonly SKPath MovePath = BuildMove();

    static SKPath BuildArrow()
    {
        var p = new SKPath();
        p.MoveTo(0, 0); p.LineTo(0, 16.6f); p.LineTo(4.1f, 12.9f); p.LineTo(6.9f, 19.3f);
        p.LineTo(9.7f, 18.1f); p.LineTo(7.0f, 11.9f); p.LineTo(12.2f, 11.9f); p.Close();
        return p;
    }

    static SKPath BuildHand()
    {
        SKPath RR(float x, float y, float w, float h, float r) { var q = new SKPath(); q.AddRoundRect(SKRect.Create(x, y, w, h), r, r); return q; }
        var p = RR(4.6f, 0, 4.2f, 12, 2.1f);
        foreach (var part in new[] { RR(1.2f, 8.6f, 15.2f, 11.4f, 4.6f), RR(8.2f, 5.8f, 3.8f, 7, 1.9f), RR(11.6f, 6.8f, 3.6f, 6, 1.8f), RR(0, 10.5f, 4, 6.5f, 2) })
            p = p.Op(part, SKPathOp.Union) ?? p;
        p.Transform(SKMatrix.CreateTranslation(-6.7f, -0.2f));
        return p;
    }

    static SKPath BuildDoubleArrow()
    {
        var p = new SKPath();
        p.MoveTo(-10, 0); p.LineTo(-5.5f, -4.5f); p.LineTo(-5.5f, -1.6f); p.LineTo(5.5f, -1.6f); p.LineTo(5.5f, -4.5f);
        p.LineTo(10, 0); p.LineTo(5.5f, 4.5f); p.LineTo(5.5f, 1.6f); p.LineTo(-5.5f, 1.6f); p.LineTo(-5.5f, 4.5f); p.Close();
        return p;
    }

    static SKPath BuildMove()
    {
        var v = new SKPath(DoubleArrowPath);
        v.Transform(SKMatrix.CreateRotationDegrees(90));
        return DoubleArrowPath.Op(v, SKPathOp.Union) ?? DoubleArrowPath;
    }

    static readonly SKTypeface KeyFont = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;

    // ---------- drawing ----------

    public static void Draw(SKCanvas c, FrameState f, EditSettings e, SKRect video)
    {
        float sx = video.Width / (float)f.ViewW;
        SKPoint Map(double x, double y) => new(video.Left + (float)((x - f.ViewX) * sx), video.Top + (float)((y - f.ViewY) * sx));
        float u = video.Height / 1080f;   // UI scale relative to a 1080p canvas
        float radius = CornerRadius(video, e.Frame);

        c.Save();
        if (radius > 0) c.ClipRoundRect(new SKRoundRect(video, radius), SKClipOperation.Intersect, true);
        else c.ClipRect(video);

        // click ripples
        foreach (var r in f.Ripples)
        {
            var p = Map(r.X, r.Y);
            double ease = 1 - Math.Pow(1 - r.Progress, 3);
            float rad = (float)(6 + 30 * ease) * u * (float)Math.Sqrt(e.CursorScale) * (float)Math.Sqrt(f.Zoom);
            byte alpha = (byte)(255 * (1 - r.Progress));
            var col = r.Button == ClickButton.Right ? SKColor.Parse("#F59E0B") : SKColor.Parse("#3B82F6");
            using var fill = new SKPaint { IsAntialias = true, Color = col.WithAlpha((byte)(alpha * 0.22)) };
            using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 3f * u, Color = col.WithAlpha((byte)(alpha * 0.95)) };
            c.DrawCircle(p, rad, fill);
            c.DrawCircle(p, rad, ring);
        }

        // cursor
        if (f.CursorAlpha > 0.01 && e.ShowCursor)
        {
            var p = Map(f.CursorX, f.CursorY);
            float size = 22f * u * (float)e.CursorScale * (float)(1 + (f.Zoom - 1) * 0.45) * (float)(1 - 0.14 * f.Press);
            byte alpha = (byte)(255 * Math.Clamp(f.CursorAlpha, 0, 1));
            float tilt = (float)f.CursorTilt;

            // motion blur: fading copies along the path the cursor travelled during the shutter
            var trail = Map(f.TrailX, f.TrailY);
            float dist = SKPoint.Distance(trail, p);
            if (e.MotionBlur > 0.01 && dist > 3 * u)
            {
                // Dense copies on a small layer, softened slightly so they read as one smooth smear, not stripes.
                int n = Math.Clamp((int)(dist / (1.2f * u)), 3, 28);
                var bounds = new SKRect(Math.Min(trail.X, p.X), Math.Min(trail.Y, p.Y), Math.Max(trail.X, p.X), Math.Max(trail.Y, p.Y));
                bounds.Inflate(size * 2, size * 2);
                float soft = Math.Min(dist / n, 4 * u) * 0.8f + 0.6f * u;
                using var layerPaint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(soft, soft) };
                c.SaveLayer(bounds, layerPaint);
                for (int i = 0; i < n; i++)
                {
                    float q = i / (float)n;                       // 0 = trail start ... 1 = current position
                    var gp = new SKPoint(trail.X + (p.X - trail.X) * q, trail.Y + (p.Y - trail.Y) * q);
                    byte ga = (byte)Math.Min(255, alpha * (0.15f + 0.85f * q) * 2.2f / n);
                    if (ga > 1) DrawCursor(c, f.Cursor, gp, size / 20f, ga, tilt, shadow: false);
                }
                c.Restore();
            }
            DrawCursor(c, f.Cursor, p, size / 20f, alpha, tilt);
        }
        c.Restore();

        // shortcut badge
        if (f.KeyLabel != null && f.KeyAlpha > 0.01)
        {
            string text = f.KeyLabel.Replace("+", "  +  ");
            using var font = new SKFont(KeyFont, 30 * u);
            float tw = font.MeasureText(text);
            float padX = 22 * u, h = 58 * u;
            float rise = (float)(1 - Math.Min(1, f.KeyAlpha)) * 10 * u;
            var box = SKRect.Create(video.MidX - tw / 2 - padX, video.Bottom - 90 * u - h + rise, tw + padX * 2, h);
            byte a = (byte)(255 * f.KeyAlpha);
            using var bg = new SKPaint { IsAntialias = true, Color = new SKColor(18, 18, 22, (byte)(a * 0.88)) };
            using var border = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * u, Color = new SKColor(255, 255, 255, (byte)(a * 0.18)) };
            using var txt = new SKPaint { IsAntialias = true, Color = new SKColor(255, 255, 255, a) };
            c.DrawRoundRect(box, 14 * u, 14 * u, bg);
            c.DrawRoundRect(box, 14 * u, 14 * u, border);
            var metrics = font.Metrics;
            float baseline = box.MidY - (metrics.Ascent + metrics.Descent) / 2;
            c.DrawText(text, box.MidX, baseline, SKTextAlign.Center, font, txt);
        }
    }

    static void DrawCursor(SKCanvas c, CursorKind kind, SKPoint at, float k, byte alpha, float tiltDeg = 0, bool shadow = true)
    {
        c.Save();
        c.Translate(at.X, at.Y);
        if (Math.Abs(tiltDeg) > 0.05f) c.RotateDegrees(tiltDeg);   // rotate around the hotspot
        c.Scale(k);

        using var shadowFilter = shadow ? SKImageFilter.CreateDropShadow(0, 0.9f, 1.1f, 1.1f, new SKColor(0, 0, 0, (byte)(alpha * 0.45))) : null;
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };

        switch (kind)
        {
            case CursorKind.Hand:
                fill.Color = SKColors.White.WithAlpha(alpha); fill.ImageFilter = shadowFilter;
                stroke.Color = SKColors.Black.WithAlpha(alpha); stroke.StrokeWidth = 1.25f;
                c.DrawPath(HandPath, fill); c.DrawPath(HandPath, stroke);
                break;

            case CursorKind.IBeam:
            {
                using var ib = new SKPath();
                ib.MoveTo(-3.2f, -9.5f); ib.QuadTo(0, -9.5f, 0, -7.5f); ib.QuadTo(0, -9.5f, 3.2f, -9.5f);
                ib.MoveTo(0, -7.5f); ib.LineTo(0, 7.5f);
                ib.MoveTo(-3.2f, 9.5f); ib.QuadTo(0, 9.5f, 0, 7.5f); ib.QuadTo(0, 9.5f, 3.2f, 9.5f);
                stroke.Color = SKColors.White.WithAlpha(alpha); stroke.StrokeWidth = 3.6f; stroke.ImageFilter = shadowFilter;
                c.DrawPath(ib, stroke);
                stroke.ImageFilter = null; stroke.Color = SKColors.Black.WithAlpha(alpha); stroke.StrokeWidth = 1.5f;
                c.DrawPath(ib, stroke);
                break;
            }

            case CursorKind.SizeWE: case CursorKind.SizeNS: case CursorKind.SizeNWSE: case CursorKind.SizeNESW: case CursorKind.SizeAll:
            {
                var path = kind == CursorKind.SizeAll ? MovePath : DoubleArrowPath;
                float deg = kind switch { CursorKind.SizeNS => 90, CursorKind.SizeNWSE => 45, CursorKind.SizeNESW => -45, _ => 0 };
                c.RotateDegrees(deg);
                fill.Color = SKColors.Black.WithAlpha(alpha); fill.ImageFilter = shadowFilter;
                stroke.Color = SKColors.White.WithAlpha(alpha); stroke.StrokeWidth = 1.3f;
                c.DrawPath(path, stroke); c.DrawPath(path, fill);
                stroke.StrokeWidth = 1.3f; c.DrawPath(path, stroke);
                break;
            }

            case CursorKind.Cross:
                stroke.Color = SKColors.White.WithAlpha(alpha); stroke.StrokeWidth = 3.4f;
                c.DrawLine(-9, 0, 9, 0, stroke); c.DrawLine(0, -9, 0, 9, stroke);
                stroke.Color = SKColors.Black.WithAlpha(alpha); stroke.StrokeWidth = 1.4f;
                c.DrawLine(-9, 0, 9, 0, stroke); c.DrawLine(0, -9, 0, 9, stroke);
                break;

            default: // Arrow, Wait, No -> modern arrow
                fill.Color = SKColors.Black.WithAlpha(alpha); fill.ImageFilter = shadowFilter;
                stroke.Color = SKColors.White.WithAlpha(alpha); stroke.StrokeWidth = 1.5f;
                c.DrawPath(ArrowPath, fill); c.DrawPath(ArrowPath, stroke);
                if (kind == CursorKind.Wait)
                {
                    using var spin = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2, Color = SKColor.Parse("#3B82F6").WithAlpha(alpha), StrokeCap = SKStrokeCap.Round };
                    c.DrawArc(SKRect.Create(10, 14, 8, 8), 0, 270, false, spin);
                }
                break;
        }
        c.Restore();
    }
}
