using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace EasyMedia;

/// <summary>What a probe found inside a video file. Subs holds language tags ("EN") or "SUB" for unlabelled tracks.</summary>
/// <param name="Video">Short picture description such as "1080p HEVC".</param>
public sealed record MediaInfo(double Seconds, List<string> Subs, string? Video = null);

public static class VideoTag
{
    public static string Format(string? codec, int width, int height)
    {
        string size = width >= 3800 || height >= 2000 ? "4K"
            : width >= 2500 || height >= 1400 ? "1440p"
            : width >= 1900 || height >= 1000 ? "1080p"
            : width >= 1260 || height >= 700 ? "720p"
            : height > 0 ? height + "p" : "";
        string name = (codec ?? "").ToLowerInvariant() switch
        {
            "hevc" => "HEVC", "h264" => "H264", "av1" => "AV1", "vp9" => "VP9", "vp8" => "VP8",
            "mpeg4" => "MPEG4", "mpeg2video" => "MPEG2", "mpeg1video" => "MPEG1", "vc1" => "VC1",
            "wmv3" => "WMV", "msmpeg4v3" => "DIVX3", "" => "",
            var other => other.ToUpperInvariant(),
        };
        return (size + " " + name).Trim();
    }
}

public static class Runtime
{
    /// <summary>1h 23m 45s, 23m 45s or 45s.</summary>
    public static string Format(double seconds)
    {
        long t = (long)Math.Round(seconds);
        long h = t / 3600, m = t / 60 % 60, s = t % 60;
        return h > 0 ? $"{h}h {m:00}m {s:00}s" : m > 0 ? $"{m}m {s:00}s" : $"{s}s";
    }
}

public static class SubLang
{
    public const string Unlabelled = "SUB";

    static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "EN", ["eng"] = "EN", ["english"] = "EN",
        ["fi"] = "FI", ["fin"] = "FI", ["finnish"] = "FI", ["suomi"] = "FI",
        ["sv"] = "SV", ["swe"] = "SV", ["swedish"] = "SV",
        ["de"] = "DE", ["ger"] = "DE", ["deu"] = "DE", ["german"] = "DE",
        ["fr"] = "FR", ["fre"] = "FR", ["fra"] = "FR", ["french"] = "FR",
        ["es"] = "ES", ["spa"] = "ES", ["spanish"] = "ES",
        ["it"] = "IT", ["ita"] = "IT", ["italian"] = "IT",
        ["pt"] = "PT", ["por"] = "PT", ["portuguese"] = "PT",
        ["nl"] = "NL", ["dut"] = "NL", ["nld"] = "NL", ["dutch"] = "NL",
        ["no"] = "NO", ["nor"] = "NO", ["nob"] = "NO", ["norwegian"] = "NO",
        ["da"] = "DA", ["dan"] = "DA", ["danish"] = "DA",
        ["ru"] = "RU", ["rus"] = "RU", ["russian"] = "RU",
        ["pl"] = "PL", ["pol"] = "PL", ["polish"] = "PL",
        ["ja"] = "JA", ["jpn"] = "JA", ["japanese"] = "JA",
        ["ko"] = "KO", ["kor"] = "KO", ["korean"] = "KO",
        ["zh"] = "ZH", ["chi"] = "ZH", ["zho"] = "ZH", ["chinese"] = "ZH",
    };

    /// <summary>Language tag from a container's language field; unknown codes are shown as they are.</summary>
    public static string FromCode(string? code)
    {
        code = code?.Trim();
        if (string.IsNullOrEmpty(code) || code.Equals("und", StringComparison.OrdinalIgnoreCase)) return Unlabelled;
        if (Map.TryGetValue(code, out var tag)) return tag;
        return code.Length is 2 or 3 && code.All(char.IsAsciiLetter) ? code.ToUpperInvariant() : Unlabelled;
    }

    /// <summary>Language tags named in a piece of a file name. Two-letter codes only count when asked for.</summary>
    public static List<string> FromText(string text, bool allowTwoLetter)
    {
        var found = new List<string>();
        foreach (var token in text.Split(Array.Empty<char>(), StringSplitOptions.RemoveEmptyEntries)
                     .SelectMany(t => SplitNonLetters(t)))
        {
            if (token.Length == 2 && !allowTwoLetter) continue;
            if (Map.TryGetValue(token, out var tag) && !found.Contains(tag)) found.Add(tag);
        }
        return found;
    }

    static IEnumerable<string> SplitNonLetters(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (char.IsLetter(c)) sb.Append(c);
            else if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    /// <summary>"[EN,FI]" with English first, "[SUB]" when only unlabelled subtitles exist, "" when there are none.</summary>
    public static string Tag(IEnumerable<string> langs)
    {
        var all = langs.Distinct().ToList();
        if (all.Count == 0) return "";
        var named = all.Where(l => l != Unlabelled)
            .OrderBy(l => l == "EN" ? 0 : 1).ThenBy(l => l, StringComparer.Ordinal).ToList();
        if (named.Count == 0) return "[" + Unlabelled + "]";
        return "[" + string.Join(",", named.Take(4)) + (named.Count > 4 ? ",+" : "") + "]";
    }
}

