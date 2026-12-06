using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Sunrise.Model;
using Sunrise.Native;
using Sunrise.Recording;
using Sunrise.Services;

namespace Sunrise.Views;

/// <summary>
/// Small floating toolbar shown while recording. It is excluded from the capture (never appears in the video)
/// and clicks on it are not logged.
/// </summary>
internal sealed class RecordingBar : Window
{
    readonly AppSettings _settings;
    readonly TextBlock _time = new() { Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Width = 56 };
    readonly TextBlock _zoom = new() { Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Text = "1.0x", Width = 40, TextAlignment = TextAlignment.Center };
    readonly Border _zoomPill;
    readonly Button _stop, _pause;
    readonly System.Windows.Shapes.Ellipse _dot;
    readonly DoubleAnimation _blink = new(1, 0.25, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
    static readonly Brush RecRed = Frozen(Color.FromRgb(229, 72, 77)), PauseAmber = Frozen(Color.FromRgb(245, 166, 35));
    readonly Stopwatch _clock = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly TaskCompletionSource<Session?> _done = new();
    RecordingSession? _rec;
    int _stopping;

    public RecordingBar(AppSettings settings)
    {
        _settings = settings;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;

        _dot = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = RecRed, Margin = new Thickness(4, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        _dot.BeginAnimation(OpacityProperty, _blink);

        _zoomPill = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), CornerRadius = new CornerRadius(2),
            Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(6, 0, 10, 0), Child = _zoom, ToolTip = "Ctrl + Scroll to zoom",
        };
        _stop = new Button
        {
            Content = "Stop", Padding = new Thickness(14, 4, 14, 4), Background = new SolidColorBrush(Color.FromRgb(229, 72, 77)),
            Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, ToolTip = "Ctrl + Shift + F10",
        };
        _stop.Click += (_, _) => RequestStop();
        _pause = new Button
        {
            Content = PauseIcon(), Width = 28, Height = 26, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(0),
            Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), Foreground = Brushes.White,
            ToolTip = "Pause (Ctrl + Shift + F9)", IsEnabled = false,
        };
        _pause.Click += (_, _) => TogglePause();

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_dot);
        row.Children.Add(_time);
        row.Children.Add(_zoomPill);
        row.Children.Add(_pause);
        row.Children.Add(_stop);

        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(235, 22, 23, 28)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(12, 8, 8, 8), Child = row, Cursor = Cursors.SizeAll,
        };
        MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is not Button) DragMove(); };

        _timer.Tick += (_, _) => _time.Text = _clock.Elapsed.ToString(@"m\:ss");
        SourceInitialized += (_, _) => Win32.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, Win32.WDA_EXCLUDEFROMCAPTURE);
        Loaded += (_, _) =>
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Left + (wa.Width - ActualWidth) / 2;
            Top = wa.Top + 12;
        };
    }

    /// <summary>Starts recording and returns the finished session (null if it failed to start).</summary>
    public async Task<Session?> RunAsync()
    {
        Show();
        _time.Text = "0:00";
        _rec = new RecordingSession(_settings);
        _rec.SetExcludedWindow(new WindowInteropHelper(this).Handle);
        _rec.StopRequested += () => Dispatcher.BeginInvoke(RequestStop);
        _rec.PauseRequested += () => Dispatcher.BeginInvoke(TogglePause);
        _rec.ZoomLevelChanged += lvl => Dispatcher.BeginInvoke(() => ShowZoom(lvl));
        _rec.Failed += ex => Dispatcher.BeginInvoke(RequestStop);
        try
        {
            await Task.Run(() => _rec.Start());
        }
        catch
        {
            _rec.Dispose();
            Close();
            throw;
        }
        _clock.Start();
        _timer.Start();
        _pause.IsEnabled = true;
        return await _done.Task;
    }

    void TogglePause()
    {
        if (_rec == null || _stopping == 1 || !_pause.IsEnabled) return;
        if (_rec.IsPaused)
        {
            _rec.Resume();
            _clock.Start();
            _dot.Fill = RecRed;
            _dot.BeginAnimation(OpacityProperty, _blink);
            _pause.Content = PauseIcon();
            _pause.ToolTip = "Pause (Ctrl + Shift + F9)";
        }
        else
        {
            _rec.Pause();
            _clock.Stop();
            _dot.BeginAnimation(OpacityProperty, null);
            _dot.Opacity = 1;
            _dot.Fill = PauseAmber;
            _pause.Content = ResumeIcon();
            _pause.ToolTip = "Resume (Ctrl + Shift + F9)";
        }
        _time.Text = _clock.Elapsed.ToString(@"m\:ss");
    }

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    // two bars
    static UIElement PauseIcon() => new System.Windows.Shapes.Path
    {
        Data = Geometry.Parse("M0,0 H3.5 V12 H0 Z M6.5,0 H10 V12 H6.5 Z"), Fill = Brushes.White, Width = 10, Height = 12,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    // play triangle
    static UIElement ResumeIcon() => new System.Windows.Shapes.Path
    {
        Data = Geometry.Parse("M1,0 L11,6 L1,12 Z"), Fill = Brushes.White, Width = 11, Height = 12,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    void ShowZoom(double level)
    {
        _zoom.Text = $"{level:0.0}x";
        _zoomPill.Background = new SolidColorBrush(level > 1 ? Color.FromRgb(79, 70, 229) : Color.FromArgb(60, 255, 255, 255));
    }

    async void RequestStop()
    {
        if (Interlocked.Exchange(ref _stopping, 1) == 1 || _rec == null) return;
        _timer.Stop();
        _stop.IsEnabled = false;
        _pause.IsEnabled = false;
        _stop.Content = "Saving...";
        try
        {
            var rec = _rec;
            var session = await Task.Run(rec.Stop);
            if (rec.AudioWarning != null) MessageBox.Show(rec.AudioWarning, "Audio", MessageBoxButton.OK, MessageBoxImage.Warning);
            _done.TrySetResult(session);
        }
        catch (Exception ex)
        {
            _done.TrySetException(ex);
        }
        finally
        {
            _rec.Dispose();
            Close();
        }
    }
}
