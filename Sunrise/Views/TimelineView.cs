using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Sunrise.Model;
using Sunrise.Services;

namespace Sunrise.Views;

/// <summary>
/// Editor timeline, modelled on CapCut / Premiere:
///  - lanes: video (filmstrip, split into pieces), zooms, clicks + keys, audio waveform; they grow with the timeline's height
///  - click / drag anywhere to scrub; drag on the ruler to select a range; click a video piece to select it (Delete cuts it)
///  - zoom blocks: drag to move, drag edges to resize; cut regions: click to select, Delete restores them
///  - yellow trim handles; snapping to playhead / clicks / edges / splits (toggle, or hold Alt to invert)
///  - Ctrl+wheel zooms around the mouse, wheel scrolls; the scrollbar drags the view and its ends stretch it (zoom)
///  - right-click raises MenuRequested so the editor can show a context menu
/// </summary>
internal sealed class TimelineView : FrameworkElement
{
    public Session? Session { get; set; }
    /// <summary>Audio loudness envelope in source time, 100 values per second (0..1). Optional.</summary>
    public float[]? Waveform { get; set; }
    /// <summary>Thumbnails for the video lane. Optional.</summary>
    public Filmstrip.Strip? Strip { get; set; }
    public bool SnapEnabled { get; set; } = true;

    public double Time
    {
        get => _time;
        set
        {
            _time = value;
            if (FollowPlayhead && _drag == DragMode.None && (value > _viewStart + _viewLen || value < _viewStart) && !IsFit)
                SetView(value - _viewLen * 0.1, _viewLen);
            InvalidateVisual();
        }
    }
    public bool FollowPlayhead { get; set; }

    public ZoomSegment? Selected { get; private set; }
    public BlurRegion? SelectedBlur { get; private set; }
    public TimeRange? SelectedCut { get; private set; }
    /// <summary>A range dragged on the ruler or a selected video piece (source time), or null.</summary>
    public TimeRange? Range { get; private set; }

    public event Action<double>? SeekRequested;
    /// <summary>Raised once before a drag starts changing edits (undo checkpoint).</summary>
    public event Action? EditStarting;
    public event Action? EditsChanged;
    public event Action? SelectionChanged;
    /// <summary>The visible part changed (zoom or scroll).</summary>
    public event Action? ViewChanged;
    /// <summary>Right-click at a time; the selection is already updated to what was clicked.</summary>
    public event Action<double>? MenuRequested;

    double _blurH = 18;
    const double Pad = 14, RulerH = 24, EvH = 14, ScrollH = 8, HandleHit = 6, SnapPx = 8, Grip = 8;
    // lane layout, recomputed from the height (see Layout)
    double _vidTop, _vidH, _zoomTop, _zoomH, _blurTop, _evTop, _audioTop, _audioH, _scrollTop;

    double _time, _viewStart, _viewLen = 1;
    bool _viewInit;
    double? _hoverX;

    enum DragMode { None, Scrub, Range, TrimStart, TrimEnd, SegStart, SegEnd, SegMove, BlurStart, BlurEnd, BlurMove, ScrollBar, ScrollStart, ScrollEnd }
    DragMode _drag;
    ZoomSegment? _dragSeg;
    BlurRegion? _dragBlur;
    double _dragOffset, _rangeAnchor, _dragFixed;
    Point _downPos;
    bool _editStarted, _moved;

