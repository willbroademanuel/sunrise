using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Sunrise.Rendering;

namespace Sunrise.Services;

public enum SoundKind { Click, Whoosh }

public sealed class SoundEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public SoundKind Kind { get; set; }
    /// <summary>Seconds into the sound that land on the click / zoom.</summary>
    public double Hit { get; set; }
    public double Length { get; set; }
    public DateTime Added { get; set; } = DateTime.Now;
    [JsonIgnore] public bool BuiltIn { get; init; }
    public override string ToString() => Name;
}

/// <summary>
/// Click and whoosh sounds: a few built-in synthesized ones plus the user's own, imported and trimmed once and
/// kept in %APPDATA%\Sunrise\Sounds for every project. Projects store sound ids; a missing id falls back
/// to a built-in, so deleting a sound never breaks a project.
/// </summary>
public static class SoundLibrary
{
    public const string BuiltInClick = "builtin:click";
    public const string BuiltInTap = "builtin:tap";
    public const string BuiltInZoomIn = "builtin:whoosh-in";
    public const string BuiltInZoomOut = "builtin:whoosh-out";
    public const string BuiltInSwish = "builtin:swish";

    /// <summary>Longest sound that can be saved. Effects are short; this keeps the library small.</summary>
    public const double MaxLength = 10;

    public static string Folder => Path.Combine(AppSettings.DataFolder, "Sounds");
    static string IndexPath => Path.Combine(Folder, "library.json");

    static readonly SoundEntry[] BuiltIns =
    {
        new() { Id = BuiltInClick, Name = "Classic click", Kind = SoundKind.Click, BuiltIn = true },
        new() { Id = BuiltInTap, Name = "Soft tap", Kind = SoundKind.Click, BuiltIn = true },
        new() { Id = BuiltInZoomIn, Name = "Air whoosh (rising)", Kind = SoundKind.Whoosh, BuiltIn = true },
        new() { Id = BuiltInZoomOut, Name = "Air whoosh (falling)", Kind = SoundKind.Whoosh, BuiltIn = true },
        new() { Id = BuiltInSwish, Name = "Soft swish", Kind = SoundKind.Whoosh, BuiltIn = true },
    };

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    static readonly object Gate = new();
    static List<SoundEntry>? _user;
    static readonly Dictionary<string, SoundClip> Cache = new();

    /// <summary>Raised on the calling thread after a sound is added, renamed or deleted.</summary>
    public static event Action? Changed;

    static List<SoundEntry> User
    {
        get
        {
            lock (Gate)
            {
                if (_user != null) return _user;
                try
                {
                    _user = File.Exists(IndexPath)
                        ? JsonSerializer.Deserialize<List<SoundEntry>>(File.ReadAllText(IndexPath), Json) ?? new()
                        : new();
                }
                catch { _user = new(); }
                _user.RemoveAll(e => !File.Exists(PathOf(e.Id)));
                return _user;
            }
        }
    }

    public static IReadOnlyList<SoundEntry> All
    {
        get { lock (Gate) return BuiltIns.Concat(User.OrderBy(e => e.Added)).ToList(); }
    }

    public static IReadOnlyList<SoundEntry> OfKind(SoundKind kind) => All.Where(e => e.Kind == kind).ToList();

    public static SoundEntry? Find(string? id) => id == null ? null : All.FirstOrDefault(e => e.Id == id);

    static string PathOf(string id) => Path.Combine(Folder, id + ".wav");

