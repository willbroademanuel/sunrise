using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Sunrise.Views;

/// <summary>Version, maker, licence ("as is") and privacy in one small window.</summary>
internal sealed class AboutWindow : Window
{
    public const string Website = "https://watulab.com";

    public static string Version =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

    public static void Open(Window owner) => new AboutWindow { Owner = owner }.ShowDialog();

    AboutWindow()
    {
        Title = "About Sunrise";
        Width = 500;
        FontSize = 13;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Res<Brush>("Panel");
        Foreground = Res<Brush>("Text");
        FontFamily = Res<FontFamily>("Body");

        var root = new StackPanel { Margin = new Thickness(28, 24, 28, 22) };
        Content = root;

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new Image { Source = Res<ImageSource>("LogoImage"), Width = 64, Height = 64 });
        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        name.Children.Add(new TextBlock { Text = "Sunrise", FontFamily = Res<FontFamily>("Display"), FontSize = 26, FontWeight = FontWeights.SemiBold });
        name.Children.Add(new TextBlock { Text = $"Tutorial recorder · version {Version}", Foreground = Res<Brush>("Muted") });
        head.Children.Add(name);
        root.Children.Add(head);

        // maker
        var maker = new Border { Background = Res<Brush>("PanelRaised"), CornerRadius = Res<CornerRadius>("SurfaceRadius"), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 20, 0, 0) };
        var makerRow = new StackPanel { Orientation = Orientation.Horizontal };
        var tile = new Border { Width = 34, Height = 34, CornerRadius = Res<CornerRadius>("ChipRadius"), ClipToBounds = true,
                                Child = new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/watulab.png")) } };
        makerRow.Children.Add(tile);
        var makerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        makerText.Children.Add(new TextBlock { Text = "A PRODUCT OF", FontSize = 10, Foreground = Res<Brush>("Muted") });
        var link = new Hyperlink(new Run("WatuLab Digital")) { NavigateUri = new Uri(Website), Foreground = Res<Brush>("Text"), TextDecorations = null };
        link.RequestNavigate += (_, e) => Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        makerText.Children.Add(new TextBlock(link) { FontWeight = FontWeights.SemiBold, FontSize = 14 });
        makerRow.Children.Add(makerText);
        maker.Child = makerRow;
        root.Children.Add(maker);

        root.Children.Add(Para("Sunrise is free, open-source software under the MIT License. It is provided \"as is\", without warranty of any kind. " +
                               "WatuLab Digital is not liable for any loss or damage from using it, including lost recordings."));
        root.Children.Add(Para("Your recordings stay on this computer. Sunrise has no account, no ads and no tracking, and never uploads your recordings, sounds or settings. " +
                               "You are responsible for having the right to record what is on your screen and in your sound, including other people's content."));
        root.Children.Add(Para("Video is encoded by FFmpeg, a separate program installed on your computer under its own licence. " +
                               "Sunrise also uses NAudio, SkiaSharp and Vortice (MIT)."));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 20, 0, 0) };
        buttons.Children.Add(TextButton("Licence", () => ShowText("LICENSE.txt", "Licence")));
        buttons.Children.Add(TextButton("Third-party notices", () => ShowText("THIRD-PARTY-NOTICES.txt", "Third-party notices")));
        buttons.Children.Add(TextButton("Website", () => Process.Start(new ProcessStartInfo(Website) { UseShellExecute = true })));
        var ok = new Button { Content = "Close", IsCancel = true, IsDefault = true, Style = Res<Style>("OutlineButton"), Padding = new Thickness(12, 5, 12, 5) };
        var dock = new DockPanel { Margin = new Thickness(0, 20, 0, 0) };
        DockPanel.SetDock(ok, Dock.Right);
        dock.Children.Add(ok);
        buttons.Margin = new Thickness(-8, 0, 0, 0);
        dock.Children.Add(buttons);
        root.Children.Add(dock);
    }

    void ShowText(string file, string title)
    {
        var path = Path.Combine(AppContext.BaseDirectory, file);
        string text = File.Exists(path) ? File.ReadAllText(path) : $"{file} was not found next to Sunrise.exe.";
        var w = new Window
        {
            Owner = this, Title = title, Width = 640, Height = 560, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Res<Brush>("Panel"),
            Content = new TextBox
            {
                Text = text, IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12,
                TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(18), Foreground = Res<Brush>("Text"),
            },
        };
        Ui.FitToScreen(w);
        w.ShowDialog();
    }

    static TextBlock Para(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Res<Brush>("Muted"), FontSize = 12.5, Margin = new Thickness(0, 14, 0, 0), LineHeight = 18,
    };

    static Button TextButton(string text, Action click)
    {
        var b = new Button { Content = text, Style = Res<Style>("GhostButton"), Padding = new Thickness(8, 6, 8, 6), Foreground = Res<Brush>("Accent") };
        b.Click += (_, _) => click();
        return b;
    }

    static T Res<T>(string key) => (T)Application.Current.Resources[key];
}
