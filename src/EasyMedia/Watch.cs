using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EasyMedia;

/// <summary>Which series a video belongs to and where it sits in it. Season and Episode are 0 for a standalone video.</summary>
public sealed record EpisodeId(string Series, int Season, int Episode);

/// <summary>Recognises season/episode numbering across the usual naming styles, so different releases of one series share a key.</summary>
public static class EpisodeParser
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    const string Sep = @"[\s._\-]";

    // Show.S01E02 / show s1 e2 / Show.S01.E02
    static readonly Regex SxE = new($@"^(?<t>.*?){Sep}*(?<![a-z0-9])s(?<s>\d{{1,2}}){Sep}*e(?<e>\d{{1,3}})(?!\d)", Opt);
    // Show - 1x02
    static readonly Regex NxN = new($@"^(?<t>.*?){Sep}*(?<!\d)(?<s>\d{{1,2}})x(?<e>\d{{2,3}})(?!\d)", Opt);
    // Show Season 1 Episode 2
    static readonly Regex Words = new($@"^(?<t>.*?){Sep}*(?<![a-z])season{Sep}*(?<s>\d{{1,2}}){Sep}*(?:episode|ep|e){Sep}*(?<e>\d{{1,3}})(?!\d)", Opt);
    // Show.E05 / Show Episode 5 / Ep05
    static readonly Regex EOnly = new($@"^(?<t>.*?){Sep}*(?<![a-z])(?:episode|ep|e){Sep}*(?<e>\d{{1,4}})(?!\d)", Opt);
    // Show 001 / Show - 05
    static readonly Regex Trailing = new($@"^(?<t>.*?\p{{L}}.*?){Sep}+(?<e>\d{{1,4}})(?:v\d)?(?=$|{Sep})", Opt);

    static readonly Regex Brackets = new(@"\[[^\]]*\]|\([^)]*\)|\{[^}]*\}", Opt);
    static readonly Regex SeasonInDir = new($@"(?<![a-z])(?:season{Sep}*|series{Sep}*|s)(?<s>\d{{1,2}})(?![\dex])", Opt);
    static readonly Regex PureSeasonDir = new($@"^(?:season|series|s){Sep}*\d{{1,2}}$", Opt);
    static readonly Regex NonWord = new(@"[^\p{L}\p{N}]+", Opt);

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, EpisodeId> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Parse for a full path, remembered so lists can ask on every repaint.</summary>
    public static EpisodeId Of(string fullPath) =>
        Cache.GetOrAdd(fullPath, p => Parse(Path.GetFileName(p), Path.GetDirectoryName(p)));

    public static EpisodeId Of(Entry e) => Of(e.FullPath);

    public static EpisodeId Parse(string fileName, string? dirPath)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string clean = Brackets.Replace(stem, " ").Trim();
        if (clean.Length == 0) clean = stem;

        foreach (var rx in new[] { SxE, NxN, Words })
        {
            var m = rx.Match(clean);
            if (m.Success)
                return new EpisodeId(Title(m.Groups["t"].Value, dirPath), int.Parse(m.Groups["s"].Value), int.Parse(m.Groups["e"].Value));
        }

        var e = EOnly.Match(clean);
        if (!e.Success)
        {
            e = Trailing.Match(clean);
            // "Movie 1997 Remastered": a year after the title means a film, not episode 1997.
            if (e.Success && int.Parse(e.Groups["e"].Value) is >= 1900 and <= 2099) e = Match.Empty;
        }
        if (e.Success)
            return new EpisodeId(Title(e.Groups["t"].Value, dirPath), SeasonOf(dirPath), int.Parse(e.Groups["e"].Value));

        return new EpisodeId(Normalize(stem), 0, 0);
    }

    static int SeasonOf(string? dirPath)
    {
        var m = SeasonInDir.Match(DirName(dirPath));
        return m.Success ? int.Parse(m.Groups["s"].Value) : 1;
    }

    /// <summary>Series title from the file name, or from the folder when the file name has none (S01E02.mkv).</summary>
    static string Title(string fromFile, string? dirPath)
    {
        string title = Normalize(fromFile);
        if (title.Length > 0 || dirPath is null) return title;

        string dir = dirPath.TrimEnd('\\', '/');
        string name = Path.GetFileName(dir);
        if (PureSeasonDir.IsMatch(name))
            name = Path.GetFileName(Path.GetDirectoryName(dir)?.TrimEnd('\\', '/') ?? "");

        name = Brackets.Replace(name, " ");
        var season = SeasonInDir.Match(name);
        if (season.Success && season.Index > 0) name = name[..season.Index];
        return Normalize(name);
    }

    static string DirName(string? dirPath) =>
        dirPath is null ? "" : Path.GetFileName(dirPath.TrimEnd('\\', '/'));

    public static string Normalize(string s) => NonWord.Replace(s, " ").Trim().ToLowerInvariant();
}

/// <summary>Before = earlier episode than the mark; Current = the marked one, not watched to the end; Done = the marked one, finished.</summary>
public enum SeenStatus { None, Before, Current, Done }

public sealed record SeenMark(int Season, int Episode, string File, DateTime At,
    string? Dir = null, double Position = 0, double Duration = 0, bool Finished = false);

/// <summary>Remembers, per series, the last episode played, how far it got and whether it was finished.</summary>
public sealed class WatchState
{
    /// <summary>Played this far, an episode counts as watched (credits are rarely sat through).</summary>
    public const double FinishedFraction = 0.9;

    readonly string _file;
    readonly object _lock = new();
    readonly Dictionary<string, SeenMark> _map;
    DateTime _savedAt;
    bool _dirty;
    int _version;

