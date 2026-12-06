using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Sunrise.Rendering;
using Sunrise.Services;

namespace Sunrise.Views;

/// <summary>
/// Trim an imported audio file before it goes into the sound library: pick the part to keep, where it "hits"
/// (the instant that lands on the click or zoom), and whether to even out its volume.
/// </summary>
internal sealed class SoundTrimDialog : Window
{
    const double MaxLoad = 30; // seconds read from the file

    readonly float[] _samples;
    readonly WaveTrimView _wave;
    readonly TextBox _name;
    readonly RadioButton _asClick, _asWhoosh;
    readonly CheckBox _normalize;
    readonly TextBlock _info, _warning;
    readonly Button _play;
    readonly DispatcherTimer _timer;

    public SoundEntry? Saved { get; private set; }

    public static SoundEntry? Show(Window owner, string file, SoundKind kind)
    {
        float[] samples;
        try { samples = SoundLibrary.ReadMono(file, MaxLoad); }
        catch (Exception ex)
        {
            MessageBox.Show(owner, $"Sunrise can't read this file.\n\n{ex.Message}", "Add sound", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        if (samples.Length < SoundFx.Rate / 100)
        {
            MessageBox.Show(owner, "This file has no sound in it.", "Add sound", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        var dlg = new SoundTrimDialog(owner, Path.GetFileNameWithoutExtension(file), samples, kind);
        dlg.ShowDialog();
        return dlg.Saved;
    }

    SoundTrimDialog(Window owner, string name, float[] samples, SoundKind kind)
    {
        _samples = samples;
        Owner = owner;
        Title = "Add sound";
        Width = 760;
        FontSize = 13;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Res<Brush>("Panel");
        Foreground = Res<Brush>("Text");
        FontFamily = Res<FontFamily>("Body");

        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        Content = root;

        root.Children.Add(new TextBlock { Text = "Trim your sound", FontFamily = Res<FontFamily>("Display"), FontSize = 20, FontWeight = FontWeights.SemiBold });
        root.Children.Add(Muted("Keep just the part you want. It's saved in your library and works in every project.", 0, 4, 0, 16));

        // name + kind
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var nameCol = new StackPanel { Margin = new Thickness(0, 0, 20, 0) };
        nameCol.Children.Add(Muted("Name", 0, 0, 0, 4));
        _name = new TextBox { Text = name, Padding = new Thickness(8, 6, 8, 6) };
        nameCol.Children.Add(_name);
        top.Children.Add(nameCol);
        var kindCol = new StackPanel();
        Grid.SetColumn(kindCol, 1);
        kindCol.Children.Add(Muted("Use it for", 0, 0, 0, 4));
        var kinds = new StackPanel { Orientation = Orientation.Horizontal };
        _asClick = new RadioButton { Content = "Mouse clicks", GroupName = "kind", Style = Res<Style>("ChoiceToggle"), Margin = new Thickness(0, 0, 6, 0) };
        _asWhoosh = new RadioButton { Content = "Zoom whoosh", GroupName = "kind", Style = Res<Style>("ChoiceToggle") };
        (kind == SoundKind.Click ? _asClick : _asWhoosh).IsChecked = true;
        _asClick.Checked += (_, _) => KindChanged();
        _asWhoosh.Checked += (_, _) => KindChanged();
        kinds.Children.Add(_asClick);
        kinds.Children.Add(_asWhoosh);
        kindCol.Children.Add(kinds);
        top.Children.Add(kindCol);
        root.Children.Add(top);

        // waveform
        _wave = new WaveTrimView(samples) { Height = 170, Margin = new Thickness(0, 18, 0, 0) };
        _wave.Changed += () =>
        {
            if (!_wave.HitMovedByUser) _wave.Hit = FindHit(Kind);
            UpdateInfo();
        };
        _wave.SeekRequested += t => PlayFrom(t);
        root.Children.Add(_wave);
        root.Children.Add(Muted("Drag the edges to trim. The orange HIT line is the instant that lands exactly on the click or zoom.  " +
                                "Scroll to zoom, Shift+scroll to move, click to listen from a point.", 0, 8, 0, 0, 11.5));

        // tools
        var tools = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        _play = new Button { Style = Res<Style>("OutlineButton"), Padding = new Thickness(10, 5, 10, 5), ToolTip = "Play the selection (Space)" };
        _play.Click += (_, _) => TogglePlay();
        var trim = new Button { Content = "Trim silence", Style = Res<Style>("OutlineButton"), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(8, 0, 0, 0),
                                ToolTip = "Cut the quiet parts at the start and end" };
        trim.Click += (_, _) => { AutoTrim(); _wave.ZoomToSelection(); };
        var fit = new Button { Content = "Show all", Style = Res<Style>("GhostButton"), Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(8, 0, 0, 0) };
        fit.Click += (_, _) => _wave.ShowAll();
        tools.Children.Add(_play);
        tools.Children.Add(trim);
        tools.Children.Add(fit);
        _info = new TextBlock { Foreground = Res<Brush>("Muted"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        tools.Children.Add(_info);
        root.Children.Add(tools);

        _normalize = new CheckBox { Content = "Even out the volume (normalize)", IsChecked = true, Margin = new Thickness(0, 14, 0, 0),
                                    ToolTip = "Makes quiet and loud files play at the same level; use the volume sliders in the editor to balance." };
        root.Children.Add(_normalize);
        _warning = new TextBlock { Foreground = Res<Brush>("Accent"), FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap,
                                   Visibility = Visibility.Collapsed };
        root.Children.Add(_warning);
        if (samples.Length >= MaxLoad * SoundFx.Rate - 1)
        {
            _warning.Text = $"Only the first {MaxLoad:0} seconds of this file were loaded.";
            _warning.Visibility = Visibility.Visible;
        }

        // buttons
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Style = Res<Style>("OutlineButton"), Margin = new Thickness(0, 0, 10, 0), Padding = new Thickness(12, 5, 12, 5) };
        var save = new Button { Content = "Save to library", IsDefault = true, Style = Res<Style>("SunriseButton"), Padding = new Thickness(14, 6, 14, 6) };
        save.Click += (_, _) => SaveAndClose();
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        root.Children.Add(buttons);

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
        _timer.Tick += (_, _) =>
        {
            var p = ClipPlayer.Position;
            _wave.Playhead = p;
            if (p == null) { _timer.Stop(); UpdatePlayButton(); }
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Space && !_name.IsKeyboardFocused) { TogglePlay(); e.Handled = true; }
        };
        Closed += (_, _) => { ClipPlayer.Stop(); _timer.Stop(); };
        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };

        AutoTrim();
        _wave.ZoomToSelection();
        UpdatePlayButton();
    }

    SoundKind Kind => _asClick.IsChecked == true ? SoundKind.Click : SoundKind.Whoosh;

    void KindChanged()
    {
        if (_wave == null) return;
        if (!_wave.HitMovedByUser) _wave.Hit = FindHit(Kind);
        UpdateInfo();
    }

    // ------------------------------------------------------------------ analysis

    double Peak(int a, int b)
    {
        float p = 0;
        for (int i = a; i < b; i++) p = Math.Max(p, Math.Abs(_samples[i]));
        return p;
    }

    /// <summary>Selects from the first to the last audible sample, with a short tail, capped at the library limit.</summary>
    void AutoTrim()
    {
        double peak = Peak(0, _samples.Length);
        double thr = Math.Max(peak * 0.03, 0.0008);
        int first = Array.FindIndex(_samples, x => Math.Abs(x) > thr);
        int last = Array.FindLastIndex(_samples, x => Math.Abs(x) > thr);
        if (first < 0) { first = 0; last = _samples.Length - 1; }
        int start = Math.Max(0, first - SoundFx.Rate * 3 / 1000);
        int end = Math.Min(_samples.Length, last + SoundFx.Rate * 40 / 1000);
        end = Math.Min(end, start + (int)(SoundLibrary.MaxLength * SoundFx.Rate));
        _wave.SetSelection(start / (double)SoundFx.Rate, end / (double)SoundFx.Rate);
        _wave.Hit = FindHit(Kind);
        _wave.HitMovedByUser = false;
        UpdateInfo();
    }

    /// <summary>Clicks hit at their onset; whooshes at their loudest moment.</summary>
    double FindHit(SoundKind kind)
    {
        int a = (int)(_wave.SelStart * SoundFx.Rate), b = (int)(_wave.SelEnd * SoundFx.Rate);
        a = Math.Clamp(a, 0, _samples.Length);
        b = Math.Clamp(b, a, _samples.Length);
        if (b - a < 16) return _wave.SelStart;
        double peak = Peak(a, b);
        if (kind == SoundKind.Click)
        {
            for (int i = a; i < b; i++)
                if (Math.Abs(_samples[i]) > peak * 0.3) return i / (double)SoundFx.Rate;
            return _wave.SelStart;
        }
        int win = SoundFx.Rate * 30 / 1000, hop = win / 4, best = a;
        double bestE = -1;
        for (int i = a; i + win <= b; i += hop)
        {
            double e = 0;
            for (int j = i; j < i + win; j++) e += _samples[j] * _samples[j];
            if (e > bestE) { bestE = e; best = i + win / 2; }
        }
        return best / (double)SoundFx.Rate;
    }

    // ------------------------------------------------------------------ ui

    void UpdateInfo()
    {
        if (_info == null) return;
        double len = _wave.SelEnd - _wave.SelStart;
        _info.Text = $"{len:0.00} s selected   ·   hits at +{Math.Max(0, _wave.Hit - _wave.SelStart):0.000} s";
        string? warn = null;
        if (len > SoundLibrary.MaxLength + 1e-6) warn = $"Sounds can be up to {SoundLibrary.MaxLength:0} seconds; shorten the selection.";
        else if (Kind == SoundKind.Click && len > 1.0) warn = "Click sounds are usually well under a second; long ones overlap when clicks are close together.";
        else if (Kind == SoundKind.Whoosh && len > 3.0) warn = "Whooshes over 3 seconds can run into the next zoom.";
        if (warn != null) { _warning.Text = warn; _warning.Visibility = Visibility.Visible; }
        else if (!_warning.Text.StartsWith("Only")) _warning.Visibility = Visibility.Collapsed;
    }

    void TogglePlay()
    {
        if (ClipPlayer.IsPlaying) { ClipPlayer.Stop(); _wave.Playhead = null; UpdatePlayButton(); return; }
        PlayFrom(_wave.SelStart);
    }

    void PlayFrom(double t)
    {
        int a = (int)(Math.Clamp(t, 0, _wave.SelEnd) * SoundFx.Rate);
        if (t >= _wave.SelEnd - 0.01) a = (int)(_wave.SelStart * SoundFx.Rate);
        int b = (int)(_wave.SelEnd * SoundFx.Rate);
        ClipPlayer.Play(_samples, a, b, (float)Gain());
        _timer.Start();
        UpdatePlayButton();
    }

    double Gain()
    {
        if (_normalize.IsChecked != true) return 1;
        double p = Peak((int)(_wave.SelStart * SoundFx.Rate), Math.Min(_samples.Length, (int)(_wave.SelEnd * SoundFx.Rate)));
        return p < 1e-4 ? 1 : 0.89 / p; // -1 dBFS
    }

    void UpdatePlayButton()
    {
        bool playing = ClipPlayer.IsPlaying;
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Style = Res<Style>("Icon"), Text = playing ? "" : "", Margin = new Thickness(0, 0, 8, 0) });
        sp.Children.Add(new TextBlock { Text = playing ? "Stop" : "Play selection" });
        _play.Content = sp;
    }

    void SaveAndClose()
    {
        double len = _wave.SelEnd - _wave.SelStart;
        if (len > SoundLibrary.MaxLength + 1e-6 || len < 0.01) { UpdateInfo(); _warning.Visibility = Visibility.Visible; return; }
        int a = (int)(_wave.SelStart * SoundFx.Rate), b = Math.Min(_samples.Length, (int)(_wave.SelEnd * SoundFx.Rate));
        var outp = new float[b - a];
        float g = (float)Gain();
        for (int i = 0; i < outp.Length; i++) outp[i] = _samples[a + i] * g;
        // tiny fades so cut edges never pop; the fade-in stays shorter than a click's attack
        int fin = Math.Min(outp.Length / 4, SoundFx.Rate / 2000), fout = Math.Min(outp.Length / 3, SoundFx.Rate * (Kind == SoundKind.Click ? 8 : 25) / 1000);
        for (int i = 0; i < fin; i++) outp[i] *= i / (float)fin;
        for (int i = 0; i < fout; i++) outp[outp.Length - 1 - i] *= i / (float)fout;
        try
        {
            Saved = SoundLibrary.Add(outp, _name.Text, Kind, Math.Clamp(_wave.Hit - _wave.SelStart, 0, len));
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The sound couldn't be saved.\n\n" + ex.Message, "Add sound", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    static T Res<T>(string key) => (T)Application.Current.Resources[key];

    static TextBlock Muted(string text, double l, double t, double r, double b, double size = 12.5) => new()
    {
        Text = text, Foreground = Res<Brush>("Muted"), FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(l, t, r, b),
    };
}

/// <summary>Waveform with a trim selection, draggable edges, a draggable hit marker and a playhead.</summary>
internal sealed class WaveTrimView : FrameworkElement
{
    readonly float[] _s;
    readonly double _dur;
    double _v0, _v1; // visible range (s)
    enum Drag { None, Start, End, Hit, New }
    Drag _drag;
    double _anchor;
    Point _down;

    public double SelStart { get; private set; }
    public double SelEnd { get; private set; }
    double _hit;
    public double Hit { get => _hit; set { _hit = Math.Clamp(value, SelStart, SelEnd); InvalidateVisual(); } }
    public bool HitMovedByUser { get; set; }
    double? _playhead;
    public double? Playhead { get => _playhead; set { _playhead = value; InvalidateVisual(); } }

    public event Action? Changed;
    public event Action<double>? SeekRequested;

    const double RulerH = 18, Pad = 14; // side room so the edge grips and HIT tag are never cut off

    public WaveTrimView(float[] samples)
    {
        _s = samples;
        _dur = samples.Length / (double)SoundFx.Rate;
        _v0 = 0;
        _v1 = _dur;
        SelEnd = _dur;
        Cursor = Cursors.IBeam;
        Focusable = false;
    }

    public void SetSelection(double a, double b)
    {
        SelStart = Math.Clamp(Math.Min(a, b), 0, _dur);
        SelEnd = Math.Clamp(Math.Max(a, b), 0, _dur);
        _hit = Math.Clamp(_hit, SelStart, SelEnd);
        InvalidateVisual();
        Changed?.Invoke();
    }

    public void ShowAll() { _v0 = 0; _v1 = _dur; InvalidateVisual(); }

    public void ZoomToSelection()
    {
        double len = Math.Max(0.05, SelEnd - SelStart), pad = len * 0.25;
        _v0 = Math.Max(0, SelStart - pad);
        _v1 = Math.Min(_dur, SelEnd + pad);
        InvalidateVisual();
    }

    double Usable => Math.Max(1, ActualWidth - 2 * Pad);
    double X(double t) => Pad + (t - _v0) / (_v1 - _v0) * Usable;
    double T(double x) => Math.Clamp(_v0 + (x - Pad) / Usable * (_v1 - _v0), 0, _dur);

    static readonly Brush Bg = Frozen(new SolidColorBrush(Color.FromRgb(0x10, 0x15, 0x1C)));
    static readonly Brush SelBg = Frozen(new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0x8A, 0x3D)));
    static readonly Brush WaveIn = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xB2, 0x7A)));
    static readonly Brush WaveOut = Frozen(new SolidColorBrush(Color.FromRgb(0x4A, 0x55, 0x64)));
    static readonly Brush Accent = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x3D)));
    static readonly Brush Edge = Frozen(new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF7)));
    static readonly Brush TickText = Frozen(new SolidColorBrush(Color.FromRgb(0x8C, 0x97, 0xA8)));
    static readonly Pen EdgePen = Frozen(new Pen(Edge, 2));
    static readonly Pen HitPen = Frozen(new Pen(Accent, 1.5) { DashStyle = new DashStyle(new double[] { 3, 2 }, 0) });
    static readonly Pen PlayPen = Frozen(new Pen(Brushes.White, 1));
    static readonly Pen TickPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x50, 0x8C, 0x97, 0xA8)), 1));
    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, wh = h - RulerH;
        if (w < 2) return;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), 3, 3));
        dc.DrawRectangle(Bg, null, new Rect(0, 0, w, h));

        double sx = X(SelStart), ex = X(SelEnd);
        dc.DrawRectangle(SelBg, null, new Rect(Math.Max(0, sx), 0, Math.Max(0, Math.Min(w, ex) - Math.Max(0, sx)), wh));

        // waveform: one min/max bar per pixel column
        double mid = wh / 2, amp = wh / 2 - 6;
        double perPx = (_v1 - _v0) * SoundFx.Rate / Usable;
        for (int px = 0; px < (int)Usable; px++)
        {
            int a = (int)(_v0 * SoundFx.Rate + px * perPx), b = (int)(_v0 * SoundFx.Rate + (px + 1) * perPx);
            a = Math.Clamp(a, 0, _s.Length); b = Math.Clamp(Math.Max(b, a + 1), 0, _s.Length);
            if (a >= b) continue;
            float lo = 0, hi = 0;
            int step = Math.Max(1, (b - a) / 400); // cap work per column when zoomed far out
            for (int i = a; i < b; i += step) { float v = _s[i]; if (v < lo) lo = v; if (v > hi) hi = v; }
            double y0 = mid - hi * amp, y1 = mid - lo * amp;
            if (y1 - y0 < 1) { y0 -= 0.5; y1 += 0.5; }
            double t = (a + b) * 0.5 / SoundFx.Rate;
            dc.DrawRectangle(t >= SelStart && t <= SelEnd ? WaveIn : WaveOut, null, new Rect(Pad + px, y0, 1, y1 - y0));
        }

        // ruler
        double span = _v1 - _v0;
        double step2 = NiceStep(span / Math.Max(1, Usable / 90));
        for (double t = Math.Ceiling(_v0 / step2) * step2; t <= _v1; t += step2)
        {
            double x = X(t);
            dc.DrawLine(TickPen, new Point(x, wh), new Point(x, wh + 4));
            var label = new FormattedText(step2 < 0.1 ? $"{t:0.00}s" : $"{t:0.0}s", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                          new Typeface("Segoe UI"), 10, TickText, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(label, new Point(x + 3, wh + 2));
        }

        // edges with grips
        foreach (var x in new[] { sx, ex })
        {
            if (x < -4 || x > w + 4) continue;
            dc.DrawLine(EdgePen, new Point(x, 0), new Point(x, wh));
            dc.DrawRoundedRectangle(Edge, null, new Rect(x - 4, wh / 2 - 12, 8, 24), 1, 1);
        }

        // hit marker
        double hx = X(_hit);
        if (hx >= -4 && hx <= w + 4)
        {
            dc.DrawLine(HitPen, new Point(hx, 14), new Point(hx, wh));
            var tag = new FormattedText("HIT", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                                        9.5, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var r = new Rect(Math.Clamp(hx - tag.Width / 2 - 5, 1, Math.Max(1, w - tag.Width - 11)), 1, tag.Width + 10, 14);
            dc.DrawRoundedRectangle(Accent, null, r, 2, 2);
            dc.DrawText(tag, new Point(r.X + 5, r.Y + 0.5));
        }

        if (_playhead is double p)
        {
            double px2 = X(p);
            dc.DrawLine(PlayPen, new Point(px2, 0), new Point(px2, wh));
        }
        dc.Pop();
    }

    static double NiceStep(double raw)
    {
        foreach (var s in new[] { 0.001, 0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10 })
            if (s >= raw) return s;
        return 10;
    }

    Drag HitTest(Point p)
    {
        double hx = X(_hit);
        if (p.Y < 18 && Math.Abs(p.X - hx) < 14) return Drag.Hit;
        if (Math.Abs(p.X - X(SelStart)) < 7) return Drag.Start;
        if (Math.Abs(p.X - X(SelEnd)) < 7) return Drag.End;
        if (Math.Abs(p.X - hx) < 5) return Drag.Hit;
        return Drag.None;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_drag == Drag.None)
        {
            Cursor = HitTest(p) switch { Drag.Start or Drag.End or Drag.Hit => Cursors.SizeWE, _ => Cursors.IBeam };
            return;
        }
        double t = T(p.X);
        switch (_drag)
        {
            case Drag.Start: SetSelection(Math.Min(t, SelEnd - 0.005), SelEnd); break;
            case Drag.End: SetSelection(SelStart, Math.Max(t, SelStart + 0.005)); break;
            case Drag.Hit: HitMovedByUser = true; Hit = t; Changed?.Invoke(); break;
            case Drag.New when Math.Abs(p.X - _down.X) > 3: SetSelection(_anchor, t); break;
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _down = e.GetPosition(this);
        _drag = HitTest(_down);
        if (_drag == Drag.None) { _drag = Drag.New; _anchor = T(_down.X); }
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_drag == Drag.New && Math.Abs(p.X - _down.X) <= 3) SeekRequested?.Invoke(T(p.X)); // a click: listen from here
        _drag = Drag.None;
        ReleaseMouseCapture();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        double span = _v1 - _v0;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            double shift = -Math.Sign(e.Delta) * span * 0.15;
            shift = Math.Clamp(shift, -_v0, _dur - _v1);
            _v0 += shift; _v1 += shift;
        }
        else
        {
            double at = T(e.GetPosition(this).X);
            double ns = Math.Clamp(span * (e.Delta > 0 ? 0.8 : 1.25), 0.02, _dur);
            double f = (at - _v0) / span;
            _v0 = Math.Clamp(at - ns * f, 0, _dur - ns);
            _v1 = _v0 + ns;
        }
        InvalidateVisual();
        e.Handled = true;
    }
}
