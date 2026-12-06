using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Sunrise.Model;
using Sunrise.Rendering;
using Sunrise.Services;

namespace Sunrise.Views;

/// <summary>Export settings sheet (name, location, resolution, frame rate, quality) - like the export dialogs in CapCut / Premiere.</summary>
internal sealed class ExportDialog : Window
{
    sealed record Choice(string Label, object Value)
    {
        public override string ToString() => Label;
    }

    public ExportOptions? Result { get; private set; }

    readonly Session _s;
    readonly TextBox _name, _folder;
    readonly ComboBox _res, _fps, _quality;
    readonly TextBlock _summary;

    public ExportDialog(Window owner, Session s)
    {
        _s = s;
        var settings = AppSettings.Current;
        Owner = owner;
        Title = "Export";
        Width = 520;
        FontSize = 13;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Res<Brush>("Panel");

        var root = new StackPanel { Margin = new Thickness(26, 22, 26, 22) };
        root.Children.Add(new TextBlock { Text = "Export video", FontSize = 22, FontWeight = FontWeights.SemiBold, FontFamily = Res<FontFamily>("Display") });
        var tl = new EditTimeline(s.Edit, s.Duration);
        root.Children.Add(new TextBlock
        {
            Text = $"{Ui.Duration(tl.Duration)} long  ·  trims and cuts applied  ·  sound cue files included",
            Foreground = Res<Brush>("Muted"), Margin = new Thickness(0, 4, 0, 18),
        });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        int row = 0;
        void AddRow(string label, FrameworkElement control)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) };
            Grid.SetRow(l, row);
            control.Margin = new Thickness(0, 0, 0, 12);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            grid.Children.Add(l);
            grid.Children.Add(control);
            row++;
        }

        _name = new TextBox { Text = SafeName(s.Name), Padding = new Thickness(8, 5, 8, 5) };
        AddRow("File name", _name);

        var folderRow = new DockPanel();
        var browse = new Button { Content = "Browse...", Style = Res<Style>("OutlineButton"), Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right);
        _folder = new TextBox
        {
            Text = settings.LastExportFolder is { } lf && Directory.Exists(lf) ? lf : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Padding = new Thickness(8, 5, 8, 5),
        };
        folderRow.Children.Add(browse);
        folderRow.Children.Add(_folder);
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = _folder.Text, Title = "Export to folder" };
            if (dlg.ShowDialog(this) == true) _folder.Text = dlg.FolderName;
        };
        AddRow("Save to", folderRow);

        var resChoices = new List<Choice>();
        foreach (int h in new[] { 720, 1080, 1440, 2160 })
        {
            int w = (int)Math.Round(h * (double)s.Width / s.Height / 2) * 2;
            string note = h == s.Height ? "  ·  original" : h > s.Height ? "  ·  upscaled" : "";
            string name = h switch { 720 => "720p", 1080 => "1080p HD", 1440 => "1440p", _ => "4K" };
            resChoices.Add(new Choice($"{name}  ({w} x {h}){note}", (w, h)));
        }
        if (resChoices.All(c => ((ValueTuple<int, int>)c.Value).Item2 != s.Height))
            resChoices.Add(new Choice($"Original  ({s.Width} x {s.Height})", (s.Width, s.Height)));
        _res = new ComboBox { ItemsSource = resChoices };
        _res.SelectedItem = resChoices.FirstOrDefault(c => ((ValueTuple<int, int>)c.Value).Item2 == settings.ExportHeight)
                           ?? resChoices.First(c => ((ValueTuple<int, int>)c.Value).Item2 == s.Height);
        AddRow("Resolution", _res);

        var fpsChoices = new List<Choice> { new("60 fps  ·  smoothest", 60), new("30 fps  ·  smaller file", 30) };
        _fps = new ComboBox { ItemsSource = fpsChoices, SelectedIndex = settings.ExportFps == 30 || s.Fps <= 30 ? 1 : 0 };
        AddRow("Frame rate", _fps);

        var qChoices = new List<Choice>
        {
            new("Standard  ·  smaller file", ExportQuality.Standard),
            new("High  ·  recommended", ExportQuality.High),
            new("Maximum  ·  large file", ExportQuality.Maximum),
        };
        _quality = new ComboBox { ItemsSource = qChoices, SelectedIndex = (int)settings.ExportQuality };
        AddRow("Quality", _quality);
        root.Children.Add(grid);

        _summary = new TextBlock { Foreground = Res<Brush>("Muted"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
        var card = new Border
        {
            Background = Res<Brush>("PanelRaised"), CornerRadius = Res<CornerRadius>("SurfaceRadius"), Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 6, 0, 0), Child = new StackPanel { Children = { new TextBlock { Text = "You'll get", FontWeight = FontWeights.SemiBold }, _summary } },
        };
        root.Children.Add(card);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Style = Res<Style>("OutlineButton"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 10, 0) };
        var ok = new Button { Content = "Export", IsDefault = true, Style = Res<Style>("SunriseButton"), Padding = new Thickness(18, 6, 18, 6) };
        ok.Click += (_, _) => Accept();
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        Content = root;

        _name.TextChanged += (_, _) => UpdateSummary();
        UpdateSummary();
        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };
    }

    void UpdateSummary()
    {
        var e = _s.Edit;
        string n = string.IsNullOrWhiteSpace(_name.Text) ? "video" : _name.Text.Trim();
        var audio = new List<string>();
        if (_s.MicPath != null && e.MicVolume > 0) audio.Add("voice");
        if (_s.SystemAudioPath != null && e.SystemVolume > 0) audio.Add("system audio");
        if (e.MixClicks && e.ClickVolume > 0) audio.Add("clicks");
        if (e.MixWhooshes && e.WhooshVolume > 0) audio.Add("whooshes");
        _summary.Text =
            $"•  {n}.mp4  -  {(audio.Count == 0 ? "no audio" : "audio: " + string.Join(", ", audio))}\n" +
            $"•  {n} - sound cues.txt / .srt  -  every click, zoom, typing moment and shortcut with its time\n" +
            $"•  {n} - click sounds.wav / whoosh sounds.wav  -  in-sync effect tracks for CapCut, DaVinci or Premiere";
    }

    static string SafeName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
        return name.Trim();
    }

    void Accept()
    {
        var name = SafeName(_name.Text);
        if (name.Length == 0) { _name.Focus(); return; }
        var folder = _folder.Text.Trim();
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) { MessageBox.Show(this, "That folder can't be used:\n" + ex.Message, "Export"); return; }
        var path = Path.Combine(folder, name + ".mp4");
        if (File.Exists(path) && MessageBox.Show(this, $"\"{name}.mp4\" already exists in that folder. Replace it?", "Export",
                                                 MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        var (w, h) = ((int, int))((Choice)_res.SelectedItem).Value;
        int fps = (int)((Choice)_fps.SelectedItem).Value;
        var q = (ExportQuality)((Choice)_quality.SelectedItem).Value;
        var settings = AppSettings.Current;
        settings.ExportHeight = h;
        settings.ExportFps = fps;
        settings.ExportQuality = q;
        settings.LastExportFolder = folder;
        settings.Save();
        Result = new ExportOptions { Width = w, Height = h, Fps = fps, Quality = q, OutputPath = path };
        DialogResult = true;
    }

    static T Res<T>(string key) => (T)Application.Current.Resources[key];
}
