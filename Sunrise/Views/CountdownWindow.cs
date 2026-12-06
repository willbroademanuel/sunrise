using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Sunrise.Native;

namespace Sunrise.Views;

/// <summary>Big 3-2-1 in the middle of the screen. Excluded from capture, closed before recording starts.</summary>
internal sealed class CountdownWindow : Window
{
    readonly TextBlock _number = new()
    {
        FontSize = 96, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    public CountdownWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Width = 220; Height = 260;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var circle = new Border
        {
            Width = 200, Height = 200, CornerRadius = new CornerRadius(100),
            Background = new SolidColorBrush(Color.FromArgb(220, 17, 18, 22)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(229, 72, 77)), BorderThickness = new Thickness(4),
            Child = _number,
        };
        var hint = new TextBlock
        {
            Text = "Ctrl + Scroll to zoom", Foreground = Brushes.White, FontSize = 14, Opacity = 0.85,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0),
        };
        var stack = new StackPanel();
        stack.Children.Add(circle);
        stack.Children.Add(hint);
        Content = stack;
        SourceInitialized += (_, _) => Win32.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, Win32.WDA_EXCLUDEFROMCAPTURE);
    }

    public async Task RunAsync(int seconds)
    {
        Show();
        for (int i = seconds; i >= 1; i--)
        {
            _number.Text = i.ToString();
            var anim = new DoubleAnimation(1.25, 1.0, TimeSpan.FromMilliseconds(350)) { EasingFunction = new CubicEase() };
            var st = new ScaleTransform();
            _number.RenderTransformOrigin = new Point(0.5, 0.5);
            _number.RenderTransform = st;
            st.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            await Task.Delay(1000);
        }
        Close();
        await Task.Delay(120); // let the window disappear from the desktop before capture starts
    }
}
