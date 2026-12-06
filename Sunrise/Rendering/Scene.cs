using Sunrise.Model;

namespace Sunrise.Rendering;

public struct Ripple
{
    public double X, Y, Progress;
    public ClickButton Button;
}

/// <summary>Everything needed to draw one output frame at time T (source-pixel coordinates).</summary>
public sealed class FrameState
{
    public double ViewX, ViewY, ViewW, ViewH, Zoom = 1;
    public double CursorX, CursorY, CursorAlpha, Press;
    /// <summary>Cursor lean in degrees (positive = clockwise), from horizontal movement.</summary>
    public double CursorTilt;
    /// <summary>Where the cursor was at the start of the shutter (motion-blur trail start).</summary>
    public double TrailX, TrailY;
    /// <summary>Camera view at the start of the shutter (for camera motion blur).</summary>
    public double PrevViewX, PrevViewY, PrevViewW, PrevViewH;
    public CursorKind Cursor;
    public readonly List<Ripple> Ripples = new();
    public string? KeyLabel;
    public double KeyAlpha;
}

/// <summary>
/// Pre-simulates the camera (zoom + pan) and the smoothed cursor once per frame using critically damped
/// springs, so playback/scrubbing/export all see exactly the same motion. Rebuild after any edit.
/// </summary>
public sealed class Scene
{
    readonly Session _s;
    double _fps;
    int _n;
    double[] _zoom = Array.Empty<double>(), _cx = Array.Empty<double>(), _cy = Array.Empty<double>();
    double[] _curX = Array.Empty<double>(), _curY = Array.Empty<double>(), _curA = Array.Empty<double>(), _tilt = Array.Empty<double>();
    CursorKind[] _kind = Array.Empty<CursorKind>();
    ClickEvent[] _downs = Array.Empty<ClickEvent>();
    double[] _downTimes = Array.Empty<double>();
    KeyEvent[] _shortcuts = Array.Empty<KeyEvent>();

    public Scene(Session s)
    {
        _s = s;
        Build();
    }

    public Session Session => _s;

    /// <summary>Implicit-Euler critically damped spring: smooth, never overshoots, stable at any dt.</summary>
    static void Spring(ref double x, ref double v, double target, double omega, double dt)
    {
        double f = 1 + 2 * dt * omega, oo = omega * omega, hoo = dt * oo, hhoo = dt * hoo;
        double detInv = 1.0 / (f + hhoo);
        double detX = f * x + dt * v + hhoo * target;
        double detV = v + hoo * (target - x);
        x = detX * detInv;
        v = detV * detInv;
    }

