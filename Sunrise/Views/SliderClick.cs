using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Sunrise.Views;

/// <summary>
/// Every slider: clicking the track puts the thumb right there and keeps dragging from that point.
/// (WPF's default jumps by LargeChange, which on a 0-1 slider sends it straight to the minimum or maximum.)
/// </summary>
internal static class SliderClick
{
    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(Slider), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnDown), true);

    static void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider slider || !slider.IsEnabled) return;
        if (slider.Template?.FindName("PART_Track", slider) is not Track { Thumb: { } thumb } track) return;
        if (IsInside(e.OriginalSource as DependencyObject, thumb)) return; // grabbing the thumb: normal drag

        slider.Focus();
        slider.Value = Math.Clamp(track.ValueFromPoint(e.GetPosition(track)), slider.Minimum, slider.Maximum);
        slider.UpdateLayout();
        // hand the press to the thumb so moving the mouse keeps dragging
        thumb.RaiseEvent(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonDownEvent,
            Source = thumb,
        });
        e.Handled = true;
    }

    static bool IsInside(DependencyObject? d, DependencyObject target)
    {
        for (; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d == target) return true;
        return false;
    }
}