/// <summary>
/// Lays out a video row's right-hand cells in fixed character columns (the font is monospaced):
/// subtitles, picture, position, runtime, size. The result always has the same length for the
/// same widths, so drawn right-aligned every cell lands at the same place on every row.
/// </summary>
public static class RightColumns
{
    public const int PictureWidth = 10, RuntimeWidth = 10, SizeWidth = 6;

    public static string Format(string subs, string picture, string position, string runtime, string size,
        int subsWidth, int positionWidth) =>
        (subsWidth > 0 ? subs.PadRight(subsWidth) + " " : "")
        + picture.PadRight(PictureWidth) + " "
        + (positionWidth > 0 ? position.PadLeft(positionWidth) + " " : "")
        + runtime.PadLeft(RuntimeWidth) + " "
        + size.PadLeft(SizeWidth);
}

/// <summary>Finds separate subtitle files that belong to a video.</summary>
public static class Sidecars
{
    static readonly HashSet<string> SubExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".sub", ".idx", ".vtt", ".smi", ".sup",
    };

    public static bool IsSubsFolder(string name) =>
        name.Equals("Subs", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Sub", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Subtitles", StringComparison.OrdinalIgnoreCase);

    /// <param name="videoName">File name of the video.</param>
    /// <param name="siblings">File names in the video's own folder.</param>
    /// <param name="subsFolder">File names in a Subs folder next to the video.</param>
    /// <param name="subsFolderIsOurs">True when everything in <paramref name="subsFolder"/> belongs to this video.</param>
    public static HashSet<string> Langs(string videoName, IEnumerable<string> siblings,
        IEnumerable<string> subsFolder, bool subsFolderIsOurs)
    {
        var result = new HashSet<string>();
        string stem = Path.GetFileNameWithoutExtension(videoName);

        void Add(string file, bool ours)
        {
            if (!SubExts.Contains(Path.GetExtension(file))) return;
            string subStem = Path.GetFileNameWithoutExtension(file);
            bool matches = subStem.StartsWith(stem, StringComparison.OrdinalIgnoreCase)
                && (subStem.Length == stem.Length || !char.IsLetterOrDigit(subStem[stem.Length]));

            List<string> langs;
            if (matches) langs = SubLang.FromText(subStem[stem.Length..], allowTwoLetter: true);
            else if (ours) langs = SubLang.FromText(subStem, allowTwoLetter: false);
            else return;

            if (langs.Count == 0) result.Add(SubLang.Unlabelled);
            else result.UnionWith(langs);
        }

        foreach (var f in siblings) Add(f, ours: false);
        foreach (var f in subsFolder) Add(f, subsFolderIsOurs);
        return result;
    }
}