    public void Build()
    {
        var e = _s.Edit;
        _fps = _s.Fps;
        _n = Math.Max(1, _s.Cursor.Count);
        _zoom = new double[_n]; _cx = new double[_n]; _cy = new double[_n];
        _curX = new double[_n]; _curY = new double[_n]; _curA = new double[_n]; _tilt = new double[_n];
        _kind = new CursorKind[_n];

        double W = _s.Width, H = _s.Height, dt = 1.0 / _fps;
        double smoothOmega = 70 + (9 - 70) * Math.Clamp(e.CursorSmoothing, 0, 1);
        // Each zoom block may override the clip's camera (focus mode, speed); see CameraFor below.
        ZoomSegment? lastSeg = null;
        double velX = 0, velY = 0, velXv = 0, velYv = 0, prevY = 0;

        var segs = e.Zooms.OrderBy(z => z.Start).ToArray();
        int si = 0;

        // Base zoom outside zoom blocks: 1 (full screen), or a gentle follow zoom on the cursor.
        double baseZ = e.AutoFollow ? Math.Clamp(e.FollowLevel, 1, 3) : 1;
        double tiltAmt = Math.Clamp(e.CursorTilt, 0, 1);
        double x = 0, y = 0, vx = 0, vy = 0, lastRawX = 0, lastRawY = 0, lastMove = -100, prevX = 0;
        double tilt = 0, tiltV = 0;
        double z = baseZ, zv = 0, camX = W / 2, camY = H / 2, cvx = 0, cvy = 0, tcx = W / 2, tcy = H / 2, prevTz = 1;

        for (int i = 0; i < _n; i++)
        {
            double t = i / _fps;
            var cs = _s.Cursor.Count > 0 ? _s.Cursor[i] : new CursorSample { X = (float)(W / 2), Y = (float)(H / 2) };
            double rx = cs.X, ry = cs.Y;

            if (i == 0 || e.CursorSmoothing <= 0.01) { x = rx; y = ry; vx = vy = 0; }
            else { Spring(ref x, ref vx, rx, smoothOmega, dt); Spring(ref y, ref vy, ry, smoothOmega, dt); }

            if (i == 0 || Math.Abs(rx - lastRawX) + Math.Abs(ry - lastRawY) > 0.5) lastMove = t;
            lastRawX = rx; lastRawY = ry;

            double alpha = 1;
            if (e.HideIdleCursor)
            {
                double idle = t - lastMove;
                if (idle > 2.5) alpha = Math.Max(0, 1 - (idle - 2.5) / 0.35);
            }
            if (cs.C == CursorKind.Hidden || !e.ShowCursor) alpha = 0;

            // --- camera ---
            while (si < segs.Length && segs[si].End <= t) si++;
            var seg = si < segs.Length && segs[si].Start <= t ? segs[si] : null;
            double tz = seg != null ? Math.Max(1, seg.Level) : baseZ;
            if (seg != null) lastSeg = seg;
            // The block's camera applies inside it, and to its zoom-out afterwards (so it leaves at its own speed);
            // outside blocks (the gentle always-follow zoom) the clip's settings apply.
            var camSeg = seg ?? (z > baseZ + 0.01 ? lastSeg : null);
            var focus = camSeg?.FocusOr(e.Follow) ?? (e.Follow == CameraFollow.EdgePan ? ZoomFocus.EdgePan : ZoomFocus.Centered);
            double speed = Math.Clamp(camSeg?.Speed ?? e.ZoomSpeed, 0.25, 3);
            bool centered = focus == ZoomFocus.Centered;
            // a centred camera has to keep up with the cursor, so it pans faster (still a smooth, overshoot-free spring)
            double zOmega = 6.5 * speed, pOmega = (centered ? 11.0 : focus == ZoomFocus.Fixed ? 6.0 : 4.2) * speed;
            // A spring trails a moving target by ~2v/omega. Aiming ahead by half of that (from the cursor's smoothed
            // velocity) keeps a moving cursor near the middle, while stops still settle without a bounce.
            double lead = centered ? 1.4 / pOmega : 0;

            bool fixedHere = seg != null && focus == ZoomFocus.Fixed;
            double aimX = fixedHere ? seg!.FocusX : x, aimY = fixedHere ? seg!.FocusY : y;
            if (i == 0 && tz > 1) { tcx = camX = aimX; tcy = camY = aimY; }
            if (tz > 1 && prevTz <= 1) { tcx = aimX; tcy = aimY; }   // zoom in toward the cursor (or the fixed framing)
            prevTz = tz;

            Spring(ref z, ref zv, tz, zOmega, dt);
            if (z < 1) { z = 1; zv = 0; }

            if (tz > 1)
            {
                double hw = W / 2 / tz, hh = H / 2 / tz;
                if (fixedHere)
                {
                    // Fixed framing: the camera holds the chosen view, whatever the cursor does.
                    tcx = seg!.FocusX;
                    tcy = seg.FocusY;
                }
                else if (centered)
                {
                    // Cursor tracking: aim the camera at (slightly ahead of) the cursor so it stays the focus point
                    // in the middle. Near the screen's edges the view stops at the edge, so it moves off-centre there.
                    tcx = x + velX * lead;
                    tcy = y + velY * lead;
                }
                else
                {
                    // Dead zone: the camera only pans once the cursor leaves the inner part of the view.
                    double dzw = hw * 0.45, dzh = hh * 0.45;
                    if (x > tcx + dzw) tcx = x - dzw; else if (x < tcx - dzw) tcx = x + dzw;
                    if (y > tcy + dzh) tcy = y - dzh; else if (y < tcy - dzh) tcy = y + dzh;
                }
                tcx = Math.Clamp(tcx, hw, W - hw);
                tcy = Math.Clamp(tcy, hh, H - hh);
            }
            else { tcx = W / 2; tcy = H / 2; }

            Spring(ref camX, ref cvx, tcx, pOmega, dt);
            Spring(ref camY, ref cvy, tcy, pOmega, dt);
            double chw = W / 2 / z, chh = H / 2 / z;
            camX = Math.Clamp(camX, chw, W - chw);
            camY = Math.Clamp(camY, chh, H - chh);

            _zoom[i] = z; _cx[i] = camX; _cy[i] = camY;
            // smoothed cursor velocity for the camera lead (springs keep a quick flick from jerking the view)
            if (i > 0)
            {
                Spring(ref velX, ref velXv, (x - prevX) / dt, 14, dt);
                Spring(ref velY, ref velYv, (y - prevY) / dt, 14, dt);
            }
            prevY = y;
            // --- cursor tilt: lean into horizontal movement (like a pen being dragged), settle when still ---
            double speedX = i == 0 ? 0 : (x - prevX) / dt;          // source px / s
            prevX = x;
            double targetTilt = Math.Clamp(speedX / 1400.0, -1, 1) * 16 * tiltAmt;
            Spring(ref tilt, ref tiltV, targetTilt, 16, dt);

            _curX[i] = x; _curY[i] = y; _curA[i] = alpha; _kind[i] = cs.C; _tilt[i] = tilt;
        }

        _downs = _s.Clicks.Where(c => !c.Up).OrderBy(c => c.T).ToArray();
        _downTimes = _downs.Select(d => d.T).ToArray();
        _shortcuts = _s.Keys.Where(k => k.Kind == KeyKind.Shortcut).OrderBy(k => k.T).ToArray();
    }

