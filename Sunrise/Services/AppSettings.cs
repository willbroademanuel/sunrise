using System.IO;
using System.Text.Json;

namespace Sunrise.Services;

public sealed class AppSettings
{
    public int RecordFps { get; set; } = 60;
    public bool UseMic { get; set; }
    public string? MicDeviceId { get; set; }
    public bool UseSystemAudio { get; set; }
    public bool Countdown { get; set; } = true;

    public int ExportHeight { get; set; } = 1080;
    public int ExportFps { get; set; } = 60;
    public ExportQuality ExportQuality { get; set; } = ExportQuality.High;
    public string? LastExportFolder { get; set; }

    // Sounds new recordings start with: the last ones picked in the editor (ids from SoundLibrary).
    public string ClickSound { get; set; } = SoundLibrary.BuiltInClick;
    public string ZoomInSound { get; set; } = SoundLibrary.BuiltInZoomIn;
    public string ZoomOutSound { get; set; } = SoundLibrary.BuiltInZoomOut;

    // Editor layout, remembered between sessions.
    public double InspectorWidth { get; set; } = 330;
    public double TimelineAreaHeight { get; set; } = 236;
    public bool ShowInspector { get; set; } = true;
    public bool TimelineSnap { get; set; } = true;
    public List<string> CollapsedCards { get; set; } = new();

    /// <summary>%APPDATA%\Sunrise: settings and the sound library (recordings live in Videos).</summary>
    public static string DataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Sunrise");

    static string FilePath => Path.Combine(DataFolder, "settings.json");

    /// <summary>Used by the self-test to keep its files out of the user's recordings list.</summary>
    public static string? RecordingsRootOverride { get; set; }

    static string? _recordingsRoot;
    public static string RecordingsRoot => RecordingsRootOverride ?? (_recordingsRoot ??= ResolveRecordingsRoot());

    public static AppSettings Current { get; private set; } = Load();

    static AppSettings Load()
    {
        MigrateFromBrightRecorder();
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { /* corrupt settings: fall back to defaults */ }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* non-fatal */ }
    }

    // ---- Sunrise was called "Bright Recorder" before 0.1: carry its settings and recordings over once. ----

    /// <summary>Moving folders out from under a running Bright Recorder would break its open project: wait until it's closed.</summary>
    static bool OldAppRunning()
    {
        try { return System.Diagnostics.Process.GetProcessesByName("BrightRecorder").Length > 0; }
        catch { return true; }
    }

    static void MigrateFromBrightRecorder()
    {
        if (OldAppRunning()) return;
        try
        {
            var old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BrightRecorder");
            if (Directory.Exists(old) && !Directory.Exists(DataFolder)) Directory.Move(old, DataFolder);
        }
        catch { /* the old app may still be running; start fresh rather than fail */ }
    }

    static string ResolveRecordingsRoot()
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        var root = Path.Combine(videos, "Sunrise");
        var old = Path.Combine(videos, "Bright Recorder");
        if (Directory.Exists(old) && !Directory.Exists(root))
        {
            if (OldAppRunning()) return old;
            try { Directory.Move(old, root); }
            catch { return old; } // a file is open (the old app is running): keep using it until next start
        }
        return root;
    }
}
