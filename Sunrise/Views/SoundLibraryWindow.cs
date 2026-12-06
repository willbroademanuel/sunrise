using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Sunrise.Rendering;
using Sunrise.Services;

namespace Sunrise.Views;

/// <summary>Browse, preview, add, rename and delete click and whoosh sounds. Drop audio files on it to add them.</summary>
internal sealed class SoundLibraryWindow : Window
{
    readonly StackPanel _list = new();

    public static void Open(Window owner)
    {
        var w = new SoundLibraryWindow { Owner = owner };
        w.ShowDialog();
    }

    /// <summary>File picker, then the trim dialog. Returns the saved sound, or null when cancelled.</summary>
    public static SoundEntry? AddFromFile(Window owner, SoundKind kind)
    {
        var dlg = new OpenFileDialog { Title = kind == SoundKind.Click ? "Choose a click sound" : "Choose a whoosh sound", Filter = SoundLibrary.ImportFilter };
        return dlg.ShowDialog(owner) == true ? SoundTrimDialog.Show(owner, dlg.FileName, kind) : null;
    }

    SoundLibraryWindow()
    {
        Title = "Sound library";
        Width = 600;
        FontSize = 13;
        Height = 640;
        MinWidth = 460;
        MinHeight = 400;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Res<Brush>("Panel");
        Foreground = Res<Brush>("Text");
        FontFamily = Res<FontFamily>("Body");
        AllowDrop = true;
        Ui.FitToScreen(this);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(24, 20, 24, 18) };
        Content = root;

        var head = new StackPanel();
        DockPanel.SetDock(head, Dock.Top);
        head.Children.Add(new TextBlock { Text = "Sound library", FontFamily = Res<FontFamily>("Display"), FontSize = 20, FontWeight = FontWeights.SemiBold });
        head.Children.Add(new TextBlock
        {
            Text = "Built-in sounds plus your own. Add a file once, trim it, and it's ready in every project. Pick sounds in the editor's Audio panel.",
            Foreground = Res<Brush>("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 14),
        });
        root.Children.Add(head);

        var foot = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(foot, Dock.Bottom);
        var add = new Button { Style = Res<Style>("SunriseButton"), Padding = new Thickness(12, 5, 12, 5), Content = IconText("", "Add sound...") };
        add.Click += (_, _) => AddFromFile(this, SoundKind.Click);
        var folder = new Button { Style = Res<Style>("OutlineButton"), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(10, 0, 0, 0), Content = IconText("", "Open folder") };
        folder.Click += (_, _) =>
        {
            Directory.CreateDirectory(SoundLibrary.Folder);
            Process.Start(new ProcessStartInfo(SoundLibrary.Folder) { UseShellExecute = true });
        };
        var close = new Button { Content = "Done", IsCancel = true, Style = Res<Style>("OutlineButton"), Padding = new Thickness(12, 5, 12, 5) };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        foot.Children.Add(close);
        foot.Children.Add(add);
        foot.Children.Add(folder);
        foot.Children.Add(new TextBlock { Text = "or drop audio files here", Foreground = Res<Brush>("Muted"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) });
        root.Children.Add(foot);

        root.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            foreach (var f in files.Where(File.Exists))
            {
                var name = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                var kind = new[] { "whoosh", "woosh", "swoosh", "swish", "swipe", "transition", "zoom" }.Any(name.Contains) ? SoundKind.Whoosh : SoundKind.Click;
                SoundTrimDialog.Show(this, f, kind);
            }
        };

        SoundLibrary.Changed += Refresh;
        Closed += (_, _) => { SoundLibrary.Changed -= Refresh; ClipPlayer.Stop(); };
        Refresh();
    }

    void Refresh()
    {
        _list.Children.Clear();
        Section("MOUSE CLICKS", SoundKind.Click);
        Section("ZOOM WHOOSHES", SoundKind.Whoosh);
    }

    void Section(string title, SoundKind kind)
    {
        _list.Children.Add(new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Res<Brush>("Muted"), Margin = new Thickness(2, _list.Children.Count == 0 ? 0 : 16, 0, 8) });
        foreach (var e in SoundLibrary.OfKind(kind)) _list.Children.Add(Row(e));
        var more = new Button { Style = Res<Style>("GhostButton"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6, 10, 6), Foreground = Res<Brush>("Accent"),
                                Content = IconText("", kind == SoundKind.Click ? "Add a click sound" : "Add a whoosh sound") };
        more.Click += (_, _) => AddFromFile(this, kind);
        _list.Children.Add(more);
    }

    UIElement Row(SoundEntry e)
    {
        var row = new DockPanel();
        var play = new Button { Style = Res<Style>("GhostButton"), Padding = new Thickness(8, 6, 8, 6), ToolTip = "Play",
                                Content = new TextBlock { Style = Res<Style>("Icon"), Text = "" } };
        play.Click += (_, _) => ClipPlayer.Play(SoundLibrary.Get(e.Id, e.Kind));
        row.Children.Add(play);

        if (e.BuiltIn)
        {
            var badge = new Border { CornerRadius = Res<CornerRadius>("ChipRadius"), Background = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)), Padding = new Thickness(8, 2, 8, 3), VerticalAlignment = VerticalAlignment.Center,
                                     Child = new TextBlock { Text = "Built-in", FontSize = 11, Foreground = Res<Brush>("Muted") } };
            DockPanel.SetDock(badge, Dock.Right);
            row.Children.Add(badge);
        }
        else
        {
            var del = IconButton("", "Delete");
            del.Click += (_, _) =>
            {
                if (MessageBox.Show(this, $"Delete \"{e.Name}\" from your library?\n\nProjects that use it will switch to a built-in sound.", "Sound library",
                                    MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                    SoundLibrary.Delete(e.Id);
            };
            var ren = IconButton("", "Rename");
            ren.Click += (_, _) =>
            {
                var name = Ui.Prompt(this, "Rename sound", "Name", e.Name);
                if (name != null) SoundLibrary.Rename(e.Id, name);
            };
            DockPanel.SetDock(del, Dock.Right);
            DockPanel.SetDock(ren, Dock.Right);
            row.Children.Add(del);
            row.Children.Add(ren);
        }

        double len = e.BuiltIn ? SoundLibrary.Get(e.Id, e.Kind).Length : e.Length;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        text.Children.Add(new TextBlock { Text = e.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = e.BuiltIn ? $"{len:0.00} s · synthesized" : $"{len:0.00} s · added {Ui.Ago(e.Added)}", FontSize = 11.5, Foreground = Res<Brush>("Muted") });
        row.Children.Add(text);

        return new Border { Background = Res<Brush>("PanelRaised"), CornerRadius = Res<CornerRadius>("SurfaceRadius"), Padding = new Thickness(6, 6, 10, 6), Margin = new Thickness(0, 0, 0, 6), Child = row };
    }

    static Button IconButton(string glyph, string tip) => new()
    {
        Style = Res<Style>("GhostButton"), Padding = new Thickness(8, 6, 8, 6), ToolTip = tip, VerticalAlignment = VerticalAlignment.Center,
        Content = new TextBlock { Style = Res<Style>("Icon"), Text = glyph, FontSize = 12 },
    };

    static StackPanel IconText(string glyph, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Style = Res<Style>("Icon"), Text = glyph, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    static T Res<T>(string key) => (T)Application.Current.Resources[key];
}
