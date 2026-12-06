using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Sunrise.Model;
using Sunrise.Rendering;

namespace Sunrise.Views;

/// <summary>Blur regions in the editor: add / edit, the live preview of the effect, and the handles on the video.</summary>
public partial class EditorWindow
{
    /// <summary>Longest side of a grabbed preview patch, in pixels.</summary>
    const double MaxPatchSide = 960;
    const double HandleSize = 8, HandleHit = 9, MinRegion = 16;

    /// <summary>Bitmap of one preview patch, kept between frames: allocating per frame stalls the UI.</summary>
    sealed class Patch
    {
        public readonly Image Image = new() { Stretch = Stretch.Fill };
        public WriteableBitmap? Shown;
        public byte[] Pixels = Array.Empty<byte>();
    }

    readonly List<Patch> _patches = new();
    readonly System.Diagnostics.Stopwatch _sincePatch = System.Diagnostics.Stopwatch.StartNew();
    double _patchCostMs;
    int _patchCount;
    RenderTargetBitmap? _grab;
    byte[] _grabPixels = Array.Empty<byte>();
    DispatcherTimer? _patchTimer;

    [Flags] enum Edge { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8, Move = 16 }
    Edge _regionDrag;
    Point _regionDragStart;       // source pixels
    Rect _regionStartRect;
    bool _regionDragged;

    BlurRegion? SelectedBlur => Timeline.SelectedBlur;
    bool IsShowing(BlurRegion b) => b.IsActive(_t, _s.Duration);

    void SetupBlurEditing()
    {
        // a seek delivers the new video frame a little later, so keep refreshing the patches while paused
        _patchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _patchTimer.Tick += (_, _) => { if (!_playing && _s.Edit.Blurs.Any(IsShowing)) UpdateBlurPreview(); };
        _patchTimer.Start();
    }

    // ------------------------------------------------------------------ commands

    void AddBlurAtPlayhead()
    {
        if (_playing) Pause();
        double start = Math.Min(_t, Math.Max(0, _s.Duration - 0.5));
        // start in the middle of what is on screen now
        double w = _fs.ViewW * 0.28, h = _fs.ViewH * 0.14;
        var b = new BlurRegion
        {
            Start = start, End = Math.Min(_s.Duration, start + 5),
            X = _fs.ViewX + (_fs.ViewW - w) / 2, Y = _fs.ViewY + (_fs.ViewH - h) / 2, W = w, H = h,
        };
        _undo.Checkpoint();
        _s.Edit.Blurs.Add(b);
        Timeline.SelectBlur(b);
        BlurEdited();
        Ui.Toast(Toast, ToastText, "Drag the box over what you want to hide  ·  drag its timeline block to set when", 2.6);
    }

    /// <summary>S with a blur selected: two pieces, so the second one can be moved to follow the content.</summary>
    bool SplitBlur(double t)
    {
        if (SelectedBlur is not { } b || t <= b.Start + 0.15 || t >= b.End - 0.15) return false;
        _undo.Checkpoint();
        var right = b.Copy();
        right.Start = t;
        b.End = t;
        _s.Edit.Blurs.Add(right);
        Timeline.SelectBlur(right);
        BlurEdited();
        Ui.Toast(Toast, ToastText, "Blur split  ·  move this part to follow the content", 2);
        return true;
    }

    void DeleteBlur(BlurRegion b)
    {
        _undo.Checkpoint();
        _s.Edit.Blurs.Remove(b);
        Timeline.ClearSelection();
        BlurEdited();
    }

