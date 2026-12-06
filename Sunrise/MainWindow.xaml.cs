using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sunrise.Model;
using Sunrise.Recording;
using Sunrise.Services;
using Sunrise.Views;

namespace Sunrise;

/// <summary>A project tile on the home screen.</summary>
public sealed class ProjectCard : INotifyPropertyChanged
{
    static readonly Brush DraftBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC2, 0x7A)));
    static readonly Brush ExportedBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)));
    static Brush Frozen(Brush b) { b.Freeze(); return b; }

    public Session.Info Info { get; }
    ImageSource? _thumb;
    public ProjectCard(Session.Info info) { Info = info; }
    public string Folder => Info.Folder;
    public string Name => Info.Name;
    public string DurationText => Ui.Duration(Info.Duration);
    public string Detail => $"Edited {Ui.Ago(Info.Modified)}" + (Info.Mic ? "  ·  mic" : "") + (Info.System ? "  ·  sound" : "");
    public string Badge => Info.Exported ? "Exported" : "Draft";
    public Brush BadgeBrush => Info.Exported ? ExportedBrush : DraftBrush;
    public ImageSource? Thumb { get => _thumb; set { _thumb = value; PropertyChanged?.Invoke(this, new(nameof(Thumb))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class MainWindow : Window
{
    sealed record MicItem(string? Id, string Name);

    readonly AppSettings _settings = AppSettings.Current;
    List<ProjectCard> _all = new();
    bool _loading = true, _ready;

    public MainWindow()
    {
        InitializeComponent();
        Ui.FitToScreen(this);
        Loaded += async (_, _) =>
        {
            LoadOptions();
            RefreshProjects();
            await FFmpeg.InitAsync();
            ShowEngineState();
            RefreshProjects();
        };
        Activated += (_, _) => { if (!_loading && IsVisible) RefreshProjects(); };
        PreviewKeyDown += OnKey;
    }

    // ---------------------------------------------------------------- options

    void LoadOptions()
    {
        var mics = new List<MicItem> { new(null, "Default microphone") };
        try { mics.AddRange(MicRecorder.ListDevices().Select(d => new MicItem(d.Id, d.Name))); } catch { }
        MicCombo.ItemsSource = mics;
        MicCombo.SelectedItem = mics.FirstOrDefault(m => m.Id == _settings.MicDeviceId) ?? mics[0];
        MicToggle.IsChecked = _settings.UseMic;
        SystemToggle.IsChecked = _settings.UseSystemAudio;
        CountdownToggle.IsChecked = _settings.Countdown;
        Fps60Toggle.IsChecked = _settings.RecordFps != 30;
        UpdateOptionVisuals();
        _loading = false;
    }

    void UpdateOptionVisuals()
    {
        MicCombo.Visibility = MicToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        FpsText.Text = Fps60Toggle.IsChecked == true ? "60 fps" : "30 fps";
    }

    void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.UseMic = MicToggle.IsChecked == true;
        _settings.UseSystemAudio = SystemToggle.IsChecked == true;
        _settings.Countdown = CountdownToggle.IsChecked == true;
        _settings.RecordFps = Fps60Toggle.IsChecked == true ? 60 : 30;
        _settings.MicDeviceId = (MicCombo.SelectedItem as MicItem)?.Id;
        UpdateOptionVisuals();
        _settings.Save();
    }

    // ---------------------------------------------------------------- projects

    void RefreshProjects()
    {
        var selected = (ProjectList.SelectedItem as ProjectCard)?.Folder;
        _all = Projects.List().Select(i => new ProjectCard(i)).ToList();
        ApplyFilter();
        if (selected != null) ProjectList.SelectedItem = _all.FirstOrDefault(c => c.Folder == selected);
        foreach (var card in _all) _ = LoadThumbAsync(card);
    }

    void ApplyFilter()
    {
        string q = SearchBox.Text.Trim();
        var shown = q.Length == 0 ? _all : _all.Where(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        ProjectList.ItemsSource = shown;
        CountText.Text = _all.Count == 0 ? "" : _all.Count == 1 ? "1 project" : $"{_all.Count} projects";
        EmptyState.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = _all.Count == 0 ? "Your first tutorial starts here" : "No projects match your search";
        EmptyHint.Text = _all.Count == 0 ? "Press Start recording - your projects will appear here with a preview." : "Try a different name.";
    }

    async Task LoadThumbAsync(ProjectCard card)
    {
        var path = Path.Combine(card.Folder, "thumb.jpg");
        if (!File.Exists(path))
        {
            if (!_ready) return;
            await Thumbnails.EnsureAsync(card.Folder);
            if (!File.Exists(path)) return;
        }
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;         // don't lock the file
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.DecodePixelWidth = 500;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            card.Thumb = bmp;
        }
        catch { }
    }

    void Search_Changed(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilter();
    }

    ProjectCard? CardFrom(object sender)
    {
        if ((sender as FrameworkElement)?.DataContext is ProjectCard c) return c;
        if ((sender as MenuItem)?.Parent is ContextMenu { PlacementTarget: FrameworkElement fe } && fe.DataContext is ProjectCard pc) return pc;
        return ProjectList.SelectedItem as ProjectCard;
    }

    void OpenProject(ProjectCard? card)
    {
        if (card == null) return;
        try { OpenEditor(Session.Load(card.Folder)); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not open the project", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    void RenameProject(ProjectCard? card)
    {
        if (card == null) return;
        var name = Ui.Prompt(this, "Rename project", "Project name", card.Name, "Rename");
        if (name == null || name == card.Name) return;
        try
        {
            var s = Session.Load(card.Folder);
            s.Name = name;
            s.SaveProject();
            RefreshProjects();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Rename failed", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    void DuplicateProject(ProjectCard? card)
    {
        if (card == null) return;
        try
        {
            var copy = Projects.Duplicate(Session.Load(card.Folder), card.Name + " (copy)");
            RefreshProjects();
            ProjectList.SelectedItem = _all.FirstOrDefault(c => c.Folder == copy.Folder);
            Ui.Toast(Toast, ToastText, "Duplicated");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Duplicate failed", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    void DeleteProject(ProjectCard? card)
    {
        if (card == null) return;
        if (MessageBox.Show(this, $"Move \"{card.Name}\" to the Recycle Bin?\n\nYou can restore it from the Recycle Bin later.",
                            "Delete project", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try
        {
            Projects.DeleteToRecycleBin(card.Folder);
            RefreshProjects();
            Ui.Toast(Toast, ToastText, "Moved to the Recycle Bin");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Delete failed", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    void CardOpen_Click(object sender, RoutedEventArgs e) => OpenProject(CardFrom(sender));
    void CardRename_Click(object sender, RoutedEventArgs e) => RenameProject(CardFrom(sender));
    void CardDuplicate_Click(object sender, RoutedEventArgs e) => DuplicateProject(CardFrom(sender));
    void CardDelete_Click(object sender, RoutedEventArgs e) => DeleteProject(CardFrom(sender));
    void CardReveal_Click(object sender, RoutedEventArgs e)
    {
        if (CardFrom(sender) is { } c) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{c.Folder}\"") { UseShellExecute = true });
    }

    void ProjectList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(ProjectList, d) is ListBoxItem item)
            OpenProject(item.DataContext as ProjectCard);
    }

    void ProjectList_KeyDown(object sender, KeyEventArgs e)
    {
        var card = ProjectList.SelectedItem as ProjectCard;
        switch (e.Key)
        {
            case Key.Enter: OpenProject(card); break;
            case Key.F2: RenameProject(card); break;
            case Key.Delete: DeleteProject(card); break;
            case Key.D when Keyboard.Modifiers == ModifierKeys.Control: DuplicateProject(card); break;
            default: return;
        }
        e.Handled = true;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N) { if (RecordButton.IsEnabled) RecordButton_Click(this, e); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused) { SearchBox.Text = ""; ProjectList.Focus(); e.Handled = true; }
    }

    // ---------------------------------------------------------------- record / edit

    void ShowEngineState()
    {
        if (FFmpeg.ExePath == null)
        {
            // the main button becomes the fix: one click installs the free video engine
            _ready = false;
            RecordButton.IsEnabled = true;
            RecordButtonText.Text = "Install FFmpeg";
            RecordButton.ToolTip = "Downloads FFmpeg with Windows Package Manager (winget). Needed once.";
            StatusText.Text = "Sunrise needs FFmpeg, a free video engine, to record and export. Click Install FFmpeg (about 30 MB), " +
                              "or run:  winget install Gyan.FFmpeg.Essentials";
            return;
        }
        _ready = true;
        RecordButton.IsEnabled = true;
        RecordButtonText.Text = "Start recording";
        RecordButton.ToolTip = "Start recording (Ctrl+N)";
        StatusText.Text = $"Encoder: {FFmpeg.EncoderDisplayName}   ·   Projects folder: {AppSettings.RecordingsRoot}";
    }

    async Task InstallFFmpegAsync()
    {
        RecordButton.IsEnabled = false;
        RecordButtonText.Text = "Installing FFmpeg...";
        StatusText.Text = "Downloading FFmpeg with winget. This can take a minute.";
        var (ok, message) = await FFmpeg.InstallWithWingetAsync();
        await FFmpeg.InitAsync();
        ShowEngineState();
        if (FFmpeg.ExePath == null)
            MessageBox.Show(this, "FFmpeg couldn't be installed automatically.\n\n" + message +
                            "\n\nYou can install it yourself: open Terminal and run\n    winget install Gyan.FFmpeg.Essentials\nthen restart Sunrise.",
                            "Sunrise", MessageBoxButton.OK, MessageBoxImage.Warning);
        else if (ok) Ui.Toast(Toast, ToastText, "FFmpeg installed. Ready to record!");
    }

    async void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready && FFmpeg.ExePath == null) { await InstallFFmpegAsync(); return; }
        await StartRecordingAsync();
    }

    void Sounds_Click(object sender, RoutedEventArgs e) => SoundLibraryWindow.Open(this);
    void About_Click(object sender, RoutedEventArgs e) => AboutWindow.Open(this);

    async Task StartRecordingAsync()
    {
        if (!_ready) return;
        RecordButton.IsEnabled = false;
        Hide();
        try
        {
            if (_settings.Countdown) await new CountdownWindow().RunAsync(3);
            var bar = new RecordingBar(_settings);
            var session = await bar.RunAsync();
            if (session != null) OpenEditor(session);
            else Show();
        }
        catch (Exception ex)
        {
            Show();
            MessageBox.Show(this, ex.Message, "Recording failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            RecordButton.IsEnabled = true;
        }
    }

    void OpenEditor(Session s)
    {
        var ed = new EditorWindow(s);
        ed.Closed += async (_, _) =>
        {
            switch (ed.Next)
            {
                case EditorWindow.NextAction.NewRecording:
                    await StartRecordingAsync();
                    break;
                case EditorWindow.NextAction.OpenProject when ed.NextFolder != null:
                    try { OpenEditor(Session.Load(ed.NextFolder)); }
                    catch (Exception ex) { Show(); MessageBox.Show(this, ex.Message, "Could not open the project"); }
                    break;
                default:
                    Show();
                    Activate();
                    RefreshProjects();
                    break;
            }
        };
        ed.Show();
        Hide();
    }

    void OpenRoot_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppSettings.RecordingsRoot);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppSettings.RecordingsRoot}\"") { UseShellExecute = true });
    }
}
