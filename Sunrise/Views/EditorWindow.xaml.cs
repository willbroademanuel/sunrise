using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Sunrise.Model;
using Sunrise.Rendering;
using Sunrise.Services;
using SkiaSharp;

namespace Sunrise.Views;

public partial class EditorWindow : Window
{
    public enum NextAction { Home, NewRecording, OpenProject }
    /// <summary>What the launcher should do after this window closes.</summary>
    public NextAction Next { get; private set; } = NextAction.Home;
    public string? NextFolder { get; private set; }

    readonly Session _s;
    readonly Scene _scene;
    readonly UndoManager _undo;
    readonly AudioPreview _audio;
    readonly Stopwatch _clock = new();
    readonly DispatcherTimer _saveTimer;
    EditTimeline _tl;
    FrameState _fs;
    double _t, _playBase, _lastDrawnT = -1;
    bool _playing, _loading = true, _needsRedraw = true, _dirty;
    CancellationTokenSource? _exportCts;
    string? _lastOutput;
    WriteableBitmap? _overlayBmp;
    bool _loop, _fullScreen, _syncZoomSlider;
    (double Len, double Level)? _zoomClipboard;
    WindowState _stateBeforeFull;

    public EditorWindow(Session s)
    {
        _s = s;
        InitializeComponent();
        CompactCombos();
        MainMenu.AddHandler(MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is MenuItem m) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => AlignShortcuts(m));
        }));
        Ui.FitToScreen(this);
        WindowState = WindowState.Maximized;
        _scene = new Scene(s);
        _tl = new EditTimeline(s.Edit, s.Duration);
        _fs = _scene.Evaluate(0);
        _audio = new AudioPreview(s);
        _undo = new UndoManager(() => _s.Edit.ToJson(), RestoreEdits);
        _undo.Changed += UpdateUndoButtons;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.8) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };

        Stage.Width = s.Width; Stage.Height = s.Height;
        BgRect.Width = s.Width; BgRect.Height = s.Height;
        Media.Width = s.Width; Media.Height = s.Height;

        Timeline.Session = s;
        Timeline.FollowPlayhead = true;
        Timeline.SeekRequested += t => Seek(t);
        Timeline.EditStarting += () => _undo.Checkpoint();
        Timeline.EditsChanged += () => Edited(rebuildEffects: true);
        Timeline.SelectionChanged += OnSelectionChanged;
        Timeline.ViewChanged += SyncZoomSlider;
        Timeline.MenuRequested += ShowTimelineMenu;

        UpdateTitle();
        LoadControls();
        UpdateUndoButtons();
        BuildShortcutSheet();
        _ = LoadWaveformAsync();
        _ = LoadFilmstripAsync();
        ApplyLayout();
        SetupCollapsibleCards();
        Loaded += (_, _) => SyncZoomSlider();

        Media.Source = new Uri(s.VideoPath);
        Media.MediaOpened += OnMediaOpened;
        Media.MediaFailed += OnMediaFailed;
        Media.Play();
        Media.Pause();

        CompositionTarget.Rendering += OnRendering;
        PreviewKeyDown += OnKey;
        PreviewArea.SizeChanged += (_, _) => _needsRedraw = true;
        SetupBlurEditing();
        Closing += OnClosing;
        SoundLibrary.Changed += FillSoundCombos;
    }

    async Task LoadWaveformAsync()
    {
        var wf = await Task.Run(() => Waveform.Compute(_s));
        Timeline.Waveform = wf;
        Timeline.InvalidateVisual();
    }

    async Task LoadFilmstripAsync()
    {
        var strip = await Filmstrip.LoadAsync(_s);
        if (strip == null) return;
        Timeline.Strip = strip;
        Timeline.InvalidateVisual();
    }

    // ================================================================== layout (resizable, remembered)

    void ApplyLayout()
    {
        var a = AppSettings.Current;
        InspectorCol.Width = new GridLength(Math.Clamp(a.InspectorWidth, InspectorCol.MinWidth, InspectorCol.MaxWidth));
        TimelineRow.Height = new GridLength(Math.Clamp(a.TimelineAreaHeight, TimelineRow.MinHeight, TimelineRow.MaxHeight));
        Timeline.SnapEnabled = a.TimelineSnap;
        SnapToggle.IsChecked = SnapMenu.IsChecked = a.TimelineSnap;
        SetInspectorVisible(a.ShowInspector, save: false);
        UpdateToastPosition();
    }

    void SaveLayout()
    {
        var a = AppSettings.Current;
        if (InspectorCol.ActualWidth > 0) a.InspectorWidth = InspectorCol.ActualWidth;
        if (TimelineRow.ActualHeight > 0) a.TimelineAreaHeight = TimelineRow.ActualHeight;
        a.Save();
    }

    void UpdateToastPosition() => Toast.Margin = new Thickness(0, 0, 0, (_fullScreen ? 0 : TimelineRow.Height.Value) + 28);

    void Splitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        SaveLayout();
        UpdateToastPosition();
    }

    void SetInspectorVisible(bool show, bool save = true)
    {
        // the settings panel's column keeps its width (so it comes back the same size); hiding it gives the preview the room
        InspectorHost.Visibility = InspectorSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            InspectorCol.MinWidth = 270;
            InspectorCol.Width = new GridLength(Math.Clamp(AppSettings.Current.InspectorWidth, 270, InspectorCol.MaxWidth));
            SplitCol.Width = new GridLength(5);
        }
        else
        {
            if (InspectorCol.ActualWidth > 0 && save) AppSettings.Current.InspectorWidth = InspectorCol.ActualWidth;
            InspectorCol.MinWidth = 0;
            InspectorCol.Width = new GridLength(0);
            SplitCol.Width = new GridLength(0);
        }
        InspectorToggle.IsChecked = !show; // "wide preview" is on when the panel is hidden
        InspectorMenu.IsChecked = show;
        _needsRedraw = true;
        if (save)
        {
            AppSettings.Current.ShowInspector = show;
            AppSettings.Current.Save();
        }
    }

    void ToggleInspector()
    {
        bool show = InspectorHost.Visibility != Visibility.Visible;
        SetInspectorVisible(show);
        if (!show) Ui.Toast(Toast, ToastText, "Wide preview  ·  press T to bring the settings back", 1.6);
    }

    void ToggleFullScreen()
    {
        _fullScreen = !_fullScreen;
        var vis = _fullScreen ? Visibility.Collapsed : Visibility.Visible;
        TopBar.Visibility = TimelineArea.Visibility = TimelineSplitter.Visibility = vis;
        if (_fullScreen)
        {
            InspectorHost.Visibility = InspectorSplitter.Visibility = Visibility.Collapsed;
            TopRow.Height = new GridLength(0);
            SplitRow.Height = new GridLength(0);
            TimelineRow.MinHeight = 0;
            TimelineRow.Height = new GridLength(0);
            Grid.SetColumnSpan(PreviewHost, 3);
            PreviewArea.Margin = new Thickness(0);
            PreviewHost.Background = Brushes.Black;
            _stateBeforeFull = WindowState;
            WindowStyle = WindowStyle.None;
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal; // re-maximize so it covers the taskbar
            WindowState = WindowState.Maximized;
            Ui.Toast(Toast, ToastText, "Full screen  ·  Space plays  ·  Esc or F to exit", 1.8);
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _stateBeforeFull;
            TopRow.Height = GridLength.Auto;
            SplitRow.Height = new GridLength(5);
            TimelineRow.MinHeight = 214;
            TimelineRow.Height = new GridLength(Math.Clamp(AppSettings.Current.TimelineAreaHeight, 214, TimelineRow.MaxHeight));
            Grid.SetColumnSpan(PreviewHost, 1);
            PreviewArea.Margin = new Thickness(10);
            PreviewHost.Background = new SolidColorBrush(Color.FromRgb(0x07, 0x09, 0x0C));
            SetInspectorVisible(AppSettings.Current.ShowInspector, save: false);
        }
        UpdateToastPosition();
        _needsRedraw = true;
    }

    void ResetLayout()
    {
        var a = AppSettings.Current;
        a.InspectorWidth = 330;
        a.TimelineAreaHeight = 236;
        a.ShowInspector = true;
        a.CollapsedCards.Clear();
        a.Save();
        if (_fullScreen) ToggleFullScreen();
        ApplyLayout();
        foreach (var (_, set) in _cards) set(false);
        Timeline.ZoomToFit();
    }

    /// <summary>28 px drop-downs. Built on the Fluent style in code, for the same reason as Ui.CompactControls.</summary>
    void CompactCombos()
    {
        if (TryFindResource(typeof(ComboBox)) is not Style fluent) return;
        var style = new Style(typeof(ComboBox), fluent);
        style.Setters.Add(new Setter(MinHeightProperty, 28.0));
        style.Setters.Add(new Setter(HeightProperty, 28.0));
        style.Setters.Add(new Setter(PaddingProperty, new Thickness(8, 2, 0, 2)));
        Resources[typeof(ComboBox)] = style;
    }

    /// <summary>The stock template drops the shortcut text of checkable menu items below their label.</summary>
    static void AlignShortcuts(MenuItem menu)
    {
        foreach (var item in menu.Items.OfType<MenuItem>().Where(i => i.IsCheckable && !string.IsNullOrEmpty(i.InputGestureText)))
            Center(item, item.InputGestureText);

        static void Center(DependencyObject d, string text)
        {
            if (d is TextBlock t && t.Text == text)
            {
                t.VerticalAlignment = VerticalAlignment.Center;
                t.Margin = new Thickness(t.Margin.Left, 0, t.Margin.Right, 0);
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Center(VisualTreeHelper.GetChild(d, i), text);
        }
    }

    // ---- collapsible settings cards (click a card's title) ----

    readonly List<(string Key, Action<bool> Set)> _cards = new();

    void SetupCollapsibleCards()
    {
        foreach (var card in InspectorStack.Children.OfType<Border>())
        {
            if (card == SelectionCard || card.Child is not StackPanel body || body.Children.Count < 2 || body.Children[0] is not StackPanel head) continue;
            string key = head.Children.OfType<TextBlock>().Last().Text;
            var chevron = new TextBlock
            {
                Style = (Style)FindResource("Icon"), FontSize = 9, Foreground = (Brush)FindResource("Muted"),
                Margin = new Thickness(6, 0, 0, 8), VerticalAlignment = VerticalAlignment.Center,
            };
            head.Children.Add(chevron);
            head.Background = Brushes.Transparent; // whole title row is clickable
            head.Cursor = Cursors.Hand;
            head.ToolTip = "Click to collapse or expand";
            void Set(bool collapsed)
            {
                for (int i = 1; i < body.Children.Count; i++)
                    if (body.Children[i] is UIElement el) el.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
                head.Margin = new Thickness(0, 0, 0, collapsed ? -8 : 0);
                chevron.Text = collapsed ? "\uE76C" : "\uE70D";
                if (!collapsed) UpdateValueLabels(); // restores panels that hide themselves (follow zoom etc.)
            }
            _cards.Add((key, Set));
            Set(AppSettings.Current.CollapsedCards.Contains(key));
            head.MouseLeftButtonUp += (_, _) =>
            {
                var list = AppSettings.Current.CollapsedCards;
                bool collapse = !list.Contains(key);
                if (collapse) list.Add(key); else list.Remove(key);
                AppSettings.Current.Save();
                Set(collapse);
            };
        }
    }

    // ---- timeline zoom slider <-> timeline ----

    void SyncZoomSlider()
    {
        _syncZoomSlider = true;
        TimelineZoomSlider.Value = Timeline.ZoomFraction;
        _syncZoomSlider = false;
    }

    void TimelineZoomSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncZoomSlider || !IsLoaded) return;
        Timeline.SetZoomFraction(e.NewValue);
    }

    void SetSnap(bool on)
    {
        Timeline.SnapEnabled = on;
        SnapToggle.IsChecked = SnapMenu.IsChecked = on;
        AppSettings.Current.TimelineSnap = on;
        AppSettings.Current.Save();
    }

    // ================================================================== controls <-> edits

    void LoadControls()
    {
        _loading = true;
        var e = _s.Edit;
        AutoZoomCheck.IsChecked = e.AutoZoom;
        ZoomSpeedSlider.Value = e.ZoomSpeed;
        ShowCursorCheck.IsChecked = e.ShowCursor;
        CursorSizeSlider.Value = e.CursorScale;
        SmoothingSlider.Value = e.CursorSmoothing;
        TiltSlider.Value = e.CursorTilt;
        BlurSlider.Value = e.MotionBlur;
        FollowCheck.IsChecked = e.AutoFollow;
        CenteredRadio.IsChecked = e.Follow == CameraFollow.Centered;
        EdgePanRadio.IsChecked = e.Follow == CameraFollow.EdgePan;
        FollowSlider.Value = e.FollowLevel;
        HideIdleCheck.IsChecked = e.HideIdleCursor;
        RipplesCheck.IsChecked = e.ShowClickRipples;
        ShortcutsCheck.IsChecked = e.ShowShortcuts;
        FrameCombo.SelectedIndex = e.Frame == FrameStyle.Padded ? 1 : 0;

        bool hasMic = _s.MicPath != null && File.Exists(_s.MicPath);
        bool hasSys = _s.SystemAudioPath != null && File.Exists(_s.SystemAudioPath);
        MicPanel.Visibility = hasMic ? Visibility.Visible : Visibility.Collapsed;
        SystemPanel.Visibility = hasSys ? Visibility.Visible : Visibility.Collapsed;
        MicSlider.Value = e.MicVolume;
        CleanVoiceCheck.IsChecked = e.CleanVoice;
        SystemSlider.Value = e.SystemVolume;
        ClicksCheck.IsChecked = e.MixClicks;
        ClickSlider.Value = e.ClickVolume;
        WhooshCheck.IsChecked = e.MixWhooshes;
        WhooshSlider.Value = e.WhooshVolume;
        FillSoundCombos();
        UpdateValueLabels();
        ApplyFrameStyleVisuals();
        _loading = false;
    }

    void UpdateValueLabels()
    {
        var e = _s.Edit;
        SpeedValue.Text = $"{e.ZoomSpeed:0.0}x";
        SizeValue.Text = $"{e.CursorScale:0.0}x";
        SmoothValue.Text = $"{e.CursorSmoothing:P0}";
        TiltValue.Text = e.CursorTilt < 0.01 ? "Off" : $"{e.CursorTilt:P0}";
        BlurValue.Text = e.MotionBlur < 0.01 ? "Off" : $"{e.MotionBlur:P0}";
        FollowValue.Text = $"{e.FollowLevel:0.0#}x";
        FollowPanel.Visibility = e.AutoFollow && FollowCheck.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        MicValue.Text = $"{e.MicVolume:P0}";
        SystemValue.Text = $"{e.SystemVolume:P0}";
        ClickValue.Text = $"{e.ClickVolume:P0}";
        WhooshValue.Text = $"{e.WhooshVolume:P0}";
        ClickSlider.IsEnabled = ClickSoundCombo.IsEnabled = e.MixClicks;
        WhooshSlider.IsEnabled = WhooshPickers.IsEnabled = e.MixWhooshes;
    }

    // ---- sounds (library ids) ----

    const string AddSoundTag = "+add";

    void FillSoundCombos()
    {
        bool was = _loading;
        _loading = true;
        Fill(ClickSoundCombo, SoundKind.Click, _s.Edit.ClickSound, SoundLibrary.BuiltInClick);
        Fill(ZoomInSoundCombo, SoundKind.Whoosh, _s.Edit.ZoomInSound, SoundLibrary.BuiltInZoomIn);
        Fill(ZoomOutSoundCombo, SoundKind.Whoosh, _s.Edit.ZoomOutSound, SoundLibrary.BuiltInZoomOut);
        _loading = was;

        static void Fill(ComboBox combo, SoundKind kind, string current, string fallback)
        {
            combo.Items.Clear();
            var sounds = SoundLibrary.OfKind(kind);
            // a sound deleted from the library plays as the built-in, so show that
            if (sounds.All(x => x.Id != current)) current = fallback;
            foreach (var e in sounds)
            {
                var item = new ComboBoxItem { Content = e.Name, Tag = e.Id };
                combo.Items.Add(item);
                if (e.Id == current) combo.SelectedItem = item;
            }
            combo.Items.Add(new ComboBoxItem { Content = "Add your own sound...", Tag = AddSoundTag, Foreground = (Brush)Application.Current.Resources["Accent"] });
        }
    }

    void SoundPick_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (_loading || sender is not ComboBox { SelectedItem: ComboBoxItem item } combo) return;
        string slot = (string)combo.Tag;
        var kind = slot == "click" ? SoundKind.Click : SoundKind.Whoosh;
        string id = (string)item.Tag;
        if (id == AddSoundTag)
        {
            // put the old choice back while the file picker is open; select the new sound if one is saved
            FillSoundCombos();
            var added = SoundLibraryWindow.AddFromFile(this, kind);
            if (added == null) return;
            id = added.Id;
        }
        var ed = _s.Edit;
        string before = slot switch { "click" => ed.ClickSound, "in" => ed.ZoomInSound, _ => ed.ZoomOutSound };
        if (before == id) { FillSoundCombos(); return; }

        _undo.Checkpoint();
        var prefs = AppSettings.Current;
        switch (slot)
        {
            case "click": ed.ClickSound = prefs.ClickSound = id; break;
            case "in": ed.ZoomInSound = prefs.ZoomInSound = id; break;
            default: ed.ZoomOutSound = prefs.ZoomOutSound = id; break;
        }
        prefs.Save(); // new recordings start with the sounds picked last
        FillSoundCombos();
        ClipPlayer.Play(SoundLibrary.Get(id, kind));
        Edited(rebuildEffects: true);
    }

    void PreviewSound_Click(object sender, RoutedEventArgs e)
    {
        var ed = _s.Edit;
        var clip = (string)((FrameworkElement)sender).Tag switch
        {
            "click" => SoundLibrary.Get(ed.ClickSound, SoundKind.Click),
            "in" => SoundLibrary.Get(ed.ZoomInSound, SoundKind.Whoosh),
            _ => SoundLibrary.Get(ed.ZoomOutSound, SoundKind.Whoosh, SoundLibrary.BuiltInZoomOut),
        };
        ClipPlayer.Play(clip);
    }

    void SoundLibrary_Click(object sender, RoutedEventArgs e)
    {
        SoundLibraryWindow.Open(this);
        // a sound in use may have been deleted: re-resolve the effect tracks
        _audio.InvalidateEffects();
        FillSoundCombos();
    }

    void About_Click(object sender, RoutedEventArgs e) => AboutWindow.Open(this);

    void Setting_Changed(object sender, RoutedEventArgs args)
    {
        if (_loading) return;
        // sliders merge into one undo step per drag; toggles are one step each
        _undo.Checkpoint(sender is Slider sl ? "slider:" + sl.Tag : "");
        var ed = _s.Edit;
        bool autoBefore = ed.AutoZoom;
        ed.AutoZoom = AutoZoomCheck.IsChecked == true;
        ed.ZoomSpeed = ZoomSpeedSlider.Value;
        ed.ShowCursor = ShowCursorCheck.IsChecked == true;
        ed.CursorScale = CursorSizeSlider.Value;
        ed.CursorSmoothing = SmoothingSlider.Value;
        ed.CursorTilt = TiltSlider.Value;
        ed.MotionBlur = BlurSlider.Value;
        ed.AutoFollow = FollowCheck.IsChecked == true;
        ed.Follow = EdgePanRadio.IsChecked == true ? CameraFollow.EdgePan : CameraFollow.Centered;
        ed.FollowLevel = FollowSlider.Value;
        ed.HideIdleCursor = HideIdleCheck.IsChecked == true;
        ed.ShowClickRipples = RipplesCheck.IsChecked == true;
        ed.ShowShortcuts = ShortcutsCheck.IsChecked == true;
        ed.Frame = FrameCombo.SelectedIndex == 1 ? FrameStyle.Padded : FrameStyle.None;
        ed.MicVolume = MicSlider.Value;
        ed.CleanVoice = CleanVoiceCheck.IsChecked == true;
        ed.SystemVolume = SystemSlider.Value;
        ed.MixClicks = ClicksCheck.IsChecked == true;
        ed.ClickVolume = ClickSlider.Value;
        ed.MixWhooshes = WhooshCheck.IsChecked == true;
        ed.WhooshVolume = WhooshSlider.Value;
        bool zoomsChanged = autoBefore != ed.AutoZoom;
        if (zoomsChanged)
        {
            ZoomBuilder.ApplyAuto(_s);
            Timeline.ClearSelection();
        }
        UpdateValueLabels();
        ApplyFrameStyleVisuals();
        Edited(rebuildEffects: zoomsChanged);
    }

    void ApplyFrameStyleVisuals()
    {
        bool padded = _s.Edit.Frame == FrameStyle.Padded;
        BgRect.Visibility = padded ? Visibility.Visible : Visibility.Collapsed;
        ShadowBox.Visibility = padded ? Visibility.Visible : Visibility.Collapsed;
        _needsRedraw = true;
    }

    /// <summary>Call after any change to the edits.</summary>
    void Edited(bool rebuildEffects)
    {
        _tl = new EditTimeline(_s.Edit, _s.Duration);
        _scene.Build();
        if (rebuildEffects) _audio.InvalidateEffects();
        Timeline.InvalidateVisual();
        _needsRedraw = true;
        MarkDirty();
    }

    // ================================================================== undo / save

    void RestoreEdits(string json)
    {
        _s.Edit = EditSettings.FromJson(json);
        Timeline.ResetAfterRestore();
        LoadControls();
        Edited(rebuildEffects: true);
        if (_playing) _audio.Play(_t);
    }

    void UpdateUndoButtons()
    {
        UndoButton.IsEnabled = UndoMenu.IsEnabled = _undo.CanUndo;
        RedoButton.IsEnabled = RedoMenu.IsEnabled = _undo.CanRedo;
    }

    void Undo() { if (_undo.Undo()) Ui.Toast(Toast, ToastText, "Undo", 0.8); }
    void Redo() { if (_undo.Redo()) Ui.Toast(Toast, ToastText, "Redo", 0.8); }

    void MarkDirty()
    {
        _dirty = true;
        SaveIcon.Text = "";
        SaveIcon.Foreground = (Brush)FindResource("Muted");
        SaveStatusText.Text = "Editing...";
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    void SaveNow()
    {
        try
        {
            _s.SaveProject();
            _dirty = false;
            SaveIcon.Text = "";
            SaveIcon.Foreground = (Brush)FindResource("Forest");
            SaveStatusText.Text = "Saved";
        }
        catch (Exception ex)
        {
            SaveIcon.Text = "";
            SaveIcon.Foreground = (Brush)FindResource("RecordRed");
            SaveStatusText.Text = "Not saved: " + ex.Message;
        }
    }

    void UpdateTitle()
    {
        ProjectNameText.Text = _s.Name;
        Title = "Sunrise";
    }

    // ================================================================== playback

    void OnRendering(object? sender, EventArgs e)
    {
        if (_playing)
        {
            _t = _playBase + _clock.Elapsed.TotalSeconds;
            // keep our clock locked to the video decoder (not while it is reloading after a failure: it would
            // drag the clock back to wherever the dead player froze)
            double mediaT = Media.Position.TotalSeconds;
            // nor once the player has reached ITS end (it can stop up to a second before the real end, see
            // SetMediaPosition): snapping back there would replay the last second forever
            if (_mediaOk && mediaT > 0 && mediaT < MediaEnd - 0.1 && Math.Abs(mediaT - _t) > 0.25) { _playBase += mediaT - _t; _t = mediaT; }
            // loop the selection
            if (_loop && Timeline.Range is { } loopR && (_t >= loopR.End || _t < loopR.Start - 0.1))
            {
                Seek(_tl.IsKept(loopR.Start) ? loopR.Start : _tl.NextKept(loopR.Start) ?? loopR.Start);
            }
            // jump over cut-out parts, stop at the end
            else if (!_tl.IsKept(_t))
            {
                var next = _tl.NextKept(_t);
                if (next == null) { _t = _s.Edit.TrimEnd; Pause(); }
                else Seek(next.Value);
            }
            _needsRedraw = true;
        }
        if (_needsRedraw || Math.Abs(_lastDrawnT - _t) > 1e-6) UpdateVisuals();
    }

    void UpdateVisuals()
    {
        _needsRedraw = false;
        _lastDrawnT = _t;
        _fs = _scene.Evaluate(_t);

        var stageRect = SKRect.Create(0, 0, _s.Width, _s.Height);
        var vr = OverlayRenderer.VideoRect(stageRect, _s.Edit.Frame);
        float radius = OverlayRenderer.CornerRadius(vr, _s.Edit.Frame);
        Canvas.SetLeft(VideoHost, vr.Left); Canvas.SetTop(VideoHost, vr.Top);
        VideoHost.Width = vr.Width; VideoHost.Height = vr.Height;
        VideoHost.Clip = new RectangleGeometry(new Rect(0, 0, vr.Width, vr.Height), radius, radius);
        Canvas.SetLeft(ShadowBox, vr.Left); Canvas.SetTop(ShadowBox, vr.Top);
        ShadowBox.Width = vr.Width; ShadowBox.Height = vr.Height;
        ShadowBox.CornerRadius = new CornerRadius(radius);

        double k = vr.Width / _fs.ViewW;
        Camera.RenderTransform = new MatrixTransform(k, 0, 0, k, -_fs.ViewX * k, -_fs.ViewY * k);

        RenderOverlay();
        UpdateBlurPreview();
        UpdateRegionHandles();
        Timeline.Time = _t;
        TimeText.Text = $"{Fmt(_tl.ToOutput(_t))} / {Fmt(_tl.Duration)}";
    }

    static string Fmt(double t)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, t));
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss\.ff") : ts.ToString(@"m\:ss\.ff");
    }

    /// <summary>Draws cursor/ripples/badges with the same Skia code as the exporter into a bitmap over the video.</summary>
    void RenderOverlay()
    {
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int pw = (int)(PreviewArea.ActualWidth * dpi), ph = (int)(PreviewArea.ActualHeight * dpi);
        if (pw < 2 || ph < 2) return;
        if (_overlayBmp == null || _overlayBmp.PixelWidth != pw || _overlayBmp.PixelHeight != ph)
        {
            _overlayBmp = new WriteableBitmap(pw, ph, 96 * dpi, 96 * dpi, PixelFormats.Pbgra32, null);
            Overlay.Source = _overlayBmp;
        }
        _overlayBmp.Lock();
        try
        {
            var info = new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info, _overlayBmp.BackBuffer, _overlayBmp.BackBufferStride);
            var c = surface.Canvas;
            c.Clear(SKColors.Transparent);
            float s = Math.Min(pw / (float)_s.Width, ph / (float)_s.Height);
            var stage = SKRect.Create((pw - _s.Width * s) / 2, (ph - _s.Height * s) / 2, _s.Width * s, _s.Height * s);
            var vr = OverlayRenderer.VideoRect(stage, _s.Edit.Frame);
            OverlayRenderer.Draw(c, _fs, _s.Edit, vr);
            c.Flush();
            _overlayBmp.AddDirtyRect(new Int32Rect(0, 0, pw, ph));
        }
        finally { _overlayBmp.Unlock(); }
    }

    void Play()
    {
        if (_tl.Duration <= 0) return;
        if (_loop && Timeline.Range is { } loopR && (_t < loopR.Start || _t >= loopR.End - 0.05)) _t = loopR.Start;
        double end = _tl.Kept[^1].End;
        if (_t >= end - 0.05 || !_tl.IsKept(_t))
        {
            var next = _t >= end - 0.05 ? null : _tl.NextKept(_t);
            _t = next ?? _tl.Kept[0].Start;
        }
        SetMediaPosition(_t);
        Media.Play();
        _playBase = _t;
        _clock.Restart();
        _playing = true;
        _audio.Play(_t);
        PlayIcon.Text = "";
    }

    void Pause()
    {
        _playing = false;
        _clock.Stop();
        Media.Pause();
        _audio.Stop();
        PlayIcon.Text = "";
        SetMediaPosition(_t);
    }

    void TogglePlay() { if (_playing) Pause(); else Play(); }

    /// <summary>
    /// Where the video player thinks the video ends. Windows' player rounds the length DOWN to whole seconds
    /// (a 605.83 s recording plays as 605.0 s), so it can end up to a second before the recording does.
    /// </summary>
    double MediaEnd => Media.NaturalDuration.HasTimeSpan
        ? Math.Min(_s.Duration, Media.NaturalDuration.TimeSpan.TotalSeconds) : _s.Duration;

    /// <summary>
    /// Moves the video player, never past the last frame it can show: seeking past its end fails (0xC00D11B1) and
    /// leaves the player unusable. The overlay and clock still use the exact time (the frame just holds).
    /// </summary>
    void SetMediaPosition(double t)
    {
        double lastFrame = Math.Max(0, MediaEnd - 2.0 / Math.Max(1, _s.Fps));
        Media.Position = TimeSpan.FromSeconds(Math.Clamp(t, 0, lastFrame));
    }

    bool _mediaOk;
    int _mediaFailures;
    DateTime _lastMediaFailure;

    void OnMediaOpened(object? sender, RoutedEventArgs e)
    {
        bool reload = _mediaFailures > 0;
        _mediaOk = true;
        if (!reload) { Seek(_tl.Kept.Count > 0 ? _tl.Kept[0].Start : 0); return; }
        // back after a failure: carry on from where the editor is
        SetMediaPosition(_t);
        if (_playing) { Media.Play(); _playBase = _t; _clock.Restart(); _audio.Play(_t); }
        else Media.Pause();
        _needsRedraw = true;
    }

    /// <summary>The player died: reload it quietly and carry on. Only a failure that keeps coming back is shown.</summary>
    void OnMediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        _mediaOk = false;
        if (DateTime.UtcNow - _lastMediaFailure > TimeSpan.FromSeconds(10)) _mediaFailures = 0;
        _lastMediaFailure = DateTime.UtcNow;
        _mediaFailures++;
        if (_mediaFailures >= 3)
        {
            if (_playing) Pause();
            MessageBox.Show(this, "The preview could not play the recording:\n" + e.ErrorException?.Message, "Preview");
            return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            var src = Media.Source;
            Media.Source = null;
            Media.Source = src;
            Media.Play();
            if (!_playing) Media.Pause();
        });
    }

    void Seek(double t)
    {
        _t = Math.Clamp(t, 0, _s.Duration);
        SetMediaPosition(_t);
        if (_playing)
        {
            _playBase = _t;
            _clock.Restart();
            _audio.Play(_t);
        }
        _needsRedraw = true;
    }

    /// <summary>Times worth jumping between with Up/Down: trim, cuts, zoom edges, clicks.</summary>
    IEnumerable<double> EditPoints()
    {
        var e = _s.Edit;
        yield return e.TrimStart;
        yield return e.TrimEnd;
        foreach (var z in e.Zooms) { yield return z.Start; yield return z.End; }
        foreach (var c in e.Cuts) { yield return c.Start; yield return c.End; }
        foreach (var sp in e.Splits) yield return sp;
        foreach (var b in e.Blurs) { yield return b.Start; yield return b.End; }
        foreach (var c in _s.Clicks) if (!c.Up) yield return c.T;
    }

    void JumpEditPoint(int dir)
    {
        var pts = EditPoints().Distinct().OrderBy(x => x).ToList();
        double? target = dir > 0 ? pts.Where(p => p > _t + 0.02).Cast<double?>().FirstOrDefault()
                                 : pts.Where(p => p < _t - 0.02).Cast<double?>().LastOrDefault();
        if (target != null) Seek(target.Value);
    }

    // ================================================================== editing commands

    void OnSelectionChanged()
    {
        var z = Timeline.Selected;
        var cut = Timeline.SelectedCut;
        var range = Timeline.Range;
        var blur = Timeline.SelectedBlur;
        _needsRedraw = true;
        BlurPanel.Visibility = blur != null ? Visibility.Visible : Visibility.Collapsed;
        SelectionCard.Visibility = z != null || cut != null || range != null || blur != null ? Visibility.Visible : Visibility.Collapsed;
        ZoomLevelPanel.Visibility = z != null ? Visibility.Visible : Visibility.Collapsed;
        if (z != null)
        {
            SelectionTitle.Text = z.Auto ? "Auto zoom" : "Zoom";
            SelectionHint.Text = $"{z.End - z.Start:0.0} s  ·  drag the block to move it, drag its edges to resize.";
            _loading = true;
            LevelSlider.Value = z.Level;
            LevelValue.Text = $"{z.Level:0.##}x";
            _loading = false;
            ShowBlockCamera(z);
        }
        else if (blur != null) ShowBlurSettings(blur);
        else if (cut != null)
        {
            SelectionTitle.Text = "Cut";
            SelectionHint.Text = $"{cut.End - cut.Start:0.0} s removed from the video.  Delete restores it.";
        }
        else if (range != null && Timeline.IsPiece(range))
        {
            SelectionTitle.Text = "Video piece";
            SelectionHint.Text = $"{Fmt(range.Start)} - {Fmt(range.End)}  ({range.End - range.Start:0.0} s).  Delete cuts it out; S splits it again; right-click for more.";
        }
        else if (range != null)
        {
            SelectionTitle.Text = "Selection";
            SelectionHint.Text = $"{range.End - range.Start:0.0} s selected.  Delete cuts it out of the video.";
        }
        CutButton.IsEnabled = range != null || cut != null || z != null || blur != null;
        CutButtonText.Text = cut != null ? "Restore" : z != null || blur != null ? "Delete" : "Cut";
    }

    void Level_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || Timeline.Selected == null) return;
        _undo.Checkpoint("level");
        Timeline.Selected.Level = LevelSlider.Value;
        Timeline.Selected.Auto = false;
        if (Timeline.Selected.Focus == ZoomFocus.Fixed) { ClampFocus(Timeline.Selected); UpdateFramingBox(); }
        LevelValue.Text = $"{LevelSlider.Value:0.##}x";
        Edited(rebuildEffects: true);
    }

    void AddZoomAtPlayhead()
    {
        var zooms = _s.Edit.Zooms;
        var inside = zooms.FirstOrDefault(z => _t >= z.Start && _t < z.End);
        if (inside != null) { Timeline.Select(inside); return; }
        double next = zooms.Where(z => z.Start > _t).Select(z => z.Start).DefaultIfEmpty(_s.Duration).Min();
        double end = Math.Min(_t + 3, next);
        if (end - _t < 0.4) { Ui.Toast(Toast, ToastText, "No room for a zoom here"); return; }
        _undo.Checkpoint();
        var seg = new ZoomSegment { Start = _t, End = end, Level = 2.0 };
        zooms.Add(seg);
        zooms.Sort((a, b) => a.Start.CompareTo(b.Start));
        Timeline.Select(seg);
        Edited(rebuildEffects: true);
    }

    /// <summary>Delete key: cut out the selected range / restore the selected cut / delete the selected zoom.</summary>
    void DeleteSelection()
    {
        var e = _s.Edit;
        if (Timeline.SelectedBlur is { } blur) DeleteBlur(blur);
        else if (Timeline.Range is { } r)
        {
            _undo.Checkpoint();
            // merge with overlapping cuts
            double a = r.Start, b = r.End;
            foreach (var c in e.Cuts.Where(c => c.End >= a && c.Start <= b).ToList())
            {
                a = Math.Min(a, c.Start);
                b = Math.Max(b, c.End);
                e.Cuts.Remove(c);
            }
            e.Cuts.Add(new TimeRange { Start = a, End = b });
            e.Splits.RemoveAll(x => x >= a - 1e-6 && x <= b + 1e-6); // the cut's edges divide the video now
            e.Cuts.Sort((x, y) => x.Start.CompareTo(y.Start));
            Timeline.ClearSelection();
            Edited(rebuildEffects: false);
            if (new EditTimeline(e, _s.Duration).Duration < 0.1)
            {
                _undo.Undo();
                Ui.Toast(Toast, ToastText, "That would cut the whole video");
                return;
            }
            Seek(_tl.NextKept(r.Start) ?? r.Start);
            Ui.Toast(Toast, ToastText, $"Cut {r.End - r.Start:0.0} s   ·   Ctrl+Z to undo");
        }
        else if (Timeline.SelectedCut is { } cut)
        {
            _undo.Checkpoint();
            e.Cuts.Remove(cut);
            Timeline.ClearSelection();
            Edited(rebuildEffects: false);
            Ui.Toast(Toast, ToastText, "Cut restored");
        }
        else if (Timeline.Selected is { } z)
        {
            _undo.Checkpoint();
            e.Zooms.Remove(z);
            Timeline.ClearSelection();
            Edited(rebuildEffects: true);
        }
    }

    void SetTrimStart()
    {
        _undo.Checkpoint();
        _s.Edit.TrimStart = Math.Min(_t, _s.Edit.TrimEnd - 0.5);
        Edited(rebuildEffects: false);
    }

    void SetTrimEnd()
    {
        _undo.Checkpoint();
        _s.Edit.TrimEnd = Math.Max(_t, _s.Edit.TrimStart + 0.5);
        Edited(rebuildEffects: false);
    }

    /// <summary>Split like CapCut: the selected zoom block if the time is inside it, otherwise the video.</summary>
    void SplitAt(double t)
    {
        if (SplitBlur(t)) return;
        var e = _s.Edit;
        if (Timeline.Selected is { } z && t > z.Start + 0.15 && t < z.End - 0.15)
        {
            _undo.Checkpoint();
            var right = z.Copy();   // keeps the block's camera settings
            right.Start = t;
            right.Auto = false;
            z.End = t;
            z.Auto = false;
            e.Zooms.Add(right);
            e.Zooms.Sort((a, b) => a.Start.CompareTo(b.Start));
            Timeline.Select(right);
            Edited(rebuildEffects: true);
            return;
        }
        if (Timeline.PieceAt(t) is not { } piece) { Ui.Toast(Toast, ToastText, "Move the playhead onto the video to split it"); return; }
        if (t - piece.Start < 0.05 || piece.End - t < 0.05) { Ui.Toast(Toast, ToastText, "Already split here"); return; }
        _undo.Checkpoint();
        e.Splits.Add(t);
        e.Splits.Sort();
        Timeline.SelectRange(new TimeRange { Start = t, End = piece.End });
        Edited(rebuildEffects: false);
        Ui.Toast(Toast, ToastText, "Split  ·  click a piece to select it, Delete cuts it out", 1.8);
    }

    void RemoveSplit(double at)
    {
        _undo.Checkpoint();
        _s.Edit.Splits.RemoveAll(x => Math.Abs(x - at) < 1e-6);
        Timeline.ClearSelection();
        Edited(rebuildEffects: false);
    }

    void CopyZoom()
    {
        if (Timeline.Selected is not { } z) { Ui.Toast(Toast, ToastText, "Select a zoom block to copy"); return; }
        _zoomClipboard = (z.End - z.Start, z.Level);
        Ui.Toast(Toast, ToastText, "Zoom copied  ·  Ctrl+V pastes it at the playhead", 1.4);
    }

    void PasteZoom(double t)
    {
        if (_zoomClipboard is not { } c) { Ui.Toast(Toast, ToastText, "Copy a zoom block first (Ctrl+C)"); return; }
        var zooms = _s.Edit.Zooms;
        if (zooms.Any(z => t >= z.Start && t < z.End)) { Ui.Toast(Toast, ToastText, "There is already a zoom here"); return; }
        double next = zooms.Where(z => z.Start > t).Select(z => z.Start).DefaultIfEmpty(_s.Duration).Min();
        double end = Math.Min(t + c.Len, next);
        if (end - t < 0.3) { Ui.Toast(Toast, ToastText, "No room for a zoom here"); return; }
        _undo.Checkpoint();
        var seg = new ZoomSegment { Start = t, End = end, Level = c.Level };
        zooms.Add(seg);
        zooms.Sort((a, b) => a.Start.CompareTo(b.Start));
        Timeline.Select(seg);
        Edited(rebuildEffects: true);
    }

    /// <summary>Adds a zoom block that covers a range exactly (from the timeline's right-click menu).</summary>
    void ZoomOnRange(TimeRange r)
    {
        var zooms = _s.Edit.Zooms;
        if (zooms.Any(z => z.Start < r.End && z.End > r.Start)) { Ui.Toast(Toast, ToastText, "A zoom already overlaps this part"); return; }
        _undo.Checkpoint();
        var seg = new ZoomSegment { Start = r.Start, End = r.End, Level = 2.0 };
        zooms.Add(seg);
        zooms.Sort((a, b) => a.Start.CompareTo(b.Start));
        Timeline.Select(seg);
        Edited(rebuildEffects: true);
    }

    void ZoomTimelineToSelection()
    {
        if (Timeline.Range is { } r) Timeline.ZoomTo(r.Start, r.End);
        else if (Timeline.Selected is { } z) Timeline.ZoomTo(z.Start, z.End);
        else if (Timeline.SelectedCut is { } c) Timeline.ZoomTo(c.Start, c.End);
        else Timeline.ZoomTo(Math.Max(0, _t - 5), Math.Min(_s.Duration, _t + 5));
    }

    void SetLoop(bool on)
    {
        _loop = on;
        LoopMenu.IsChecked = on;
        Ui.Toast(Toast, ToastText, on ? (Timeline.Range != null ? "Loop on: the selection repeats" : "Loop on: select a range or piece to repeat it") : "Loop off", 1.4);
    }

    void ShowTimelineMenu(double t)
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, Action act, string? gesture = null, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "", IsEnabled = enabled };
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
            return mi;
        }
        if (Timeline.SelectedBlur is { } blur)
        {
            Item("Split blur here", () => SplitBlur(t), "S", t > blur.Start + 0.15 && t < blur.End - 0.15);
            Item("Delete blur", DeleteSelection, "Del");
            menu.Items.Add(new Separator());
        }
        else if (Timeline.Selected is { } z)
        {
            var level = new MenuItem { Header = "Zoom level" };
            foreach (var lv in new[] { 1.25, 1.5, 2.0, 2.5, 3.0 })
            {
                var mi = new MenuItem { Header = $"{lv:0.##}x", IsCheckable = true, IsChecked = Math.Abs(z.Level - lv) < 0.01 };
                mi.Click += (_, _) => { _undo.Checkpoint(); z.Level = lv; z.Auto = false; OnSelectionChanged(); Edited(rebuildEffects: true); };
                level.Items.Add(mi);
            }
            menu.Items.Add(level);
            Item("Split zoom here", () => SplitAt(t), "S", t > z.Start + 0.15 && t < z.End - 0.15);
            Item("Copy zoom", CopyZoom, "Ctrl+C");
            Item("Delete zoom", DeleteSelection, "Del");
            menu.Items.Add(new Separator());
        }
        else if (Timeline.SelectedCut is { } cut)
        {
            Item("Restore this part", DeleteSelection, "Del");
            Item("Zoom timeline to it", ZoomTimelineToSelection, "\\");
            menu.Items.Add(new Separator());
        }
        else if (Timeline.Range is { } r)
        {
            Item($"Cut out ({r.End - r.Start:0.0} s)", DeleteSelection, "Del");
            Item("Zoom in on this part", () => ZoomOnRange(r));
            Item("Play this part", () => { Seek(r.Start); if (!_playing) Play(); });
            var loop = Item("Loop this part", () => SetLoop(!_loop), "Ctrl+L");
            loop.IsCheckable = true;
            loop.IsChecked = _loop;
            Item("Zoom timeline to it", ZoomTimelineToSelection, "\\");
            menu.Items.Add(new Separator());
        }
        Item("Split here", () => { Timeline.ClearSelection(); SplitAt(t); }, null, Timeline.PieceAt(t) != null);
        if (Timeline.SplitNear(t) is double sp) Item("Remove this split", () => RemoveSplit(sp));
        Item("Add zoom here", () => { Seek(t); AddZoomAtPlayhead(); });
        Item("Add blur here", () => { Seek(t); AddBlurAtPlayhead(); });
        if (_zoomClipboard != null) Item("Paste zoom here", () => PasteZoom(t));
        Item("Play from here", () => { Seek(t); if (!_playing) Play(); });
        menu.PlacementTarget = Timeline;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    void Preview_RightClick(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = PreviewHost, Placement = PlacementMode.MousePoint };
        void Item(string header, string gesture, Action act)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture };
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
        }
        Item(_playing ? "Pause" : "Play", "Space", TogglePlay);
        Item(_fullScreen ? "Exit full screen" : "Full-screen preview", _fullScreen ? "Esc" : "F", ToggleFullScreen);
        if (!_fullScreen) Item(InspectorHost.Visibility == Visibility.Visible ? "Wide preview (hide settings)" : "Show settings panel", "T", ToggleInspector);
        menu.IsOpen = true;
        e.Handled = true;
    }

    // ================================================================== keyboard

    void OnKey(object sender, KeyEventArgs e)
    {
        if (ShortcutsOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key is Key.Escape or Key.F1) ShortcutsOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }
        if (e.OriginalSource is TextBox) return;
        var mods = Keyboard.Modifiers;
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (ctrl)
        {
            switch (key)
            {
                case Key.Z when shift: Redo(); break;
                case Key.Z: Undo(); break;
                case Key.Y: Redo(); break;
                case Key.S when shift: SaveCopy(); break;
                case Key.S: SaveNow(); Ui.Toast(Toast, ToastText, "Saved"); break;
                case Key.E: _ = ExportAsync(); break;
                case Key.N: GoNew(); break;
                case Key.O: case Key.W: GoHome(); break;
                case Key.OemPlus: case Key.Add: Timeline.ZoomBy(1.5); break;
                case Key.OemMinus: case Key.Subtract: Timeline.ZoomBy(1 / 1.5); break;
                case Key.D0: case Key.NumPad0: Timeline.ZoomToFit(); break;
                case Key.X: DeleteSelection(); break;
                case Key.B: SplitAt(_t); break;
                case Key.C: CopyZoom(); break;
                case Key.V: PasteZoom(_t); break;
                case Key.L: SetLoop(!_loop); break;
                default: return;
            }
            e.Handled = true;
            return;
        }
        if (e.OriginalSource is ComboBox or ComboBoxItem or MenuItem) return;
        double frame = 1.0 / _s.Fps;
        switch (key)
        {
            case Key.Space: case Key.K when !_playing: TogglePlay(); break;
            case Key.K: Pause(); break;
            case Key.J: Seek(_t - 5); break;
            case Key.L: Seek(_t + 5); break;
            case Key.I: SetTrimStart(); break;
            case Key.O: SetTrimEnd(); break;
            case Key.Z when shift: Timeline.ZoomToFit(); break;
            case Key.Z: AddZoomAtPlayhead(); break;
            case Key.B: AddBlurAtPlayhead(); break;
            case Key.Delete: case Key.Back: DeleteSelection(); break;
            case Key.Escape when _fullScreen: ToggleFullScreen(); break;
            case Key.Escape: Timeline.ClearSelection(); break;
            case Key.S: SplitAt(_t); break;
            case Key.N: SetSnap(!Timeline.SnapEnabled); Ui.Toast(Toast, ToastText, Timeline.SnapEnabled ? "Snapping on" : "Snapping off", 1); break;
            case Key.T when !_fullScreen: ToggleInspector(); break;
            case Key.F: case Key.F11: ToggleFullScreen(); break;
            case Key.Oem5: case Key.OemBackslash: ZoomTimelineToSelection(); break;
            case Key.Left: Seek(_t - (shift ? 1 : frame)); break;
            case Key.Right: Seek(_t + (shift ? 1 : frame)); break;
            case Key.Up: JumpEditPoint(-1); break;
            case Key.Down: JumpEditPoint(+1); break;
            case Key.Home: Seek(_tl.Kept.Count > 0 ? _tl.Kept[0].Start : 0); break;
            case Key.End: Seek(_tl.Kept.Count > 0 ? _tl.Kept[^1].End : _s.Duration); break;
            case Key.F1: ShowShortcuts(); break;
            case Key.F2: Rename(); break;
            default: return;
        }
        e.Handled = true;
    }

    static readonly (string Group, (string Keys, string What)[] Items)[] ShortcutList =
    {
        ("Playback", new[]
        {
            ("Space", "Play / pause"), ("J / L", "Back / forward 5 s"), ("Left / Right", "Previous / next frame"),
            ("Shift + Left / Right", "Back / forward 1 s"), ("Up / Down", "Previous / next edit point"), ("Home / End", "Start / end"),
        }),
        ("Editing", new[]
        {
            ("Drag on ruler", "Select a range"), ("S / Ctrl + B", "Split at playhead"), ("Click a piece", "Select it"),
            ("Delete", "Cut out / delete zoom or blur"), ("Z", "Add zoom at playhead"), ("B", "Add blur region"), ("Ctrl + C / V", "Copy / paste zoom"),
            ("I / O", "Set start / end (trim)"), ("Ctrl + Z", "Undo"), ("Ctrl + Y", "Redo"), ("Alt + drag", "Move without snapping"),
        }),
        ("Project", new[]
        {
            ("Ctrl + S", "Save (also saves automatically)"), ("Ctrl + Shift + S", "Save a copy"), ("F2", "Rename"),
            ("Ctrl + E", "Export"), ("Ctrl + N", "New recording"), ("Ctrl + O", "All projects"),
        }),
        ("Timeline", new[]
        {
            ("Ctrl + scroll", "Zoom timeline"), ("Scroll", "Scroll timeline"), ("Ctrl + = / -", "Zoom in / out"), ("Shift + Z", "Fit"),
            ("\\", "Zoom to selection"), ("N", "Snapping on / off"), ("Right-click", "More actions"),
        }),
        ("View", new[]
        {
            ("T", "Wide preview (hide settings)"), ("F", "Full-screen preview"), ("Esc", "Exit full screen"), ("Ctrl + L", "Loop selection"),
        }),
    };

    void BuildShortcutSheet()
    {
        var g = ShortcutGrid;
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var muted = (Brush)FindResource("Muted");
        var col = new StackPanel[] { new(), new() };
        for (int i = 0; i < ShortcutList.Length; i++)
        {
            var (group, items) = ShortcutList[i];
            var panel = col[i % 2];
            panel.Children.Add(new TextBlock { Text = group.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = muted, Margin = new Thickness(0, panel.Children.Count == 0 ? 0 : 14, 0, 6) });
            foreach (var (keys, what) in items)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var k = new Border
                {
                    Background = (Brush)FindResource("PanelRaised"), CornerRadius = (CornerRadius)FindResource("ChipRadius"), Padding = new Thickness(7, 2, 7, 2),
                    Child = new TextBlock { Text = keys, FontSize = 12, FontFamily = new FontFamily("Cascadia Mono, Consolas") },
                };
                DockPanel.SetDock(k, Dock.Right);
                row.Children.Add(k);
                row.Children.Add(new TextBlock { Text = what, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
                panel.Children.Add(row);
            }
        }
        Grid.SetColumn(col[1], 2);
        g.Children.Add(col[0]);
        g.Children.Add(col[1]);
    }

    void ShowShortcuts() => ShortcutsOverlay.Visibility = Visibility.Visible;

    // ================================================================== project commands

    void Rename()
    {
        var name = Ui.Prompt(this, "Rename project", "Project name", _s.Name, "Rename");
        if (name == null || name == _s.Name) return;
        _s.Name = name;
        UpdateTitle();
        SaveNow();
    }

    void SaveCopy()
    {
        var name = Ui.Prompt(this, "Save a copy", "Name of the copy", _s.Name + " (copy)", "Save copy");
        if (name == null) return;
        try
        {
            SaveNow();
            var copy = Projects.Duplicate(_s, name);
            Next = NextAction.OpenProject;
            NextFolder = copy.Folder;
            Close();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Save a copy", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    void GoHome()
    {
        Next = NextAction.Home;
        Close();
    }

    void GoNew()
    {
        Next = NextAction.NewRecording;
        Close();
    }

    // ================================================================== export

    async Task ExportAsync()
    {
        if (_exportCts != null) { Ui.Toast(Toast, ToastText, "An export is already running"); return; }
        if (_playing) Pause();
        var dlg = new ExportDialog(this, _s);
        if (dlg.ShowDialog() != true || dlg.Result == null) return;
        var opts = dlg.Result;
        SaveNow();

        _exportCts = new CancellationTokenSource();
        ExportCard.Visibility = Visibility.Visible;
        ExportTitle.Text = "Exporting " + Path.GetFileName(opts.OutputPath);
        ExportProgress.Value = 0;
        ExportProgress.Visibility = Visibility.Visible;
        ExportCancelButton.Visibility = Visibility.Visible;
        ExportRevealButton.Visibility = ExportPlayButton.Visibility = ExportCloseButton.Visibility = Visibility.Collapsed;
        ExportStatus.Text = "Starting...";
        ExportButton.IsEnabled = false;
        var started = Stopwatch.StartNew();

        var progress = new Progress<ExportProgress>(p =>
        {
            ExportProgress.Value = p.Fraction;
            ExportStatus.Text = $"{p.Fraction:P0}   ·   {p.FramesPerSecond:0} fps   ·   about {p.Remaining:m\\:ss} left";
        });
        // export a snapshot, so editing during the export can't change what is being rendered
        var snapshot = Session.Load(_s.Folder);
        try
        {
            var files = await Task.Run(() => Exporter.ExportAsync(snapshot, opts, progress, _exportCts.Token));
            _lastOutput = files[0];
            _s.Exported = DateTime.Now;
            _s.ExportPath = _lastOutput;
            SaveNow();
            ExportTitle.Text = "Export complete";
            ExportStatus.Text = $"Done in {started.Elapsed:m\\:ss}  ·  {files.Count} files\n" + string.Join("\n", files.Select(f => "•  " + Path.GetFileName(f)));
            ExportRevealButton.Visibility = ExportPlayButton.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
            ExportTitle.Text = "Export cancelled";
            ExportStatus.Text = "Nothing was changed.";
        }
        catch (Exception ex)
        {
            ExportTitle.Text = "Export failed";
            ExportStatus.Text = ex.Message;
        }
        finally
        {
            _exportCts.Dispose();
            _exportCts = null;
            ExportButton.IsEnabled = true;
            ExportProgress.Visibility = Visibility.Collapsed;
            ExportCancelButton.Visibility = Visibility.Collapsed;
            ExportCloseButton.Visibility = Visibility.Visible;
        }
    }

    // ================================================================== event handlers (menus / buttons)

    void Play_Click(object sender, RoutedEventArgs e) => TogglePlay();
    void AddZoom_Click(object sender, RoutedEventArgs e) => AddZoomAtPlayhead();
    void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelection();
    void TrimStart_Click(object sender, RoutedEventArgs e) => SetTrimStart();
    void TrimEnd_Click(object sender, RoutedEventArgs e) => SetTrimEnd();
    void Deselect_Click(object sender, RoutedEventArgs e) => Timeline.ClearSelection();
    void Undo_Click(object sender, RoutedEventArgs e) => Undo();
    void Redo_Click(object sender, RoutedEventArgs e) => Redo();
    void Save_Click(object sender, RoutedEventArgs e) { SaveNow(); Ui.Toast(Toast, ToastText, "Saved"); }
    void SaveCopy_Click(object sender, RoutedEventArgs e) => SaveCopy();
    void Rename_Click(object sender, RoutedEventArgs e) => Rename();
    void Export_Click(object sender, RoutedEventArgs e) => _ = ExportAsync();
    void New_Click(object sender, RoutedEventArgs e) => GoNew();
    void Home_Click(object sender, RoutedEventArgs e) => GoHome();
    void TimelineIn_Click(object sender, RoutedEventArgs e) => Timeline.ZoomBy(1.5);
    void TimelineOut_Click(object sender, RoutedEventArgs e) => Timeline.ZoomBy(1 / 1.5);
    void TimelineFit_Click(object sender, RoutedEventArgs e) => Timeline.ZoomToFit();
    void Follow_Click(object sender, RoutedEventArgs e) => Timeline.FollowPlayhead = FollowMenu.IsChecked;
    void Back5_Click(object sender, RoutedEventArgs e) => Seek(_t - 5);
    void Fwd5_Click(object sender, RoutedEventArgs e) => Seek(_t + 5);
    void PrevEdit_Click(object sender, RoutedEventArgs e) => JumpEditPoint(-1);
    void NextEdit_Click(object sender, RoutedEventArgs e) => JumpEditPoint(+1);
    void GoStart_Click(object sender, RoutedEventArgs e) => Seek(_tl.Kept.Count > 0 ? _tl.Kept[0].Start : 0);
    void GoEnd_Click(object sender, RoutedEventArgs e) => Seek(_tl.Kept.Count > 0 ? _tl.Kept[^1].End : _s.Duration);
    void Shortcuts_Click(object sender, RoutedEventArgs e) => ShowShortcuts();
    void ShortcutsOverlay_Click(object sender, MouseButtonEventArgs e) => ShortcutsOverlay.Visibility = Visibility.Collapsed;

    void Split_Click(object sender, RoutedEventArgs e) => SplitAt(_t);
    void CopyZoom_Click(object sender, RoutedEventArgs e) => CopyZoom();
    void PasteZoom_Click(object sender, RoutedEventArgs e) => PasteZoom(_t);
    void ZoomToSelection_Click(object sender, RoutedEventArgs e) => ZoomTimelineToSelection();
    void SnapMenu_Click(object sender, RoutedEventArgs e) => SetSnap(SnapMenu.IsChecked);
    void SnapToggle_Click(object sender, RoutedEventArgs e) => SetSnap(SnapToggle.IsChecked == true);
    void InspectorMenu_Click(object sender, RoutedEventArgs e) => SetInspectorVisible(InspectorMenu.IsChecked);
    void InspectorToggle_Click(object sender, RoutedEventArgs e) => ToggleInspector();
    void InspectorSplitter_DoubleClick(object sender, MouseButtonEventArgs e) => ToggleInspector();
    void FullScreen_Click(object sender, RoutedEventArgs e) => ToggleFullScreen();
    void ResetLayout_Click(object sender, RoutedEventArgs e) => ResetLayout();
    void LoopMenu_Click(object sender, RoutedEventArgs e) => SetLoop(LoopMenu.IsChecked);

    void RemoveSplits_Click(object sender, RoutedEventArgs e)
    {
        if (_s.Edit.Splits.Count == 0) return;
        _undo.Checkpoint();
        _s.Edit.Splits.Clear();
        Timeline.ClearSelection();
        Edited(rebuildEffects: false);
    }

    void RestoreCuts_Click(object sender, RoutedEventArgs e)
    {
        if (_s.Edit.Cuts.Count == 0) return;
        _undo.Checkpoint();
        _s.Edit.Cuts.Clear();
        Timeline.ClearSelection();
        Edited(rebuildEffects: false);
    }

    void ResetTrim_Click(object sender, RoutedEventArgs e)
    {
        _undo.Checkpoint();
        _s.Edit.TrimStart = 0;
        _s.Edit.TrimEnd = _s.Duration;
        Edited(rebuildEffects: false);
    }

    void FileMenu_Opened(object sender, RoutedEventArgs e)
    {
        RecentMenu.Items.Clear();
        foreach (var p in Projects.List().Where(p => p.Folder != _s.Folder).Take(8))
        {
            var item = new MenuItem { Header = p.Name, InputGestureText = Ui.Ago(p.Modified) };
            var folder = p.Folder;
            item.Click += (_, _) => { Next = NextAction.OpenProject; NextFolder = folder; Close(); };
            RecentMenu.Items.Add(item);
        }
        RecentMenu.IsEnabled = RecentMenu.Items.Count > 0;
    }

    void Reveal_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_s.Folder}\"") { UseShellExecute = true });

    void OpenRoot_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppSettings.RecordingsRoot}\"") { UseShellExecute = true });

    void ExportCancel_Click(object sender, RoutedEventArgs e) => _exportCts?.Cancel();
    void ExportClose_Click(object sender, RoutedEventArgs e) => ExportCard.Visibility = Visibility.Collapsed;

    void ExportReveal_Click(object sender, RoutedEventArgs e)
    {
        if (_lastOutput != null && File.Exists(_lastOutput))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastOutput}\"") { UseShellExecute = true });
    }

    void ExportPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_lastOutput != null && File.Exists(_lastOutput))
            Process.Start(new ProcessStartInfo(_lastOutput) { UseShellExecute = true });
    }

    // ================================================================== teardown

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exportCts != null)
        {
            if (MessageBox.Show(this, "An export is still running. Cancel it and close?", "Sunrise",
                                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                Next = NextAction.Home;
                return;
            }
            _exportCts.Cancel();
        }
        _saveTimer.Stop();
        if (_dirty) SaveNow();
        if (!_fullScreen) SaveLayout();
        CompositionTarget.Rendering -= OnRendering;
        SoundLibrary.Changed -= FillSoundCombos;
        _patchTimer?.Stop();
        ClipPlayer.Stop();
        _audio.Dispose();
        Media.Stop();
        Media.Close();
    }
}
