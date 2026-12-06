using System.IO;
using System.Runtime.InteropServices;
using Sunrise.Model;

namespace Sunrise.Services;

/// <summary>Thumbnails for the home screen.</summary>
internal static class Thumbnails
{
    public static void Create(Session s)
    {
        try
        {
            if (FFmpeg.ExePath == null) return;
            double at = Math.Min(1.0, s.Duration / 2);
            var p = FFmpeg.Start($"-hide_banner -v error -ss {FFmpeg.Num(at)} -i {FFmpeg.Q(s.VideoPath)} -frames:v 1 -vf scale=640:-2 -q:v 3 -y {FFmpeg.Q(s.ThumbnailPath)}",
                                 false, false, out _);
            p.WaitForExit(15000);
        }
        catch { /* thumbnail is cosmetic */ }
    }

    public static Task EnsureAsync(string folder) => Task.Run(() =>
    {
        var thumb = Path.Combine(folder, "thumb.jpg");
        if (File.Exists(thumb)) return;
        try { Create(Session.Load(folder)); } catch { }
    });
}

/// <summary>Project file operations: duplicate (instant, via hard links), delete to Recycle Bin.</summary>
internal static class Projects
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLink(string newFile, string existingFile, IntPtr reserved);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    /// <summary>
    /// Copies a project. Media files are never modified after recording, so they are hard-linked (instant,
    /// no extra disk space); falls back to a normal copy on other drives.
    /// </summary>
    public static Session Duplicate(Session s, string newName)
    {
        s.SaveProject();
        var target = Path.Combine(AppSettings.RecordingsRoot, "Recording " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"));
        int i = 2;
        while (Directory.Exists(target)) target = $"{target} ({i++})";
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(s.Folder))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
            var dest = Path.Combine(target, name);
            bool media = name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase);
            if (!(media && CreateHardLink(dest, file, IntPtr.Zero))) File.Copy(file, dest);
        }
        var copy = Session.Load(target);
        copy.Name = newName;
        copy.SaveProject();
        return copy;
    }

    /// <summary>Moves the project folder to the Recycle Bin (recoverable).</summary>
    public static void DeleteToRecycleBin(string folder)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = 0x0003,                 // FO_DELETE
            pFrom = folder + "\0\0",
            fFlags = 0x0040 | 0x0010 | 0x0004 | 0x0400, // ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI
        };
        int r = SHFileOperation(ref op);
        if (r != 0) throw new IOException($"Could not move the project to the Recycle Bin (code {r}).");
    }

    public static List<Session.Info> List()
    {
        var list = new List<Session.Info>();
        if (!Directory.Exists(AppSettings.RecordingsRoot)) return list;
        foreach (var dir in Directory.GetDirectories(AppSettings.RecordingsRoot))
        {
            if (!File.Exists(Path.Combine(dir, "session.json"))) continue;
            try { list.Add(Session.Peek(dir)); } catch { /* skip unreadable */ }
        }
        return list.OrderByDescending(p => p.Modified).ToList();
    }
}