    /// <summary>The sound for an id, or the built-in <paramref name="fallback"/> for its kind when it's gone.</summary>
    public static SoundClip Get(string? id, SoundKind kind, string? fallback = null)
    {
        id ??= "";
        switch (id)
        {
            case BuiltInClick: return SoundFx.ClassicClick;
            case BuiltInTap: return SoundFx.SoftTap;
            case BuiltInZoomIn: return SoundFx.WhooshIn;
            case BuiltInZoomOut: return SoundFx.WhooshOut;
            case BuiltInSwish: return SoundFx.SoftSwish;
        }
        lock (Gate)
        {
            if (Cache.TryGetValue(id, out var hit)) return hit;
            var entry = User.FirstOrDefault(e => e.Id == id);
            if (entry != null)
            {
                try
                {
                    var clip = new SoundClip(ReadMono(PathOf(id), MaxLength + 1), entry.Hit);
                    Cache[id] = clip;
                    return clip;
                }
                catch { /* unreadable: fall through to the built-in */ }
            }
        }
        return Get(fallback ?? (kind == SoundKind.Click ? BuiltInClick : BuiltInZoomIn), kind);
    }

    /// <summary>Saves a trimmed sound (mono, <see cref="SoundFx.Rate"/>) to the library and returns its entry.</summary>
    public static SoundEntry Add(float[] samples, string name, SoundKind kind, double hit)
    {
        Directory.CreateDirectory(Folder);
        var entry = new SoundEntry
        {
            Id = "user-" + Guid.NewGuid().ToString("N")[..10],
            Name = string.IsNullOrWhiteSpace(name) ? "My sound" : name.Trim(),
            Kind = kind,
            Hit = hit,
            Length = samples.Length / (double)SoundFx.Rate,
        };
        using (var w = new WaveFileWriter(PathOf(entry.Id), WaveFormat.CreateIeeeFloatWaveFormat(SoundFx.Rate, 1)))
            w.WriteSamples(samples, 0, samples.Length);
        lock (Gate)
        {
            User.Add(entry);
            SaveIndex();
        }
        Changed?.Invoke();
        return entry;
    }

    public static void Rename(string id, string name)
    {
        lock (Gate)
        {
            var e = User.FirstOrDefault(x => x.Id == id);
            if (e == null || string.IsNullOrWhiteSpace(name)) return;
            e.Name = name.Trim();
            SaveIndex();
        }
        Changed?.Invoke();
    }

    public static void Delete(string id)
    {
        lock (Gate)
        {
            if (User.RemoveAll(x => x.Id == id) == 0) return;
            Cache.Remove(id);
            SaveIndex();
            try { File.Delete(PathOf(id)); } catch { /* in use by a preview: harmless leftover */ }
        }
        Changed?.Invoke();
    }

    static void SaveIndex()
    {
        Directory.CreateDirectory(Folder);
        var tmp = IndexPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(User, Json));
        File.Move(tmp, IndexPath, overwrite: true);
    }

    /// <summary>File types the import dialog offers (anything NAudio / Media Foundation decodes).</summary>
    public const string ImportFilter = "Audio files|*.wav;*.mp3;*.m4a;*.aac;*.wma;*.flac;*.aif;*.aiff|All files|*.*";

    /// <summary>Decodes any supported audio file to mono float at <see cref="SoundFx.Rate"/>, up to <paramref name="maxSeconds"/>.</summary>
    public static float[] ReadMono(string path, double maxSeconds)
    {
        using var reader = new AudioFileReader(path);
        ISampleProvider sp = reader;
        int ch = sp.WaveFormat.Channels;
        if (sp.WaveFormat.SampleRate != SoundFx.Rate) sp = new WdlResamplingSampleProvider(sp, SoundFx.Rate);
        int max = (int)(maxSeconds * SoundFx.Rate);
        var mono = new List<float>(Math.Min(max, SoundFx.Rate * 4));
        var buf = new float[4096 * ch];
        int n;
        while (mono.Count < max && (n = sp.Read(buf, 0, buf.Length)) > 0)
        {
            for (int i = 0; i + ch <= n && mono.Count < max; i += ch)
            {
                float sum = 0;
                for (int c = 0; c < ch; c++) sum += buf[i + c];
                mono.Add(sum / ch);
            }
        }
        return mono.ToArray();
    }
}