    const double RippleDur = 0.5, PressDur = 0.22, KeyShow = 1.4;

    public FrameState Evaluate(double t)
    {
        var e = _s.Edit;
        var fs = new FrameState();
        double f = Math.Max(0, t * _fps);
        int i = Math.Min((int)f, _n - 1);
        int j = Math.Min(i + 1, _n - 1);
        double a = Math.Clamp(f - i, 0, 1);
        static double L(double p, double q, double a) => p + (q - p) * a;

        fs.Zoom = L(_zoom[i], _zoom[j], a);
        double cx = L(_cx[i], _cx[j], a), cy = L(_cy[i], _cy[j], a);
        fs.ViewW = _s.Width / fs.Zoom;
        fs.ViewH = _s.Height / fs.Zoom;
        fs.ViewX = cx - fs.ViewW / 2;
        fs.ViewY = cy - fs.ViewH / 2;

        fs.CursorX = L(_curX[i], _curX[j], a);
        fs.CursorY = L(_curY[i], _curY[j], a);
        fs.CursorAlpha = L(_curA[i], _curA[j], a);
        fs.Cursor = _kind[i];
        fs.CursorTilt = fs.Cursor is CursorKind.Arrow or CursorKind.Hand ? L(_tilt[i], _tilt[j], a) : 0;

        // motion blur: state at the start of the shutter (up to one 60 fps frame back)
        double shutter = Math.Clamp(e.MotionBlur, 0, 1) / 60.0;
        double tp = Math.Max(0, t - shutter);
        double fp = tp * _fps;
        int ip = Math.Min((int)fp, _n - 1), jp = Math.Min(ip + 1, _n - 1);
        double ap = Math.Clamp(fp - ip, 0, 1);
        fs.TrailX = L(_curX[ip], _curX[jp], ap);
        fs.TrailY = L(_curY[ip], _curY[jp], ap);
        double pz = L(_zoom[ip], _zoom[jp], ap);
        fs.PrevViewW = _s.Width / pz;
        fs.PrevViewH = _s.Height / pz;
        fs.PrevViewX = L(_cx[ip], _cx[jp], ap) - fs.PrevViewW / 2;
        fs.PrevViewY = L(_cy[ip], _cy[jp], ap) - fs.PrevViewH / 2;

        // clicks: binary search the first click that can still be visible
        int k = Array.BinarySearch(_downTimes, t - RippleDur);
        if (k < 0) k = ~k;
        for (; k < _downs.Length && _downs[k].T <= t; k++)
        {
            double dtc = t - _downs[k].T;
            if (dtc < PressDur) fs.Press = Math.Max(fs.Press, Math.Sin(Math.PI * dtc / PressDur));
            if (e.ShowClickRipples && dtc < RippleDur)
                fs.Ripples.Add(new Ripple { X = _downs[k].X, Y = _downs[k].Y, Progress = dtc / RippleDur, Button = _downs[k].B });
        }

        if (e.ShowShortcuts)
        {
            for (int s = _shortcuts.Length - 1; s >= 0; s--)
            {
                double dts = t - _shortcuts[s].T;
                if (dts < 0) continue;
                if (dts < KeyShow)
                {
                    fs.KeyLabel = _shortcuts[s].Label;
                    fs.KeyAlpha = Math.Min(1, dts / 0.12) * Math.Min(1, (KeyShow - dts) / 0.3);
                }
                break;
            }
        }
        return fs;
    }
}