public static class ProbeParser
{
    /// <summary>Reads `ffprobe -show_entries format=duration:stream=codec_type,codec_name,width,height:stream_tags=language -of json` output.</summary>
    public static MediaInfo Parse(string json)
    {
        double seconds = 0;
        var subs = new List<string>();
        string? video = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("format", out var format)
                && format.TryGetProperty("duration", out var d)
                && double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                seconds = v;

            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in streams.EnumerateArray())
                {
                    if (!s.TryGetProperty("codec_type", out var type)) continue;
                    if (type.GetString() == "video")
                    {
                        string? codec = s.TryGetProperty("codec_name", out var c) ? c.GetString() : null;
                        // Cover art is stored as a still-image "video" stream.
                        if (video is not null || codec is "mjpeg" or "png" or "bmp" or "gif") continue;
                        int w = s.TryGetProperty("width", out var jw) && jw.TryGetInt32(out int vw) ? vw : 0;
                        int h = s.TryGetProperty("height", out var jh) && jh.TryGetInt32(out int vh) ? vh : 0;
                        video = VideoTag.Format(codec, w, h);
                        continue;
                    }
                    if (type.GetString() != "subtitle") continue;
                    string? code = s.TryGetProperty("tags", out var tags) && tags.TryGetProperty("language", out var l)
                        ? l.GetString() : null;
                    string tag = SubLang.FromCode(code);
                    if (!subs.Contains(tag)) subs.Add(tag);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Unreadable output counts as "nothing known" rather than an error.
        }
        return new MediaInfo(seconds, subs, video);
    }
}

/// <summary>
/// Probe results kept on disk so each file is read once. The key is the file's name, size and
/// modification time: the same unchanged file keeps its entry even when its folder is moved.
/// </summary>
public sealed class MediaCache
{
    readonly string _file;
    readonly MusqlStore? _store;
    readonly object _lock = new();
    readonly Dictionary<string, MediaInfo> _map;
    readonly List<string> _unsaved = new();

    /// <param name="file">JSON file used when there is no database (and imported into it once).</param>
    public MediaCache(string file, MusqlStore? store = null)
    {
        _file = file;
        _store = store;
        if (store is not null)
        {
            try
            {
                _map = store.LoadMedia();
                if (_map.Count == 0 && ReadFile() is { Count: > 0 } old)
                {
                    store.SaveMedia(old);
                    _map = old;
                }
                return;
            }
            catch (Exception ex) when (ex is MusqlException or System.Net.Http.HttpRequestException or TaskCanceledException or JsonException)
            {
                Log.Write(ex);
                _store = null;
            }
        }
        _map = ReadFile() ?? new();
    }