    void DuplicateBlur_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedBlur is not { } b) return;
        _undo.Checkpoint();
        var copy = b.Copy();
        copy.X = Math.Clamp(b.X + 24, 0, Math.Max(0, _s.Width - b.W));
        copy.Y = Math.Clamp(b.Y + 24, 0, Math.Max(0, _s.Height - b.H));
        _s.Edit.Blurs.Add(copy);
        Timeline.SelectBlur(copy);
        BlurEdited();
    }

    void BlurWholeVideo_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedBlur is not { } b) return;
        _undo.Checkpoint();
        b.Start = 0;
        b.End = _s.Duration;
        BlurEdited();
        OnSelectionChanged();
    }

    void AddBlur_Click(object sender, RoutedEventArgs e) => AddBlurAtPlayhead();

    // ------------------------------------------------------------------ inspector

    void ShowBlurSettings(BlurRegion b)
    {
        SelectionTitle.Text = b.Style switch { BlurStyle.Pixelate => "Pixelate region", BlurStyle.Solid => "Cover region", _ => "Blur region" };
        _loading = true;
        BlurStyleBlur.IsChecked = b.Style == BlurStyle.Blur;
        BlurStylePixel.IsChecked = b.Style == BlurStyle.Pixelate;
        BlurStyleSolid.IsChecked = b.Style == BlurStyle.Solid;
        RegionStrengthSlider.Value = b.Strength;
        RegionFeatherSlider.Value = b.Feather;
        RegionBoxRadio.IsChecked = !b.Ellipse;
        RegionOvalRadio.IsChecked = b.Ellipse;
        RegionOutsideCheck.IsChecked = b.Outside;
        _loading = false;
        UpdateBlurLabels(b);
        string when = b.Start <= 0.001 && b.End >= _s.Duration - 0.001 ? "Whole video" : $"{Fmt(b.Start)} - {Fmt(b.End)}";
        SelectionHint.Text = $"{when}. Doesn't follow scrolling: press S to split, then move the second part." +
                             (b.Style == BlurStyle.Solid ? "" : "  Use Solid for passwords; blur can sometimes be read back.");
    }

    void UpdateBlurLabels(BlurRegion b)
    {
        RegionStrengthPanel.Visibility = b.Style == BlurStyle.Solid ? Visibility.Collapsed : Visibility.Visible;
        RegionStrengthValue.Text = $"{b.Strength:P0}";
        RegionFeatherValue.Text = b.Feather < 0.01 ? "Off" : $"{b.Feather:P0}";
    }

    void BlurSetting_Changed(object sender, RoutedEventArgs args)
    {
        if (_loading || SelectedBlur is not { } b) return;
        _undo.Checkpoint(sender is Slider sl ? "slider:" + sl.Tag : "");
        var style = BlurStylePixel.IsChecked == true ? BlurStyle.Pixelate : BlurStyleSolid.IsChecked == true ? BlurStyle.Solid : BlurStyle.Blur;
        bool styleChanged = style != b.Style;
        b.Style = style;
        b.Strength = RegionStrengthSlider.Value;
        b.Feather = RegionFeatherSlider.Value;
        b.Ellipse = RegionOvalRadio.IsChecked == true;
        b.Outside = RegionOutsideCheck.IsChecked == true;
        UpdateBlurLabels(b);
        if (styleChanged) ShowBlurSettings(b);
        BlurEdited();
    }

    /// <summary>Blur regions don't change the camera or the sound, so skip rebuilding those.</summary>
    void BlurEdited()
    {
        Timeline.InvalidateVisual();
        _needsRedraw = true;
        MarkDirty();
    }

    // ------------------------------------------------------------------ live preview of the effect

    /// <summary>Grabs the video pixels under each visible region and lays the processed copy over the video.</summary>
    void UpdateBlurPreview()
    {
        var active = _s.Edit.Blurs.Where(IsShowing).ToList();
        while (_patches.Count < active.Count)
        {
            var added = new Patch();
            _patches.Add(added);
            BlurLayer.Children.Add(added.Image);
        }
        // While playing, grab at most 30 times a second and never spend more than about a third of the time on it.
        // A skipped frame keeps the previous patch, which still covers the region.
        bool appeared = active.Count > _patchCount;
        if (_playing && !appeared && _sincePatch.Elapsed.TotalMilliseconds < Math.Max(33, _patchCostMs * 2.5)) return;
        _patchCount = active.Count;
        var cost = System.Diagnostics.Stopwatch.StartNew();
        // read the video frame back ONCE (the slow part), covering every visible region, then cut the patches from it
        var areas = active.Select(r => RegionEffects.Area(r, _s.Width, _s.Height)).ToList();
        var shown = areas.Where(r => r.W > 0 && r.H > 0).ToList();
        double scale = 1;
        int ux = 0, uy = 0, gw = 0, gh = 0;
        if (shown.Count > 0)
        {
            ux = shown.Min(r => r.X); uy = shown.Min(r => r.Y);
            int uw = shown.Max(r => r.X + r.W) - ux, uh = shown.Max(r => r.Y + r.H) - uy;
            // no sharper than it is shown, and capped so large regions stay fast
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double onScreen = Math.Min(PreviewArea.ActualWidth / Stage.Width, PreviewArea.ActualHeight / Stage.Height);
            double zoom = _fs.Zoom * OverlayRenderer.VideoRect(SkiaSharp.SKRect.Create(0, 0, _s.Width, _s.Height), _s.Edit.Frame).Width / _s.Width;
            scale = Math.Min(1, Math.Max(0.1, onScreen * zoom * dpi));
            scale = Math.Min(scale, MaxPatchSide / Math.Max(uw, uh));
            gw = Math.Max(1, (int)Math.Ceiling(uw * scale)); gh = Math.Max(1, (int)Math.Ceiling(uh * scale));
            GrabVideo(ux, uy, scale, gw, gh);
        }

        for (int i = 0; i < _patches.Count; i++)
        {
            var patch = _patches[i];
            var img = patch.Image;
            if (i >= active.Count || areas[i].W < 1 || areas[i].H < 1) { img.Visibility = Visibility.Collapsed; continue; }
            var b = active[i];
            var area = areas[i];
            int px = Math.Clamp((int)Math.Floor((area.X - ux) * scale), 0, gw - 1), py = Math.Clamp((int)Math.Floor((area.Y - uy) * scale), 0, gh - 1);
            int pw = Math.Clamp((int)Math.Ceiling(area.W * scale), 1, gw - px), ph = Math.Clamp((int)Math.Ceiling(area.H * scale), 1, gh - py);
            double originX = ux + px / scale, originY = uy + py / scale;
            FillPatch(patch, b, px, py, pw, ph, gw, scale, originX, originY);
            img.Visibility = Visibility.Visible;
            RenderOptions.SetBitmapScalingMode(img, b.Style == BlurStyle.Pixelate ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.Linear);
            Canvas.SetLeft(img, originX);
            Canvas.SetTop(img, originY);
            img.Width = pw / scale;
            img.Height = ph / scale;
        }
        _patchCostMs = cost.Elapsed.TotalMilliseconds;
        _sincePatch.Restart();
    }

    void GrabVideo(int x, int y, double scale, int w, int h)
    {
        var brush = new VisualBrush(VideoSource)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(x, y, w / scale, h / scale),
            Stretch = Stretch.Fill,
        };
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen()) dc.DrawRectangle(brush, null, new Rect(0, 0, w, h));
        if (_grab == null || _grab.PixelWidth != w || _grab.PixelHeight != h)
        {
            _grab = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            _grabPixels = new byte[w * h * 4];
        }
        _grab.Clear();
        _grab.Render(dv);
        _grab.CopyPixels(_grabPixels, w * 4, 0);
    }

    unsafe void FillPatch(Patch patch, BlurRegion b, int x, int y, int w, int h, int grabWidth, double scale, double originX, double originY)
    {
        if (patch.Shown == null || patch.Shown.PixelWidth != w || patch.Shown.PixelHeight != h)
        {
            patch.Shown = new WriteableBitmap(w, h, 96, 96, PixelFormats.Pbgra32, null);
            patch.Pixels = new byte[w * h * 4];
        }
        for (int row = 0; row < h; row++)
            Buffer.BlockCopy(_grabPixels, ((y + row) * grabWidth + x) * 4, patch.Pixels, row * w * 4, w * 4);
        fixed (byte* p = patch.Pixels)
            RegionEffects.Apply(p, w, h, w * 4, b, _s.Width, _s.Height, scale, originX, originY, patch: true);
        patch.Shown.WritePixels(new Int32Rect(0, 0, w, h), patch.Pixels, w * 4, 0);
        patch.Image.Source = patch.Shown;
    }

    // ------------------------------------------------------------------ box and handles on the video

    /// <summary>Video position inside PreviewArea: top-left of the video and DIPs per source pixel.</summary>
    (Point Origin, double K, Rect Video) VideoOnScreen()
    {
        double aw = PreviewArea.ActualWidth, ah = PreviewArea.ActualHeight;
        double s = Math.Min(aw / _s.Width, ah / _s.Height);
        var stage = SkiaSharp.SKRect.Create((float)((aw - _s.Width * s) / 2), (float)((ah - _s.Height * s) / 2), (float)(_s.Width * s), (float)(_s.Height * s));
        var vr = OverlayRenderer.VideoRect(stage, _s.Edit.Frame);
        double k = vr.Width / _fs.ViewW;
        return (new Point(vr.Left - _fs.ViewX * k, vr.Top - _fs.ViewY * k), k, new Rect(vr.Left, vr.Top, vr.Width, vr.Height));
    }

    Rect OnScreen(BlurRegion b)
    {
        var (o, k, _) = VideoOnScreen();
        return new Rect(o.X + b.X * k, o.Y + b.Y * k, b.W * k, b.H * k);
    }

    Point ToSource(Point p)
    {
        var (o, k, _) = VideoOnScreen();
        return new Point((p.X - o.X) / k, (p.Y - o.Y) / k);
    }

    void UpdateRegionHandles()
    {
        RegionOverlay.Children.Clear();
        if (_fullScreen || SelectedBlur is not { } b || !IsShowing(b) || PreviewArea.ActualWidth < 2) return;
        var (_, _, video) = VideoOnScreen();
        RegionOverlay.Clip = new RectangleGeometry(Rect.Inflate(video, HandleSize, HandleSize));
        var r = OnScreen(b);
        var accent = (Brush)FindResource("Accent");

        void Add(Shape s, Rect at)
        {
            s.Width = at.Width; s.Height = at.Height;
            Canvas.SetLeft(s, at.X); Canvas.SetTop(s, at.Y);
            RegionOverlay.Children.Add(s);
        }
        Add(new Rectangle { Stroke = Brushes.Black, StrokeThickness = 3, Opacity = 0.5 }, r);
        Shape outline = b.Ellipse ? new Ellipse() : new Rectangle();
        outline.Stroke = accent; outline.StrokeThickness = 1;
        Add(outline, r);
        if (b.Ellipse) Add(new Rectangle { Stroke = accent, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 3 } }, r);
        foreach (var (x, y) in new[] { (0.0, 0.0), (0.5, 0.0), (1.0, 0.0), (0.0, 0.5), (1.0, 0.5), (0.0, 1.0), (0.5, 1.0), (1.0, 1.0) })
            Add(new Rectangle { Fill = Brushes.White, Stroke = accent, StrokeThickness = 1 },
                new Rect(r.X + r.Width * x - HandleSize / 2, r.Y + r.Height * y - HandleSize / 2, HandleSize, HandleSize));
    }

    /// <summary>What a press at this point (PreviewArea coordinates) would grab.</summary>
    (BlurRegion? Region, Edge Edge) RegionAt(Point p)
    {
        if (_fullScreen || !VideoOnScreen().Video.Contains(p)) return (null, Edge.None);
        // the selected region first: its handles reach a little outside the box
        if (SelectedBlur is { } sel && IsShowing(sel))
        {
            var r = OnScreen(sel);
            if (Rect.Inflate(r, HandleHit, HandleHit).Contains(p))
            {
                // inside the box the resize zones take at most a quarter, so a thin box can still be moved
                double inX = Math.Min(HandleHit, r.Width / 4), inY = Math.Min(HandleHit, r.Height / 4);
                var edge = Edge.None;
                if (p.X <= r.Left + inX) edge |= Edge.Left;
                else if (p.X >= r.Right - inX) edge |= Edge.Right;
                if (p.Y <= r.Top + inY) edge |= Edge.Top;
                else if (p.Y >= r.Bottom - inY) edge |= Edge.Bottom;
                return (sel, edge == Edge.None ? Edge.Move : edge);
            }
        }
        var hit = _s.Edit.Blurs.LastOrDefault(b => IsShowing(b) && OnScreen(b).Contains(p));
        return hit == null ? (null, Edge.None) : (hit, Edge.Move);
    }

    static Cursor CursorFor(Edge e) => e switch
    {
        Edge.Move => Cursors.SizeAll,
        Edge.Left or Edge.Right => Cursors.SizeWE,
        Edge.Top or Edge.Bottom => Cursors.SizeNS,
        Edge.Left | Edge.Top or Edge.Right | Edge.Bottom => Cursors.SizeNWSE,
        Edge.Right | Edge.Top or Edge.Left | Edge.Bottom => Cursors.SizeNESW,
        _ => Cursors.Arrow,
    };

    void Preview_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(PreviewArea);
        var (region, edge) = RegionAt(p);
        if (region == null) { TogglePlay(); return; }
        if (_playing) Pause();
        if (!ReferenceEquals(region, SelectedBlur)) Timeline.SelectBlur(region);
        _regionDrag = edge;
        _regionDragStart = ToSource(p);
        _regionStartRect = new Rect(region.X, region.Y, region.W, region.H);
        _regionDragged = false;
        PreviewHost.CaptureMouse();
        _needsRedraw = true;
        e.Handled = true;
    }

    void Preview_MouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(PreviewArea);
        if (_regionDrag == Edge.None)
        {
            PreviewHost.Cursor = CursorFor(RegionAt(p).Edge);
            return;
        }
        if (SelectedBlur is not { } b) return;
        var now = ToSource(p);
        double dx = now.X - _regionDragStart.X, dy = now.Y - _regionDragStart.Y;
        if (!_regionDragged)
        {
            if (Math.Abs(dx) + Math.Abs(dy) < 2) return;
            _regionDragged = true;
            _undo.Checkpoint();
        }
        var s = _regionStartRect;
        if (_regionDrag == Edge.Move)
        {
            b.X = Math.Clamp(s.X + dx, 0, Math.Max(0, _s.Width - s.Width));
            b.Y = Math.Clamp(s.Y + dy, 0, Math.Max(0, _s.Height - s.Height));
        }
        else
        {
            double l = s.Left, t = s.Top, r = s.Right, bottom = s.Bottom;
            if (_regionDrag.HasFlag(Edge.Left)) l = Math.Clamp(l + dx, 0, r - MinRegion);
            if (_regionDrag.HasFlag(Edge.Right)) r = Math.Clamp(r + dx, l + MinRegion, _s.Width);
            if (_regionDrag.HasFlag(Edge.Top)) t = Math.Clamp(t + dy, 0, bottom - MinRegion);
            if (_regionDrag.HasFlag(Edge.Bottom)) bottom = Math.Clamp(bottom + dy, t + MinRegion, _s.Height);
            b.X = l; b.Y = t; b.W = r - l; b.H = bottom - t;
        }
        BlurEdited();
    }

    void Preview_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_regionDrag == Edge.None) return;
        _regionDrag = Edge.None;
        PreviewHost.ReleaseMouseCapture();
    }
}
