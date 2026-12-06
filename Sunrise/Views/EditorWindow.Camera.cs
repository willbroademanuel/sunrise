using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Sunrise.Model;

namespace Sunrise.Views;

/// <summary>
/// A zoom block's own camera: follow mode (or the clip's), a fixed framing picked on a mini screen, and speed.
/// Anything left unset follows Camera &amp; motion, so changing that still changes every untouched block.
/// </summary>
public partial class EditorWindow
{
    bool _framingDrag;

    ZoomSegment? SelectedZoom => Timeline.Selected;

    /// <summary>Fills the block camera controls for the selected zoom.</summary>
    void ShowBlockCamera(ZoomSegment z)
    {
        _loading = true;
        BlockFocusClip.IsChecked = z.Focus == null;
        BlockFocusCentre.IsChecked = z.Focus == ZoomFocus.Centered;
        BlockFocusEdges.IsChecked = z.Focus == ZoomFocus.EdgePan;
        BlockFocusFixed.IsChecked = z.Focus == ZoomFocus.Fixed;
        BlockSpeedSlider.Value = z.Speed ?? _s.Edit.ZoomSpeed;
        _loading = false;
        UpdateBlockCameraLabels(z);
        FramingPanel.Visibility = z.Focus == ZoomFocus.Fixed ? Visibility.Visible : Visibility.Collapsed;
        if (z.Focus == ZoomFocus.Fixed)
        {
            // show the video at the playhead; it updates live as the video plays or is scrubbed
            FramingScreen.Fill ??= new VisualBrush(VideoSource)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, _s.Width, _s.Height),
                Stretch = Stretch.Fill,
            };
            // the panel only has a width once it has been laid out
            Dispatcher.BeginInvoke(SizeFraming, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    void UpdateBlockCameraLabels(ZoomSegment z)
    {
        BlockSpeedValue.Text = z.Speed is { } sp ? $"{sp:0.0}x" : $"{_s.Edit.ZoomSpeed:0.0}x (clip)";
        BlockCameraReset.Visibility = z.HasCameraOverride ? Visibility.Visible : Visibility.Hidden;
    }

    void BlockCamera_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || SelectedZoom is not { } z) return;
        ZoomFocus? focus = BlockFocusCentre.IsChecked == true ? ZoomFocus.Centered
                         : BlockFocusEdges.IsChecked == true ? ZoomFocus.EdgePan
                         : BlockFocusFixed.IsChecked == true ? ZoomFocus.Fixed : null;
        if (focus == z.Focus) return;
        _undo.Checkpoint();
        if (focus == ZoomFocus.Fixed && z.Focus != ZoomFocus.Fixed)
        {
            // start from what the camera shows now: the playhead's view if it is inside this block, else the middle of it
            double at = _t >= z.Start && _t < z.End ? _t : (z.Start + z.End) / 2;
            var f = at == _t ? _fs : _scene.Evaluate(at);
            z.FocusX = f.ViewX + f.ViewW / 2;
            z.FocusY = f.ViewY + f.ViewH / 2;
            ClampFocus(z);
        }
        z.Focus = focus;
        z.Auto = false;   // edited by hand: auto-zoom must not replace it
        Edited(rebuildEffects: false);
        ShowBlockCamera(z);
        if (focus == ZoomFocus.Fixed && !(_t >= z.Start && _t < z.End))
            Ui.Toast(Toast, ToastText, "Move the playhead into this zoom to see its framing", 2.2);
    }

    void BlockSpeed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || SelectedZoom is not { } z) return;
        _undo.Checkpoint("blockspeed");
        z.Speed = Math.Round(BlockSpeedSlider.Value, 2);
        z.Auto = false;
        UpdateBlockCameraLabels(z);
        Edited(rebuildEffects: false);
    }

    void BlockCameraReset_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedZoom is not { } z || !z.HasCameraOverride) return;
        _undo.Checkpoint();
        z.Focus = null;
        z.Speed = null;
        Edited(rebuildEffects: false);
        ShowBlockCamera(z);
    }

    // ------------------------------------------------------------------ framing picker

    /// <summary>Keeps the view inside the screen: the centre can't be closer to an edge than half the view.</summary>
    void ClampFocus(ZoomSegment z)
    {
        double hw = _s.Width / 2.0 / Math.Max(1, z.Level), hh = _s.Height / 2.0 / Math.Max(1, z.Level);
        z.FocusX = Math.Clamp(z.FocusX, hw, _s.Width - hw);
        z.FocusY = Math.Clamp(z.FocusY, hh, _s.Height - hh);
    }

    void Framing_SizeChanged(object sender, SizeChangedEventArgs e) => SizeFraming();

    /// <summary>Gives the mini screen the recording's shape at the panel's current width.</summary>
    void SizeFraming()
    {
        double w = FramingPanel.ActualWidth;
        if (w < 2) return;
        double h = Math.Round((w - 2) * _s.Height / Math.Max(1, _s.Width)) + 2;
        if (Math.Abs(FramingHost.Height - h) > 0.5) FramingHost.Height = h;
        UpdateFramingBox();
    }

    /// <summary>Draws the part of the screen the selected fixed zoom shows, dimming the rest.</summary>
    void UpdateFramingBox()
    {
        if (SelectedZoom is not { Focus: ZoomFocus.Fixed } z || FramingHost.ActualWidth < 2) return;
        double inner = FramingHost.ActualWidth - 2;            // inside the 1 px border
        double k = inner / _s.Width, ih = _s.Height * k;
        double vw = _s.Width / Math.Max(1, z.Level) * k, vh = _s.Height / Math.Max(1, z.Level) * k;
        var box = new Rect(z.FocusX * k - vw / 2, z.FocusY * k - vh / 2, vw, vh);
        FramingBox.Width = box.Width; FramingBox.Height = box.Height;
        Canvas.SetLeft(FramingBox, box.X); Canvas.SetTop(FramingBox, box.Y);
        FramingDim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, inner, ih)), new RectangleGeometry(box));
    }

    void MoveFramingTo(Point p)
    {
        if (SelectedZoom is not { Focus: ZoomFocus.Fixed } z) return;
        double k = (FramingHost.ActualWidth - 2) / _s.Width;
        if (k <= 0) return;
        z.FocusX = p.X / k;
        z.FocusY = p.Y / k;
        ClampFocus(z);
        UpdateFramingBox();
        Edited(rebuildEffects: false);
    }

    void Framing_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (SelectedZoom is not { Focus: ZoomFocus.Fixed }) return;
        _undo.Checkpoint();
        _framingDrag = true;
        FramingHost.CaptureMouse();
        MoveFramingTo(e.GetPosition(FramingCanvas));
        e.Handled = true;
    }

    void Framing_MouseMove(object sender, MouseEventArgs e)
    {
        if (_framingDrag) MoveFramingTo(e.GetPosition(FramingCanvas));
    }

    void Framing_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_framingDrag) return;
        _framingDrag = false;
        FramingHost.ReleaseMouseCapture();
    }
}