    Dictionary<string, MediaInfo>? ReadFile()
    {
        try
        {
            return File.Exists(_file)
                ? JsonSerializer.Deserialize<Dictionary<string, MediaInfo>>(File.ReadAllText(_file))
                : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Gives the content fingerprint the library index holds for an entry, when it has one.</summary>
    public Func<Entry, string?>? HashOf { get; set; }

    // "v2": entries from before the picture tag was recorded are probed again.
    /// <summary>Key from name, size and date: used until a file's contents have been fingerprinted.</summary>
    public static string Key(Entry e) => $"v2|{e.Name.ToLowerInvariant()}|{e.Size}|{e.MTicks}";

    /// <summary>Key from the contents: survives renames and moves, changes when the file is replaced.</summary>
    public static string HashKey(string hash) => "h2|" + hash;

    public bool TryGet(string key, out MediaInfo? info)
    {
        lock (_lock) return _map.TryGetValue(key, out info);
    }

    /// <summary>
    /// Looks an entry up by its content fingerprint when the index knows it, so a file whose
    /// contents changed misses and is probed again; by name, size and date otherwise.
    /// </summary>
    public bool TryGet(Entry e, out MediaInfo? info) =>
        TryGet(HashOf?.Invoke(e) is { } hash ? HashKey(hash) : Key(e), out info);

    /// <summary>Stores a probe result under both keys.</summary>
    public void Set(Entry e, string? hash, MediaInfo info)
    {
        Set(Key(e), info);
        if (hash is not null) Set(HashKey(hash), info);
    }

    public void Set(string key, MediaInfo info)
    {
        lock (_lock)
        {
            _map[key] = info;
            _unsaved.Add(key);
        }
    }

    public void Save()
    {
        List<KeyValuePair<string, MediaInfo>> pending;
        string? json = null;
        lock (_lock)
        {
            if (_unsaved.Count == 0) return;
            pending = _unsaved.Distinct().Select(k => new KeyValuePair<string, MediaInfo>(k, _map[k])).ToList();
            _unsaved.Clear();
            if (_store is null) json = JsonSerializer.Serialize(_map);
        }
        try
        {
            if (_store is not null)
            {
                _store.SaveMedia(pending);
                return;
            }
            File.WriteAllText(_file + ".tmp", json!);
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MusqlException
                                       or System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            Log.Write(ex);
        }
    }
}

/// <summary>Runs ffprobe in the background for videos that are not in the cache yet.</summary>
internal sealed class MediaProber
{
    const int Workers = 3;

    readonly MediaCache _cache;
    readonly string? _ffprobe;
    readonly Action _updated;
    readonly object _lock = new();
    int _sinceSave;
    Queue<Entry> _queue = new();
    Queue<Entry> _backlog = new();
    int _active;

    public MediaProber(MediaCache cache, string? ffprobe, Action updated)
    {
        _cache = cache;
        _ffprobe = ffprobe;
        _updated = updated;
    }

    /// <summary>Replaces the work list with the videos of the folder now on screen.</summary>
    public void Request(IEnumerable<Entry> entries)
    {
        if (_ffprobe is null) return;
        var todo = entries.Where(e => e.Kind == EntryKind.Video && !_cache.TryGet(e, out _)).ToList();
        lock (_lock)
        {
            _queue = new Queue<Entry>(todo);
            Wake(todo.Count);
        }
    }

    /// <summary>Everything else in the library, probed when the folder on screen needs nothing.</summary>
    public void Backlog(IEnumerable<Entry> entries)
    {
        if (_ffprobe is null) return;
        var todo = entries.Where(e => !_cache.TryGet(e, out _)).ToList();
        lock (_lock)
        {
            _backlog = new Queue<Entry>(todo);
            Wake(todo.Count);
        }
    }

    void Wake(int jobs)
    {
        while (_active < Workers && _active < jobs)
        {
            _active++;
            Task.Run(Work);
        }
    }

    void Work()
    {
        while (true)
        {
            Entry e;
            lock (_lock)
            {
                if (_queue.Count > 0) e = _queue.Dequeue();
                else if (_backlog.Count > 0) e = _backlog.Dequeue();
                else
                {
                    _active--;
                    break;
                }
            }
            try
            {
                if (_cache.TryGet(e, out _)) continue; // asked for twice
                if (Probe(e.FullPath) is { } info)
                {
                    _cache.Set(e, _cache.HashOf?.Invoke(e) ?? ContentHash.Of(e.FullPath), info);
                    _updated();
                    if (Interlocked.Increment(ref _sinceSave) % 50 == 0) _cache.Save();
                }
            }
            catch (Exception ex)
            {
                Log.Write(ex);
            }
        }
        _cache.Save();
    }

    /// <summary>Null when ffprobe could not be run at all, so the file is retried later.</summary>
    MediaInfo? Probe(string path)
    {
        var psi = new ProcessStartInfo(_ffprobe!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in new[]
                 {
                     "-v", "error", "-show_entries", "format=duration:stream=codec_type,codec_name,width,height:stream_tags=language",
                     "-of", "json", path,
                 })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi);
        if (p is null) return null;
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(20000))
        {
            try { p.Kill(); } catch (InvalidOperationException) { }
            return new MediaInfo(0, new());
        }
        return ProbeParser.Parse(output.Result);
    }

    /// <summary>Locates ffprobe: an explicit path, then the app folder, then PATH, then the usual MSYS2 location.</summary>
    public static string? Find(string configured)
    {
        if (Path.IsPathRooted(configured)) return File.Exists(configured) ? configured : null;
        string exe = configured.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? configured : configured + ".exe";
        // An ffprobe placed next to easymedia.exe wins over whatever is on PATH.
        var dirs = new[] { Config.Dir }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            .Append(@"C:\msys64\ucrt64\bin").Append(@"C:\msys64\mingw64\bin");
        foreach (var dir in dirs)
        {
            try
            {
                string candidate = Path.Combine(dir.Trim(), exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException)
            {
                // Malformed PATH entry.
            }
        }
        return null;
    }
}