    public WatchState(string file)
    {
        _file = file;
        try
        {
            _map = File.Exists(file)
                ? JsonSerializer.Deserialize<Dictionary<string, SeenMark>>(File.ReadAllText(file)) ?? new()
                : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _map = new();
        }
    }

    /// <summary>Changes whenever any row's status may have changed.</summary>
    public int Version => Volatile.Read(ref _version);

    static bool Same(SeenMark m, EpisodeId id) => m.Season == id.Season && m.Episode == id.Episode;

    /// <summary>A video was launched: it becomes its series' current episode.</summary>
    public void Mark(EpisodeId id, string fileName, string? dir)
    {
        if (id.Series.Length == 0) return;
        lock (_lock)
        {
            _map.TryGetValue(id.Series, out var old);
            // Launching the unfinished episode again keeps its position; anything else starts fresh.
            _map[id.Series] = old is not null && Same(old, id) && !old.Finished
                ? old with { File = fileName, Dir = dir ?? old.Dir, At = DateTime.UtcNow }
                : new SeenMark(id.Season, id.Episode, fileName, DateTime.UtcNow, dir);
            Touch();
        }
        Save();
    }

    /// <summary>Playback position report for the current episode. Returns true when it just became finished.</summary>
    public bool Progress(EpisodeId id, double position, double duration)
    {
        bool finishedNow = false;
        lock (_lock)
        {
            if (!_map.TryGetValue(id.Series, out var m) || !Same(m, id)) return false;
            bool finished = m.Finished || (duration > 0 && position >= duration * FinishedFraction);
            finishedNow = finished && !m.Finished;
            _map[id.Series] = m with { Position = position, Duration = duration, Finished = finished, At = DateTime.UtcNow };
            _dirty = true;
            if (finishedNow) Interlocked.Increment(ref _version);
        }
        if (finishedNow || (DateTime.UtcNow - _savedAt).TotalSeconds > 15) Save();
        return finishedNow;
    }

    /// <summary>Marks this episode, and so everything before it, as watched.</summary>
    public void SetDone(EpisodeId id, string fileName, string? dir)
    {
        if (id.Series.Length == 0) return;
        lock (_lock)
        {
            _map[id.Series] = new SeenMark(id.Season, id.Episode, fileName, DateTime.UtcNow, dir, Finished: true);
            Touch();
        }
        Save();
    }

    public void Clear(string series)
    {
        lock (_lock)
        {
            if (!_map.Remove(series)) return;
            Touch();
        }
        Save();
    }

    void Touch()
    {
        _dirty = true;
        Interlocked.Increment(ref _version);
    }

    public SeenMark? Get(string series)
    {
        lock (_lock) return _map.GetValueOrDefault(series);
    }

    /// <summary>Series ordered by when they were last played.</summary>
    public List<KeyValuePair<string, SeenMark>> Recent(int count)
    {
        lock (_lock) return _map.OrderByDescending(p => p.Value.At).Take(count).ToList();
    }

    public SeenStatus Status(EpisodeId id)
    {
        var mark = Get(id.Series);
        if (mark is null) return SeenStatus.None;
        int cmp = id.Season != mark.Season ? id.Season.CompareTo(mark.Season) : id.Episode.CompareTo(mark.Episode);
        return cmp < 0 ? SeenStatus.Before
             : cmp > 0 ? SeenStatus.None
             : mark.Finished ? SeenStatus.Done : SeenStatus.Current;
    }

    public static bool Watched(SeenStatus s) => s is SeenStatus.Before or SeenStatus.Done;

    /// <summary>
    /// Where to put the cursor in a folder: on the episode still being watched, or on the one
    /// after the last finished episode. Null when nothing here was watched.
    /// </summary>
    public int? PreferredIndex(IReadOnlyList<Entry> entries)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (e.Kind != EntryKind.Video) continue;
            var id = EpisodeParser.Of(e);
            if (id.Episode == 0) continue;
            switch (Status(id))
            {
                case SeenStatus.Current: return i;
                case SeenStatus.Done:
                    return i + 1 < entries.Count && entries[i + 1].Kind == EntryKind.Video ? i + 1 : i;
            }
        }
        return null;
    }

    /// <summary>
    /// Space bar: flips a row between watched and not watched. Watched rows hand the mark back
    /// to the episode before them (or drop it); unwatched rows become the finished mark.
    /// </summary>
    public void Toggle(Entry entry, IReadOnlyList<Entry> entries)
    {
        var id = EpisodeParser.Of(entry);
        if (!Watched(Status(id)))
        {
            SetDone(id, entry.Name, Path.GetDirectoryName(entry.FullPath));
            return;
        }

        Entry? previous = null;
        EpisodeId? previousId = null;
        foreach (var e in entries)
        {
            if (e.Kind != EntryKind.Video) continue;
            var other = EpisodeParser.Of(e);
            if (other.Series != id.Series) continue;
            bool earlier = other.Season != id.Season ? other.Season < id.Season : other.Episode < id.Episode;
            bool later = previousId is null
                || (other.Season != previousId.Season ? other.Season > previousId.Season : other.Episode > previousId.Episode);
            if (earlier && later) (previous, previousId) = (e, other);
        }
        if (previous is null) Clear(id.Series);
        else SetDone(previousId!, previous.Name, Path.GetDirectoryName(previous.FullPath));
    }

    public void Save()
    {
        string json;
        lock (_lock)
        {
            if (!_dirty) return;
            _dirty = false;
            _savedAt = DateTime.UtcNow;
            json = JsonSerializer.Serialize(_map, new JsonSerializerOptions { WriteIndented = true });
        }
        try
        {
            File.WriteAllText(_file + ".tmp", json);
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write(ex);
        }
    }
}