    static readonly Brush BgBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x14, 0x1A, 0x22)));
    static readonly Brush LaneBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x1B, 0x22, 0x2C)));
    static readonly Brush PieceBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x26, 0x30, 0x3D)));
    static readonly Brush ZoomBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x3C)));
    static readonly Brush AutoZoomBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x8A, 0x55, 0x37)));
    static readonly Brush SelBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xD3, 0x8A)));
    static readonly Brush ZoomTextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xF1, 0xE6)));
    static readonly Brush BlurBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x4A, 0x66, 0x8F)));
    static readonly Brush ClickBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x7D, 0x8A, 0x9C)));
    static readonly Brush RightClickBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)));
    static readonly Brush KeyBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)));
    static readonly Brush WaveBrush = Frozen(new SolidColorBrush(Color.FromArgb(200, 0x34, 0xD3, 0x99)));
    static readonly Brush TrimShade = Frozen(new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)));
    static readonly Brush CutShade = Frozen(MakeHatch());
    static readonly Brush CutSelBrush = Frozen(new SolidColorBrush(Color.FromArgb(90, 0xFF, 0x5A, 0x5F)));
    static readonly Brush RangeBrush = Frozen(new SolidColorBrush(Color.FromArgb(55, 0x93, 0xC5, 0xFD)));
    static readonly Pen RangePen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x93, 0xC5, 0xFD))), 1));
    static readonly Pen PiecePen = Frozen(new Pen(Brushes.White, 2));
    static readonly Brush TrimBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xC9, 0xD1, 0xDC)));
    static readonly Brush PlayheadBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x5A, 0x5F)));
    static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x8C, 0x97, 0xA8)));
    static readonly Brush ScrollTrack = Frozen(new SolidColorBrush(Color.FromArgb(14, 0xFF, 0xFF, 0xFF)));
    static readonly Brush ScrollBrush = Frozen(new SolidColorBrush(Color.FromArgb(48, 0xFF, 0xFF, 0xFF)));
    static readonly Brush ScrollGrip = Frozen(new SolidColorBrush(Color.FromArgb(120, 0xFF, 0xFF, 0xFF)));
    static readonly Brush HoverBrush = Frozen(new SolidColorBrush(Color.FromArgb(110, 255, 255, 255)));
    static readonly Brush HoverLabelBg = Frozen(new SolidColorBrush(Color.FromRgb(0x2A, 0x33, 0x40)));
    static readonly Brush SplitBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x12, 0x17, 0x1E)));
    static readonly Pen TickPen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x25, 0x2E, 0x3A))), 1));
    static readonly Pen SelPen = Frozen(new Pen(Brushes.White, 2));
    static readonly Pen SnapPen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(160, 255, 255, 255))), 1) { DashStyle = DashStyles.Dash });
    static readonly Typeface Face = new("Segoe UI");
    static readonly Typeface FaceBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Typeface IconFace = new("Segoe Fluent Icons");

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    static Brush MakeHatch()
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromArgb(185, 8, 10, 14)), null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
        g.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(Color.FromArgb(120, 0xFF, 0x5A, 0x5F)), 1.2),
                                           new LineGeometry(new Point(0, 8), new Point(8, 0))));
        return new DrawingBrush(g) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute };
    }

    double? _snapLine;

    public TimelineView()
    {
        Focusable = true;
        ClipToBounds = true;
        MinHeight = MinTimelineHeight;
    }

    /// <summary>The smallest height at which every lane still fits.</summary>
    public const double MinTimelineHeight = 150;
    const double MaxVideoLane = 110;

    double Dur => Math.Max(0.001, Session?.Duration ?? 1);
    double Usable => Math.Max(1, ActualWidth - 2 * Pad);
    double X(double t) => Pad + (t - _viewStart) / _viewLen * Usable;
    double T(double x) => Math.Clamp(_viewStart + (x - Pad) / Usable * _viewLen, 0, Dur);
    bool IsFit => _viewLen >= Dur - 1e-6;
    double MinLen => Math.Min(1, Dur);

    /// <summary>Spreads the height over the lanes: the video and audio lanes take most of any extra room.</summary>
    void Layout()
    {
        double h = Math.Max(MinTimelineHeight, ActualHeight);
        // the blur lane only exists once there is a blur; its room comes out of the video and audio lanes
        // overlapping blurs get a row each, as far as there is spare height
        int blurRows = Session == null ? 0 : BlurRows().Count;
        double floor = Math.Max(18, Math.Min(blurRows, 3) * 9 + 2);   // a row stays big enough to grab
        _blurH = Math.Clamp(blurRows * 14 + 2, floor, Math.Max(floor, Math.Min(46, h - MinTimelineHeight - 4)));
        double blurRoom = blurRows > 0 ? _blurH + 4 : 0;
        double extra = h - MinTimelineHeight - blurRoom;
        double zoomExtra = Math.Clamp(extra * 0.2, 0, 14);
        double rest = extra - zoomExtra;
        // no recorded audio: the (empty) audio lane stays small and the video lane takes the room
        double vidShare = Waveform == null ? 0.9 : 0.55;
        double vidExtra = Math.Min(rest * vidShare, MaxVideoLane - 26); // past this the thumbnails would only get blurry
        _vidTop = RulerH + 4;
        _vidH = 26 + vidExtra;
        _zoomTop = _vidTop + _vidH + 4;
        _zoomH = 28 + zoomExtra;
        _blurTop = _zoomTop + _zoomH + 4;
        _evTop = _blurTop + blurRoom;
        _audioTop = _evTop + EvH + 4;
        _audioH = 22 + rest - vidExtra;
        _scrollTop = _audioTop + _audioH + 6;
    }

    void EnsureView()
    {
        if (_viewInit || Session == null) return;
        _viewInit = true;
        _viewStart = 0;
        _viewLen = Dur;
    }

    void SetView(double start, double len)
    {
        len = Math.Clamp(len, MinLen, Dur);
        start = Math.Clamp(start, 0, Math.Max(0, Dur - len));
        if (Math.Abs(start - _viewStart) < 1e-9 && Math.Abs(len - _viewLen) < 1e-9) return;
        _viewStart = start;
        _viewLen = len;
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    // ---------------------------------------------------------------- public commands

    public void ZoomToFit() { EnsureView(); SetView(0, Dur); }

    public void ZoomBy(double factor, double? aroundTime = null)
    {
        EnsureView();
        double anchor = aroundTime ?? _time;
        double frac = (anchor - _viewStart) / _viewLen;
        if (frac < 0 || frac > 1) frac = 0.5;
        double len = Math.Clamp(_viewLen / factor, MinLen, Dur);
        SetView(anchor - frac * len, len);
    }

    /// <summary>Shows a time range with a little room on both sides.</summary>
    public void ZoomTo(double a, double b)
    {
        EnsureView();
        double len = Math.Max(MinLen, (b - a) * 1.2);
        SetView((a + b) / 2 - len / 2, len);
    }

    /// <summary>0 = whole video, 1 = most zoomed in (log scale, like CapCut's zoom slider).</summary>
    public double ZoomFraction
    {
        get
        {
            EnsureView();
            double ratio = MinLen / Dur;
            return ratio >= 1 ? 0 : Math.Clamp(Math.Log(_viewLen / Dur) / Math.Log(ratio), 0, 1);
        }
    }

    public void SetZoomFraction(double v)
    {
        EnsureView();
        double len = Dur * Math.Pow(MinLen / Dur, Math.Clamp(v, 0, 1));
        double anchor = _time >= _viewStart && _time <= _viewStart + _viewLen ? _time : _viewStart + _viewLen / 2;
        double frac = (anchor - _viewStart) / _viewLen;
        SetView(anchor - frac * len, len);
    }

    public void Select(ZoomSegment? z)
    {
        Selected = z;
        if (z != null) { SelectedCut = null; Range = null; }
        SelectedBlur = null;
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    public void SelectCut(TimeRange? c)
    {
        SelectedCut = c;
        if (c != null) { Selected = null; Range = null; }
        SelectedBlur = null;
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    public void SelectRange(TimeRange? r)
    {
        Range = r;
        if (r != null) { Selected = null; SelectedCut = null; }
        SelectedBlur = null;
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    public void SelectBlur(BlurRegion? b)
    {
        SelectedBlur = b;
        if (b != null) { Selected = null; SelectedCut = null; Range = null; }
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    public void ClearSelection()
    {
        SelectedBlur = null;
        Selected = null;
        SelectedCut = null;
        Range = null;
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    /// <summary>Re-binds selection after an undo/redo replaced the edit objects.</summary>
    public void ResetAfterRestore()
    {
        SelectedBlur = null;
        _dragBlur = null;
        Selected = null;
        SelectedCut = null;
        Range = null;
        _drag = DragMode.None;
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    /// <summary>Edges that divide the video into pieces: start/end, trim, cut edges and splits.</summary>
    List<double> Boundaries()
    {
        var b = new List<double> { 0, Dur };
        if (Session != null)
        {
            var e = Session.Edit;
            b.Add(e.TrimStart); b.Add(e.TrimEnd);
            foreach (var c in e.Cuts) { b.Add(c.Start); b.Add(c.End); }
            b.AddRange(e.Splits);
        }
        b.Sort();
        return b;
    }

    /// <summary>The kept piece of video around a time (between neighbouring splits / cuts / trim), or null.</summary>
    public TimeRange? PieceAt(double t)
    {
        if (Session == null) return null;
        var e = Session.Edit;
        if (t < e.TrimStart || t > e.TrimEnd || e.Cuts.Any(c => t >= c.Start && t < c.End)) return null;
        var b = Boundaries();
        double lo = b.Where(x => x <= t + 1e-9).DefaultIfEmpty(0).Max();
        double hi = b.Where(x => x > t + 1e-9).DefaultIfEmpty(Dur).Min();
        return hi - lo > 1e-3 ? new TimeRange { Start = lo, End = hi } : null;
    }

    /// <summary>A split within a few pixels of a time, or null.</summary>
    public double? SplitNear(double t)
    {
        if (Session == null) return null;
        double tol = HandleHit / Usable * _viewLen;
        foreach (var s in Session.Edit.Splits)
            if (Math.Abs(s - t) <= tol) return s;
        return null;
    }

    public bool IsPiece(TimeRange r)
    {
        var p = PieceAt((r.Start + r.End) / 2);
        return p != null && Math.Abs(p.Start - r.Start) < 1e-6 && Math.Abs(p.End - r.End) < 1e-6;
    }

    // ---------------------------------------------------------------- drawing

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRoundedRectangle(BgBrush, null, new Rect(0, 0, w, h), 0, 0);
        if (Session == null) return;
        EnsureView();
        Layout();
        var e = Session.Edit;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double laneBottom = _scrollTop - 4;
        dc.PushClip(new RectangleGeometry(new Rect(Pad, 0, Usable, h)));

        // ruler
        double[] steps = { 0.1, 0.25, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600 };
        double step = steps.FirstOrDefault(s => s / _viewLen * Usable >= 70, 600);
        double first = Math.Floor(_viewStart / step) * step;
        for (double t = first; t <= _viewStart + _viewLen + step; t += step)
        {
            double x = X(t);
            dc.DrawLine(TickPen, new Point(x, RulerH - 8), new Point(x, laneBottom));
            var ft = new FormattedText(Label(t, step), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 10.5, TextBrush, dpi);
            dc.DrawText(ft, new Point(x + 5, 3));
            for (int m = 1; m < 5; m++)
            {
                double mx = X(t + step * m / 5);
                dc.DrawLine(TickPen, new Point(mx, RulerH - 4), new Point(mx, RulerH));
            }
        }

        DrawVideoLane(dc, dpi);

        // zoom lane
        dc.DrawRoundedRectangle(LaneBrush, null, new Rect(Pad, _zoomTop, Usable, _zoomH), 2, 2);
        foreach (var z in e.Zooms)
        {
            var r = new Rect(X(z.Start), _zoomTop + 2, Math.Max(2, X(z.End) - X(z.Start)), _zoomH - 4);
            if (r.Right < 0 || r.Left > w) continue;
            bool sel = ReferenceEquals(z, Selected);
            dc.DrawRoundedRectangle(sel ? SelBrush : z.Auto ? AutoZoomBrush : ZoomBrush, sel ? SelPen : null, r, 2, 2);
            var vis = Rect.Intersect(r, new Rect(Pad, r.Y, Usable, r.Height));
            if (vis.IsEmpty) continue;
            // a block with its own camera says so, so overrides are visible at a glance
            string cam = z.Focus switch { ZoomFocus.Fixed => "fixed", ZoomFocus.EdgePan => "edges", ZoomFocus.Centered => "centre", _ => z.Speed != null ? "custom" : "" };
            string camTag = cam.Length > 0 ? "  \u00B7 " + cam : "";
            foreach (var text in new[] { $"\uE71E {z.Level:0.#}x{(z.Auto ? "  auto" : "")}{camTag}", $"{z.Level:0.#}x{camTag}", $"{z.Level:0.#}x" })
            {
                var label = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, FaceBold, 11, ZoomTextBrush, dpi);
                if (text[0] == '\uE71E') label.SetFontFamily(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), 0, 1);
                if (label.Width + 10 > vis.Width) continue;
                dc.DrawText(label, new Point(vis.X + Math.Min(8, (vis.Width - label.Width) / 2), r.Y + (r.Height - label.Height) / 2));
                break;
            }
        }

        DrawBlurLane(dc, dpi);

        // event lane: clicks + keys
        dc.DrawRoundedRectangle(LaneBrush, null, new Rect(Pad, _evTop, Usable, EvH), 2, 2);
        foreach (var k in Session.Keys)
            dc.DrawRectangle(KeyBrush, null, new Rect(X(k.T) - 0.75, _evTop + EvH - 5, 1.5, 3));
        foreach (var c in Session.Clicks)
            if (!c.Up) dc.DrawRoundedRectangle(c.B == ClickButton.Right ? RightClickBrush : ClickBrush, null, new Rect(X(c.T) - 1.5, _evTop + 3, 3, EvH - 8), 1.5, 1.5);

        DrawAudioLane(dc, dpi);

        // cuts
        foreach (var c in e.Cuts)
        {
            var r = new Rect(X(c.Start), _vidTop - 4, Math.Max(2, X(c.End) - X(c.Start)), laneBottom - _vidTop + 4);
            dc.DrawRectangle(CutShade, null, r);
            if (ReferenceEquals(c, SelectedCut)) dc.DrawRectangle(CutSelBrush, SelPen, r);
            var vis = Rect.Intersect(r, new Rect(Pad, r.Y, Usable, r.Height));
            if (!vis.IsEmpty && vis.Width > 26)
            {
                var ft = new FormattedText("", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, IconFace, 12, Brushes.White, dpi);
                dc.DrawText(ft, new Point(vis.X + (vis.Width - ft.Width) / 2, _vidTop + (_vidH - ft.Height) / 2));
            }
        }

        // trim shading (the handles are drawn after the content clip, so they are never shaved)
        double xs = X(e.TrimStart), xe = X(e.TrimEnd), trimH = laneBottom - _vidTop + 4;
        if (xs > Pad) dc.DrawRectangle(TrimShade, null, new Rect(Pad, _vidTop - 4, xs - Pad, trimH));
        if (xe < Pad + Usable) dc.DrawRectangle(TrimShade, null, new Rect(xe, _vidTop - 4, Pad + Usable - xe, trimH));

        // selected range / piece
        if (Range != null)
        {
            if (IsPiece(Range))
            {
                var pr = new Rect(X(Range.Start) + 1, _vidTop + 1, Math.Max(2, X(Range.End) - X(Range.Start) - 2), _vidH - 2);
                dc.DrawRoundedRectangle(null, PiecePen, pr, 2, 2);
            }
            else
            {
                var r = new Rect(X(Range.Start), 0, Math.Max(1, X(Range.End) - X(Range.Start)), laneBottom);
                dc.DrawRectangle(RangeBrush, RangePen, r);
                if (r.Width > 60)
                {
                    var ft = new FormattedText($"{Range.End - Range.Start:0.0}s selected  -  Delete to cut", CultureInfo.InvariantCulture,
                                               FlowDirection.LeftToRight, FaceBold, 10.5, Brushes.White, dpi);
                    double left = Math.Max(r.Left, Pad), right = Math.Min(r.Right, Pad + Usable);
                        if (ft.Width + 8 <= right - left) dc.DrawText(ft, new Point(left + (right - left - ft.Width) / 2, 5));
                }
            }
        }

        if (_snapLine is double sl) dc.DrawLine(SnapPen, new Point(X(sl), 0), new Point(X(sl), laneBottom));

        // hover line: where a click would put the playhead
        if (_hoverX is double hx && _drag == DragMode.None && hx >= Pad && hx <= Pad + Usable)
        {
            dc.DrawRectangle(HoverBrush, null, new Rect(hx - 0.5, RulerH - 4, 1, laneBottom - RulerH + 4));
            var ft = new FormattedText(Label(T(hx), 0.01), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 10.5, Brushes.White, dpi);
            double lx = Math.Clamp(hx - ft.Width / 2 - 5, Pad, Pad + Usable - ft.Width - 10);
            dc.DrawRoundedRectangle(HoverLabelBg, null, new Rect(lx, 3, ft.Width + 10, ft.Height + 2), 2, 2);
            dc.DrawText(ft, new Point(lx + 5, 4));
        }

        dc.Pop();

        // trim handles and playhead overhang the lane ends by a few px; draw each only while it is in view
        bool InView(double x) => x >= Pad - 0.5 && x <= Pad + Usable + 0.5;
        if (InView(xs)) dc.DrawRoundedRectangle(TrimBrush, null, new Rect(xs - 3, _vidTop - 4, 6, trimH), 1, 1);
        if (InView(xe)) dc.DrawRoundedRectangle(TrimBrush, null, new Rect(xe - 3, _vidTop - 4, 6, trimH), 1, 1);

        // playhead
        double px2 = X(_time);
        if (InView(px2))
        {
            dc.DrawRectangle(PlayheadBrush, null, new Rect(px2 - 1, RulerH - 4, 2, laneBottom - RulerH + 4));
            var head = new StreamGeometry();
            using (var g = head.Open())
            {
                g.BeginFigure(new Point(px2 - 4.5, RulerH - 9), true, true);
                g.LineTo(new Point(px2 + 4.5, RulerH - 9), true, false);
                g.LineTo(new Point(px2 + 4.5, RulerH - 4.5), true, false);
                g.LineTo(new Point(px2, RulerH), true, false);
                g.LineTo(new Point(px2 - 4.5, RulerH - 4.5), true, false);
            }
            head.Freeze();
            dc.DrawGeometry(PlayheadBrush, null, head);
        }

        // scrollbar: always shown; drag it to scroll, drag its ends to stretch (zoom)
        dc.DrawRoundedRectangle(ScrollTrack, null, new Rect(Pad, _scrollTop, Usable, ScrollH), 2, 2);
        var sb = ScrollThumb();
        dc.DrawRoundedRectangle(ScrollBrush, null, sb, 2, 2);
        dc.DrawRoundedRectangle(ScrollGrip, null, new Rect(sb.Left + 3, sb.Top + 2.5, 2, ScrollH - 5), 1, 1);
        dc.DrawRoundedRectangle(ScrollGrip, null, new Rect(sb.Right - 5, sb.Top + 2.5, 2, ScrollH - 5), 1, 1);
    }

    void DrawVideoLane(DrawingContext dc, double dpi)
    {
        var lane = new Rect(Pad, _vidTop, Usable, _vidH);
        dc.DrawRoundedRectangle(LaneBrush, null, lane, 2, 2);
        var b = Boundaries().Distinct().ToList();
        var e = Session!.Edit;
        for (int i = 0; i + 1 < b.Count; i++)
        {
            double a = b[i], z = b[i + 1];
            if (z - a < 1e-4) continue;
            double x0 = X(a), x1 = X(z);
            if (x1 < 0 || x0 > ActualWidth) continue;
            var r = new Rect(x0 + 1, _vidTop, Math.Max(1, x1 - x0 - 2), _vidH);
            var clip = new RectangleGeometry(r, 2, 2);
            dc.PushClip(clip);
            dc.DrawRectangle(PieceBrush, null, r);
            if (Strip is { } strip)
            {
                // thumbnails at a fixed pixel pitch, aligned to time 0 so they slide with scrolling
                double tw = _vidH * Session.Width / Math.Max(1.0, Session.Height);
                double origin = X(0);
                int k0 = (int)Math.Floor((Math.Max(r.Left, Pad) - origin) / tw), k1 = (int)Math.Ceiling((Math.Min(r.Right, Pad + Usable) - origin) / tw);
                for (int k = k0; k <= k1; k++)
                {
                    double tx = origin + k * tw;
                    double tc = _viewStart + (tx + tw / 2 - Pad) / Usable * _viewLen;
                    int idx = Math.Clamp((int)Math.Floor(tc / strip.Interval), 0, strip.Tiles.Length - 1);
                    dc.DrawImage(strip.Tiles[idx], new Rect(tx, _vidTop, tw, _vidH));
                }
            }
            dc.Pop();
        }
        // split markers
        foreach (var s in e.Splits)
        {
            double x = X(s);
            dc.DrawRectangle(SplitBrush, null, new Rect(x - 1, _vidTop - 2, 2, _vidH + 4));
        }
        if (Strip == null && _vidH > 20)
        {
            var ft = new FormattedText("Video", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 10.5, TextBrush, dpi);
            dc.DrawText(ft, new Point(Math.Max(Pad, X(0)) + 8, _vidTop + (_vidH - ft.Height) / 2));
        }
    }

    /// <summary>Each blur with the row it needs so that overlapping ones don't cover each other.</summary>
    List<(BlurRegion Blur, int Row)> BlurRowsAssigned()
    {
        var rows = new List<(BlurRegion, int)>();
        var rowEnds = new List<double>();
        foreach (var b in Session!.Edit.Blurs.OrderBy(b => b.Start))
        {
            int row = rowEnds.FindIndex(end => end <= b.Start + 1e-6);
            if (row < 0) { row = rowEnds.Count; rowEnds.Add(0); }
            rowEnds[row] = b.End;
            rows.Add((b, row));
        }
        return rows;
    }

    List<int> BlurRows() => BlurRowsAssigned().Select(r => r.Row).Distinct().ToList();

    List<(BlurRegion Blur, Rect Rect)> BlurRects()
    {
        var result = new List<(BlurRegion, Rect)>();
        if (Session == null || Session.Edit.Blurs.Count == 0) return result;
        var rows = BlurRowsAssigned();
        int count = rows.Max(r => r.Row) + 1;
        double rowH = (_blurH - 2) / count;
        foreach (var (b, row) in rows)
            result.Add((b, new Rect(X(b.Start), _blurTop + 1 + row * rowH, Math.Max(2, X(b.End) - X(b.Start)), Math.Max(2, rowH - (count > 1 ? 1 : 0)))));
        return result;
    }

    void DrawBlurLane(DrawingContext dc, double dpi)
    {
        var rects = BlurRects();
        if (rects.Count == 0) return;
        dc.DrawRoundedRectangle(LaneBrush, null, new Rect(Pad, _blurTop, Usable, _blurH), 2, 2);
        foreach (var (b, r) in rects)
        {
            if (r.Right < 0 || r.Left > ActualWidth) continue;
            bool sel = ReferenceEquals(b, SelectedBlur);
            dc.DrawRoundedRectangle(sel ? SelBrush : BlurBrush, null, r, 2, 2);
            var vis = Rect.Intersect(r, new Rect(Pad, r.Y, Usable, r.Height));
            if (vis.IsEmpty || r.Height < 11) continue;
            string text = b.Style switch { BlurStyle.Pixelate => "Pixelate", BlurStyle.Solid => "Solid", _ => "Blur" };
            var label = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, FaceBold, Math.Min(10.5, r.Height - 2), sel ? SplitBrush : ZoomTextBrush, dpi);
            if (label.Width + 10 <= vis.Width) dc.DrawText(label, new Point(vis.X + Math.Min(8, (vis.Width - label.Width) / 2), r.Y + (r.Height - label.Height) / 2));
        }
    }

    void DrawAudioLane(DrawingContext dc, double dpi)
    {
        dc.DrawRoundedRectangle(LaneBrush, null, new Rect(Pad, _audioTop, Usable, _audioH), 2, 2);
        if (Waveform is { Length: > 0 } wf)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                double mid = _audioTop + _audioH / 2, amp = _audioH / 2 - 3;
                int px0 = (int)Pad, px1 = (int)(Pad + Usable);
                float Peak(int px)
                {
                    int i0 = (int)(T(px) * 100), i1 = Math.Max(i0 + 1, (int)(T(px + 2) * 100));
                    float v = 0;
                    for (int i = Math.Max(0, i0); i < Math.Min(wf.Length, i1); i++) v = Math.Max(v, wf[i]);
                    return v;
                }
                bool started = false;
                for (int px = px0; px <= px1; px += 2)
                {
                    double y = Math.Max(0.6, Peak(px) * amp);
                    if (!started) { g.BeginFigure(new Point(px, mid - y), true, true); started = true; }
                    else g.LineTo(new Point(px, mid - y), false, false);
                }
                for (int px = px1 - (px1 - px0) % 2; px >= px0; px -= 2)
                    g.LineTo(new Point(px, mid + Math.Max(0.6, Peak(px) * amp)), false, false);
            }
            geo.Freeze();
            dc.DrawGeometry(WaveBrush, null, geo);
        }
        else
        {
            var ft = new FormattedText("No audio recorded", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 10.5, TextBrush, dpi);
            dc.DrawText(ft, new Point(Pad + 8, _audioTop + (_audioH - ft.Height) / 2));
        }
    }

    Rect ScrollThumb()
    {
        double x = Pad + _viewStart / Dur * Usable, wd = Math.Max(26, _viewLen / Dur * Usable);
        x = Math.Min(x, Pad + Usable - wd);
        return new Rect(x, _scrollTop, wd, ScrollH);
    }

    static string Label(double t, double step)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, t));
        if (step < 0.05) return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss\.ff") : ts.ToString(@"m\:ss\.ff");
        if (step < 1) return ts.ToString(@"m\:ss\.ff").TrimEnd('0').TrimEnd('.');
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
    }

    // ---------------------------------------------------------------- input

    (DragMode mode, ZoomSegment? seg) HitTest(Point p)
    {
        if (Session == null) return (DragMode.None, null);
        Layout();
        var e = Session.Edit;
        if (p.Y >= _scrollTop - 3)
        {
            var sb = ScrollThumb();
            if (Math.Abs(p.X - sb.Left) <= Grip) return (DragMode.ScrollStart, null);
            if (Math.Abs(p.X - sb.Right) <= Grip) return (DragMode.ScrollEnd, null);
            return (DragMode.ScrollBar, null);
        }
        if (p.Y < RulerH) return (DragMode.Range, null);
        if (p.Y >= _vidTop - 4 && p.Y < _scrollTop)
        {
            if (Math.Abs(p.X - X(e.TrimStart)) <= HandleHit) return (DragMode.TrimStart, null);
            if (Math.Abs(p.X - X(e.TrimEnd)) <= HandleHit) return (DragMode.TrimEnd, null);
        }
        if (p.Y >= _zoomTop && p.Y <= _zoomTop + _zoomH)
        {
            foreach (var z in e.Zooms)
            {
                if (Math.Abs(p.X - X(z.Start)) <= HandleHit) return (DragMode.SegStart, z);
                if (Math.Abs(p.X - X(z.End)) <= HandleHit) return (DragMode.SegEnd, z);
            }
            foreach (var z in e.Zooms)
                if (p.X > X(z.Start) && p.X < X(z.End)) return (DragMode.SegMove, z);
        }
        return (DragMode.Scrub, null);
    }

    (DragMode Mode, BlurRegion? Blur) HitBlur(Point p)
    {
        Layout();
        foreach (var (b, r) in BlurRects())
        {
            if (p.Y < r.Top || p.Y > r.Bottom + 1) continue;
            if (Math.Abs(p.X - r.Left) <= HandleHit) return (DragMode.BlurStart, b);
            if (Math.Abs(p.X - r.Right) <= HandleHit) return (DragMode.BlurEnd, b);
            if (p.X > r.Left && p.X < r.Right) return (DragMode.BlurMove, b);
        }
        return (DragMode.None, null);
    }

    bool InVideoLane(Point p) => p.Y >= _vidTop && p.Y <= _vidTop + _vidH;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        EnsureView();
        var p = e.GetPosition(this);
        var (mode, seg) = HitTest(p);
        _dragBlur = null;
        // trim handles win over the blur lane, as they do over the zoom lane
        if (mode == DragMode.Scrub && HitBlur(p) is { Blur: not null } hit) { mode = hit.Mode; _dragBlur = hit.Blur; }
        _drag = mode;
        _dragSeg = seg;
        _downPos = p;
        _editStarted = false;
        _moved = false;

        switch (mode)
        {
            case DragMode.BlurMove or DragMode.BlurStart or DragMode.BlurEnd:
                SelectBlur(_dragBlur);
                _dragOffset = T(p.X) - _dragBlur!.Start;
                // show the region being edited: jump into it if the playhead is elsewhere
                if (!_dragBlur.IsActive(_time, Dur)) SeekRequested?.Invoke(_dragBlur.Start);
                break;
            case DragMode.SegMove or DragMode.SegStart or DragMode.SegEnd:
                Select(seg);
                _dragOffset = T(p.X) - seg!.Start;
                break;
            case DragMode.Range:
                _rangeAnchor = Snap(T(p.X), null);
                SeekRequested?.Invoke(_rangeAnchor);
                break;
            case DragMode.Scrub:
                SeekRequested?.Invoke(T(p.X));
                break;
            case DragMode.ScrollBar:
            {
                var thumb = ScrollThumb();
                if (!thumb.Contains(p)) SetView((p.X - Pad) / Usable * Dur - _viewLen / 2, _viewLen);
                _dragOffset = p.X - ScrollThumb().Left;
                break;
            }
            case DragMode.ScrollStart:
                _dragFixed = _viewStart + _viewLen; // the right end stays put
                break;
            case DragMode.ScrollEnd:
                _dragFixed = _viewStart;
                break;
        }
        CaptureMouse();
        e.Handled = true;
    }

    void BeginEdit()
    {
        if (_editStarted) return;
        _editStarted = true;
        EditStarting?.Invoke();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_drag == DragMode.None)
        {
            var (mode, _) = HitTest(p);
            if (mode == DragMode.Scrub && HitBlur(p) is { Blur: not null } over) mode = over.Mode;
            Cursor = mode is DragMode.TrimStart or DragMode.TrimEnd or DragMode.SegStart or DragMode.SegEnd or DragMode.BlurStart or DragMode.BlurEnd or DragMode.ScrollStart or DragMode.ScrollEnd ? Cursors.SizeWE
                   : mode is DragMode.SegMove or DragMode.BlurMove ? Cursors.SizeAll
                   : mode == DragMode.Range ? Cursors.IBeam
                   : mode == DragMode.Scrub && InVideoLane(p) ? Cursors.Hand
                   : Cursors.Arrow;
            _hoverX = p.Y < _scrollTop - 3 ? p.X : null;
            InvalidateVisual();
            return;
        }
        if (Session == null) return;
        if (!_moved && Math.Abs(p.X - _downPos.X) < 3) return;
        _moved = true;

        var ed = Session.Edit;
        double t = T(p.X);
        const double minLen = 0.3;
        var (lo, hi) = Neighbours(_dragSeg);
        _snapLine = null;
        switch (_drag)
        {
            case DragMode.Scrub:
                SeekRequested?.Invoke(t);
                return;
            case DragMode.ScrollBar:
                SetView((p.X - _dragOffset - Pad) / Usable * Dur, _viewLen);
                return;
            case DragMode.ScrollStart:
            {
                double left = Math.Clamp((p.X - Pad) / Usable * Dur, 0, _dragFixed - MinLen);
                SetView(left, _dragFixed - left);
                return;
            }
            case DragMode.ScrollEnd:
            {
                double right = Math.Clamp((p.X - Pad) / Usable * Dur, _dragFixed + MinLen, Dur);
                SetView(_dragFixed, right - _dragFixed);
                return;
            }
            case DragMode.Range:
            {
                double s = Snap(t, null);
                Range = new TimeRange { Start = Math.Min(_rangeAnchor, s), End = Math.Max(_rangeAnchor, s) };
                Selected = null;
                SelectedCut = null;
                SelectedBlur = null;
                SeekRequested?.Invoke(s);
                SelectionChanged?.Invoke();
                InvalidateVisual();
                return;
            }
            case DragMode.TrimStart:
                BeginEdit();
                ed.TrimStart = Math.Clamp(Snap(t, null), 0, ed.TrimEnd - 0.5);
                SeekRequested?.Invoke(ed.TrimStart);
                break;
            case DragMode.TrimEnd:
                BeginEdit();
                ed.TrimEnd = Math.Clamp(Snap(t, null), ed.TrimStart + 0.5, Dur);
                SeekRequested?.Invoke(ed.TrimEnd);
                break;
            case DragMode.BlurStart:
                BeginEdit();
                _dragBlur!.Start = Math.Clamp(Snap(t, null), 0, _dragBlur.End - minLen);
                SeekRequested?.Invoke(_dragBlur.Start);
                break;
            case DragMode.BlurEnd:
                BeginEdit();
                _dragBlur!.End = Math.Clamp(Snap(t, null), _dragBlur.Start + minLen, Dur);
                SeekRequested?.Invoke(Math.Max(_dragBlur.Start, _dragBlur.End - 0.02));
                break;
            case DragMode.BlurMove:
            {
                BeginEdit();
                double len = _dragBlur!.End - _dragBlur.Start;
                double start = Math.Clamp(Snap(t - _dragOffset, null), 0, Math.Max(0, Dur - len));
                _dragBlur.Start = start;
                _dragBlur.End = start + len;
                break;
            }
            case DragMode.SegStart:
                BeginEdit();
                _dragSeg!.Start = Math.Clamp(Snap(t, _dragSeg), lo, _dragSeg.End - minLen);
                _dragSeg.Auto = false;
                break;
            case DragMode.SegEnd:
                BeginEdit();
                _dragSeg!.End = Math.Clamp(Snap(t, _dragSeg), _dragSeg.Start + minLen, hi);
                _dragSeg.Auto = false;
                break;
            case DragMode.SegMove:
            {
                BeginEdit();
                double len = _dragSeg!.End - _dragSeg.Start;
                double start = t - _dragOffset;
                double snapped = Snap(start, _dragSeg);
                if (_snapLine == null) { snapped = Snap(start + len, _dragSeg) - len; }
                start = Math.Clamp(snapped, lo, hi - len);
                _dragSeg.Start = start;
                _dragSeg.End = start + len;
                _dragSeg.Auto = false;
                break;
            }
        }
        InvalidateVisual();
        EditsChanged?.Invoke();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hoverX = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        if (!_moved && Session != null)
        {
            // simple clicks
            if (_drag == DragMode.Scrub)
            {
                var t = T(p.X);
                var cut = Session.Edit.Cuts.FirstOrDefault(c => t >= c.Start && t < c.End);
                if (cut != null && p.Y >= _vidTop) SelectCut(cut);
                else if (InVideoLane(p) && PieceAt(t) is { } piece) SelectRange(piece);
                else ClearSelection();
            }
            else if (_drag == DragMode.Range && Range != null) { Range = null; SelectionChanged?.Invoke(); }
        }
        if (_drag == DragMode.Range && Range != null && Range.End - Range.Start < 0.05) { Range = null; SelectionChanged?.Invoke(); }
        _drag = DragMode.None;
        _dragSeg = null;
        _dragBlur = null;
        _snapLine = null;
        ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        if (Session == null) return;
        Focus();
        EnsureView();
        var p = e.GetPosition(this);
        if (p.Y >= _scrollTop - 3) return;
        double t = T(p.X);
        var (mode, seg) = HitTest(p);
        var cut = Session.Edit.Cuts.FirstOrDefault(c => t >= c.Start && t < c.End);
        if (seg != null && mode is DragMode.SegMove or DragMode.SegStart or DragMode.SegEnd) Select(seg);
        else if (HitBlur(p).Blur is { } blur) SelectBlur(blur);
        else if (cut != null && p.Y >= _vidTop) SelectCut(cut);
        else if (Range != null && t >= Range.Start && t <= Range.End) { /* keep the selection the menu acts on */ }
        else if (InVideoLane(p) && PieceAt(t) is { } piece) SelectRange(piece);
        else ClearSelection();
        _menuTime = t;
        e.Handled = true;
    }

    double? _menuTime;

    // the menu opens on release, like Windows' own context menus (so the release can't pick an item by accident)
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (_menuTime is double t) MenuRequested?.Invoke(t);
        _menuTime = null;
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Session == null) return;
        EnsureView();
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Control))
            ZoomBy(e.Delta > 0 ? 1.25 : 0.8, T(e.GetPosition(this).X));
        else
            SetView(_viewStart - e.Delta / 120.0 * _viewLen * 0.12, _viewLen);
        e.Handled = true;
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Snaps a time to nearby interesting points (playhead, clicks, zoom edges, trim, cuts, splits).
    /// Holding Alt does the opposite of the snap setting.</summary>
    double Snap(double t, ZoomSegment? ignore)
    {
        bool snap = SnapEnabled ^ Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        if (Session == null || !snap) return t;
        double tol = SnapPx / Usable * _viewLen;
        double best = t, bestD = tol;
        void Try(double c)
        {
            double d = Math.Abs(c - t);
            if (d < bestD) { bestD = d; best = c; _snapLine = c; }
        }
        var e = Session.Edit;
        if (_drag != DragMode.Range && _drag != DragMode.Scrub) Try(_time);
        Try(e.TrimStart); Try(e.TrimEnd);
        foreach (var z in e.Zooms) if (!ReferenceEquals(z, ignore)) { Try(z.Start); Try(z.End); }
        foreach (var c in e.Cuts) { Try(c.Start); Try(c.End); }
        foreach (var s in e.Splits) Try(s);
        foreach (var c in Session.Clicks) if (!c.Up) Try(c.T);
        return best;
    }

    /// <summary>Free space around a segment (its neighbours' edges, or the video bounds).</summary>
    (double lo, double hi) Neighbours(ZoomSegment? seg)
    {
        if (Session == null || seg == null) return (0, Dur);
        double lo = 0, hi = Dur;
        foreach (var z in Session.Edit.Zooms)
        {
            if (ReferenceEquals(z, seg)) continue;
            if (z.End <= seg.Start + 1e-9) lo = Math.Max(lo, z.End);
            if (z.Start >= seg.End - 1e-9) hi = Math.Min(hi, z.Start);
        }
        return (lo, hi);
    }
}
