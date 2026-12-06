using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Sunrise.Views;

internal static class Ui
{
    /// <summary>
    /// Shrinks a window to fit the screen's work area (taskbar excluded) and centres it, so the title bar
    /// is never off-screen on small or high-scaling displays.
    /// </summary>
    public static void FitToScreen(Window w, double margin = 24)
    {
        var wa = SystemParameters.WorkArea;
        w.Width = Math.Min(w.Width, wa.Width - margin * 2);
        w.Height = Math.Min(w.Height, wa.Height - margin * 2);
        w.MinWidth = Math.Min(w.MinWidth, w.Width);
        w.MinHeight = Math.Min(w.MinHeight, w.Height);
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = wa.Left + (wa.Width - w.Width) / 2;
        w.Top = wa.Top + (wa.Height - w.Height) / 2;
    }

    /// <summary>
    /// Tighter checkbox rows (the stock 32 px made the settings panel feel loose). Done in code because a
    /// XAML BasedOn here picks up the classic Windows style instead of the dark Fluent one.
    /// </summary>
    public static void CompactControls()
    {
        // the Fluent menu flyouts hard-code an 8 px corner that no resource key reaches
        EventManager.RegisterClassHandler(typeof(MenuItem), MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is MenuItem m && m.Template?.FindName("SubmenuBorder", m) is Border b) b.CornerRadius = (CornerRadius)m.FindResource("PopupCornerRadius");
        }));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is ContextMenu m) Square(m, (CornerRadius)m.FindResource("PopupCornerRadius"));
        }));

        var res = Application.Current.Resources;
        if (Application.Current.TryFindResource(typeof(CheckBox)) is not Style fluent) return;
        var style = new Style(typeof(CheckBox), fluent);
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 26.0));
        style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 0, 0, 0)));
        res[typeof(CheckBox)] = style;
    }

    static void Square(DependencyObject d, CornerRadius max)
    {
        if (d is Border b && b.CornerRadius.TopLeft > max.TopLeft) b.CornerRadius = max;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Square(VisualTreeHelper.GetChild(d, i), max);
    }

    /// <summary>Fades a toast in, holds, fades out.</summary>
    public static void Toast(Border toast, TextBlock text, string message, double seconds = 2.2)
    {
        text.Text = message;
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(160))));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds))));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds + 0.35))));
        toast.BeginAnimation(UIElement.OpacityProperty, a);
    }

    public static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalSeconds < 45) return "just now";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalHours < 24) return $"{(int)d.TotalHours} h ago";
        if (d.TotalDays < 2) return "yesterday";
        if (d.TotalDays < 7) return $"{(int)d.TotalDays} days ago";
        return t.ToString("MMM d, yyyy");
    }

    public static string Duration(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
    }

    /// <summary>Small styled text prompt (rename etc.). Returns null when cancelled.</summary>
    public static string? Prompt(Window owner, string title, string label, string initial, string okText = "Save")
    {
        var win = new Window
        {
            Owner = owner,
            Title = title,
            Width = 420,
            FontSize = 13,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = (Brush)Application.Current.Resources["Panel"],
        };
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(8, 6, 8, 6) };
        var ok = new Button { Content = okText, IsDefault = true, Style = (Style)Application.Current.Resources["SunriseButton"], Padding = new Thickness(14, 6, 14, 6) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Style = (Style)Application.Current.Resources["OutlineButton"], Margin = new Thickness(0, 0, 10, 0), Padding = new Thickness(12, 5, 12, 5) };
        string? result = null;
        ok.Click += (_, _) => { result = box.Text.Trim(); win.DialogResult = true; };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = label, Foreground = (Brush)Application.Current.Resources["Muted"] });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        win.Content = panel;
        win.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        box.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.DialogResult = false; };
        return win.ShowDialog() == true && !string.IsNullOrWhiteSpace(result) ? result : null;
    }
}
