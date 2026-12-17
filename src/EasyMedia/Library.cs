using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace EasyMedia;

/// <param name="Hay">Normalised name the search runs against.</param>
/// <param name="Hash">Content fingerprint of a video (see <see cref="ContentHash"/>); null for everything else.</param>
public sealed record IndexItem(string Path, string Name, EntryKind Kind, long Size, long MTicks, string Hay, string? Hash = null);

/// <param name="AllFiles">Index every file; otherwise only folders, programs and videos (game folders).</param>
public sealed record IndexRoot(string Path, int Depth, bool AllFiles);

/// <summary>
/// Fingerprint of a file's contents: its length plus samples from the start, middle and end.
/// Reading a few hundred kilobytes is enough to notice a replaced or re-encoded video without
/// reading gigabytes.
/// </summary>
public static class ContentHash
{
    const int Sample = 64 * 1024;

    public static string? Of(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);
            using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            long length = f.Length;
            sha.AppendData(BitConverter.GetBytes(length));
            var buffer = new byte[Sample];
            foreach (long at in new[] { 0L, Math.Max(0, length / 2 - Sample / 2), Math.Max(0, length - Sample) }.Distinct())
            {
                f.Position = at;
                int read = f.ReadAtLeast(buffer, Sample, throwOnEndOfStream: false);
                sha.AppendData(buffer, 0, read);
            }
            return Convert.ToHexString(sha.GetHashAndReset(), 0, 12);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// List of everything under the roots, built in the background and kept in the musql database
/// when there is one. Serves the search, folder progress counts, finding a file by name and the
/// content fingerprints the media cache is keyed on.
/// </summary>
public sealed class LibraryIndex
{
    static readonly StringComparer ByPath = StringComparer.OrdinalIgnoreCase;

    readonly MusqlStore? _store;
    IndexItem[] _items = Array.Empty<IndexItem>();
    Dictionary<string, IndexItem> _byPath = new(ByPath);
    int _building;
    int _version;

    /// <param name="store">When given, the last scan is loaded from it at once and searches run in it.</param>
    public LibraryIndex(MusqlStore? store = null)
    {
        _store = store;
        if (store is null) return;
        try
        {
            Publish(store.LoadItems().ToArray());
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            Log.Write(ex);
        }
    }

    static bool IsStoreFailure(Exception ex) =>
        ex is MusqlException or System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException;

    public DateTime BuiltAt { get; private set; }
    public int Version => Volatile.Read(ref _version);
    public IReadOnlyList<IndexItem> Items => Volatile.Read(ref _items);

    void Publish(IndexItem[] items)
    {
        Array.Sort(items, (a, b) => ByPath.Compare(a.Path, b.Path));
        var byPath = new Dictionary<string, IndexItem>(items.Length, ByPath);
        foreach (var i in items) byPath[i.Path] = i;
        Volatile.Write(ref _byPath, byPath);
        Volatile.Write(ref _items, items);
        if (items.Length > 0) Interlocked.Increment(ref _version);
    }

    /// <summary>
    /// Scans the roots on a low-priority thread; a scan already running is left alone.
    /// With <paramref name="rehash"/> every video's contents are fingerprinted again, which is how
    /// a file changed without its size or date changing gets noticed; without it, fingerprints of
    /// files whose size and date are unchanged are carried over.
    /// </summary>
    public void Rebuild(IReadOnlyList<IndexRoot> roots, bool rehash, Action? done = null)
    {
        if (Interlocked.Exchange(ref _building, 1) == 1) return;
        new Thread(() =>
        {
            try
            {
                var before = Volatile.Read(ref _byPath);
                string? Fingerprint(FileInfo f) =>
                    !rehash && before.TryGetValue(f.FullName, out var old) && old.Hash is not null
                    && old.Size == f.Length && old.MTicks == f.LastWriteTimeUtc.Ticks
                        ? old.Hash
                        : ContentHash.Of(f.FullName);

                var items = roots.SelectMany(r => Scan(r, Fingerprint)).ToArray();
                Publish(items);
                BuiltAt = DateTime.UtcNow;
                done?.Invoke();

                if (_store is not null)
                {
                    var now = Volatile.Read(ref _byPath);
                    _store.ApplyItems(
                        items.Where(i => !before.TryGetValue(i.Path, out var old) || old != i).ToList(),
                        before.Keys.Where(p => !now.ContainsKey(p)).ToList());
                }
            }
            catch (Exception ex)
            {
                Log.Write(ex);
            }
            finally
            {
                Volatile.Write(ref _building, 0);
            }
        })
        { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "easymedia-index" }.Start();
    }

    public static IndexItem Item(string path, EntryKind kind, long size, long mticks, string? hash = null)
    {
        string name = System.IO.Path.GetFileName(path);
        string stem = kind == EntryKind.Folder ? name : System.IO.Path.GetFileNameWithoutExtension(name);
        return new IndexItem(path, name, kind, size, mticks, EpisodeParser.Normalize(stem), hash);
    }

    static IEnumerable<IndexItem> Scan(IndexRoot root, Func<FileInfo, string?> fingerprint)
    {
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root.Path.TrimEnd('\\'), 1));
        while (stack.Count > 0)
        {
            var (dir, depth) = stack.Pop();
            List<FileSystemInfo> infos;
            try
            {
                infos = new DirectoryInfo(dir + "\\").EnumerateFileSystemInfos().ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                continue;
            }

            foreach (var info in infos)
            {
                if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if (info is DirectoryInfo)
                {
                    yield return Item(info.FullName, EntryKind.Folder, 0, info.LastWriteTimeUtc.Ticks);
                    if (depth < root.Depth) stack.Push((info.FullName, depth + 1));
                }
                else if (info is FileInfo f)
                {
                    var kind = Browser.KindOf(f.Name);
                    if (kind == EntryKind.Video)
                        yield return Item(f.FullName, kind, f.Length, f.LastWriteTimeUtc.Ticks, fingerprint(f));
                    else if (kind == EntryKind.Exe || root.AllFiles)
                        yield return Item(f.FullName, kind, f.Length, f.LastWriteTimeUtc.Ticks);
                }
            }
        }
    }

    /// <summary>The fingerprint the index holds for this exact file (same size and date), if any.</summary>
    public string? HashOf(Entry e) =>
        Volatile.Read(ref _byPath).TryGetValue(e.FullPath, out var i) && i.Size == e.Size && i.MTicks == e.MTicks
            ? i.Hash : null;

    /// <summary>Searches in the database when there is one, otherwise in memory; ranking is the same.</summary>
    public List<IndexItem> Search(string query, int limit)
    {
        if (_store is not null)
        {
            try
            {
                var words = EpisodeParser.Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return Search(_store.Search(words, 5000), query, limit);
            }
            catch (Exception ex) when (IsStoreFailure(ex))
            {
                Log.Write(ex);
            }
        }
        return Search(Items, query, limit);
    }

    /// <summary>
    /// Every word of the query must appear in the name (case, dots and dashes ignored). Matches at
    /// the start of a word and shorter names rank higher; videos, then folders, then programs, then other files.
    /// </summary>
    public static List<IndexItem> Search(IReadOnlyList<IndexItem> items, string query, int limit)
    {
        var words = EpisodeParser.Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return new();

        var hits = new List<(int Score, IndexItem Item)>();
        foreach (var item in items)
        {
            int score = item.Kind switch { EntryKind.Video => 0, EntryKind.Folder => 3, EntryKind.Exe => 5, _ => 7 };
            bool all = true;
            foreach (var w in words)
            {
                int at = item.Hay.IndexOf(w, StringComparison.Ordinal);
                if (at < 0) { all = false; break; }
                score += at == 0 ? 0 : item.Hay[at - 1] == ' ' ? 2 : 8;
            }
            if (all) hits.Add((score, item));
        }
        return hits.OrderBy(h => h.Score).ThenBy(h => System.IO.Path.GetDirectoryName(h.Item.Path)!.Length).ThenBy(h => h.Item.Path, NaturalComparer.Instance)
            .Take(limit).Select(h => h.Item).ToList();
    }

    /// <summary>Videos anywhere below a folder.</summary>
    public IEnumerable<IndexItem> VideosUnder(string dir)
    {
        var items = Volatile.Read(ref _items);
        string prefix = dir.TrimEnd('\\') + "\\";
        int lo = 0, hi = items.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (ByPath.Compare(items[mid].Path, prefix) < 0) lo = mid + 1;
            else hi = mid;
        }
        for (int i = lo; i < items.Length && items[i].Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase); i++)
            if (items[i].Kind == EntryKind.Video) yield return items[i];
    }

    public IEnumerable<IndexItem> Videos => Items.Where(i => i.Kind == EntryKind.Video);

    public string? FindFile(string name) =>
        Items.FirstOrDefault(i => i.Kind != EntryKind.Folder && i.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Path;
}

/// <summary>Decides whether a folder is a game that can be started directly.</summary>
public static class GameFinder
{
    // Installers, redistributables, crash reporters and other helpers that sit next to the real program.
    static readonly Regex Junk = new(
        @"^(unins|uninst|setup|install|vc_?redist|vcredist|dxsetup|dxwebsetup|dotnet|ndp\d|directx|oalinst|physx|"
        + @"crash|unitycrashhandler|ue4prereq|ueprereq|cefprocess|cef_|notification_helper|quicksfv|7z|register|"
        + @"activat|update|patch|redist|touchup|cleanup|easyanticheat|eac_|battleye|beservice|beclient|sendrpt|"
        + @"bugreport|report|helper|subprocess|benchmark|config|settings|langselect|language)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    static string Compact(string s) => EpisodeParser.Normalize(s).Replace(" ", "");

    /// <summary>The one program to start for this folder, or null when there is no obvious choice.</summary>
    public static string? Pick(string folderName, IReadOnlyList<string> exeNames)
    {
        var real = exeNames.Where(n => !Junk.IsMatch(Path.GetFileNameWithoutExtension(n))).ToList();
        if (real.Count == 1) return real[0];
        if (real.Count == 0) return null;

        string folder = Compact(folderName);
        var exact = real.Where(n => Compact(Path.GetFileNameWithoutExtension(n)) == folder).ToList();
        if (exact.Count == 1) return exact[0];

        var related = real.Where(n =>
        {
            string stem = Compact(Path.GetFileNameWithoutExtension(n));
            return stem.Length >= 4 && (folder.Contains(stem) || stem.Contains(folder));
        }).ToList();
        if (related.Count == 1) return related[0];
        var x64 = related.Where(n => n.Contains("64")).ToList();
        return x64.Count == 1 ? x64[0] : null;
    }

    public static string? Find(string dir)
    {
        try
        {
            var exes = Directory.EnumerateFiles(dir, "*.exe").Select(f => Path.GetFileName(f)!).ToList();
            var pick = Pick(Path.GetFileName(dir.TrimEnd('\\')), exes);
            return pick is null ? null : Path.Combine(dir, pick);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

public static class SteamLibrary
{
    static readonly Regex AppId = new(@"""appid""\s+""(\d+)""", RegexOptions.IgnoreCase);
    static readonly Regex AppName = new(@"""name""\s+""([^""]*)""", RegexOptions.IgnoreCase);
    static readonly Regex LibPath = new(@"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase);
    static readonly Regex Tool = new(@"^(Steamworks Common|Steam Linux Runtime|Proton\b|Steam Controller Configs)", RegexOptions.IgnoreCase);

    /// <summary>App id and name from an appmanifest_*.acf file; null for runtimes and other non-games.</summary>
    public static (string Id, string Name)? ParseManifest(string text)
    {
        var id = AppId.Match(text);
        var name = AppName.Match(text);
        if (!id.Success || !name.Success || Tool.IsMatch(name.Groups[1].Value)) return null;
        return (id.Groups[1].Value, name.Groups[1].Value);
    }

    /// <summary>Library folders Steam knows about, plus the configured ones.</summary>
    public static List<string> Folders(IEnumerable<string> configured, bool detect = true)
    {
        var found = new List<string>(configured);
        if (detect) try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is string steam)
            {
                steam = steam.Replace('/', '\\');
                found.Add(steam);
                string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                    foreach (Match m in LibPath.Matches(File.ReadAllText(vdf)))
                        found.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Write(ex);
        }
        return found.Select(f => f.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<Entry> Games(IEnumerable<string> configured, bool detect = true)
    {
        var games = new Dictionary<string, Entry>();
        foreach (var lib in Folders(configured, detect))
        {
            string apps = Path.Combine(lib, "steamapps");
            try
            {
                if (!Directory.Exists(apps)) continue;
                foreach (var file in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
                {
                    if (ParseManifest(File.ReadAllText(file)) is not { } app) continue;
                    games[app.Id] = new Entry(app.Name, "steam:" + app.Id, EntryKind.Steam, 0,
                        Target: "steam://rungameid/" + app.Id, Detail: "STEAM");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write(ex);
            }
        }
        return games.Values.OrderBy(e => e.Name, NaturalComparer.Instance).ToList();
    }
}

public sealed record RecentItem(string Path, string Name, EntryKind Kind, string? Target, DateTime At);

/// <summary>The last things launched, newest first.</summary>
public sealed class RecentStore
{
    const int Max = 30;
    readonly string _file;
    readonly object _lock = new();
    readonly List<RecentItem> _items;

    public RecentStore(string file)
    {
        _file = file;
        try
        {
            _items = File.Exists(file)
                ? JsonSerializer.Deserialize<List<RecentItem>>(File.ReadAllText(file)) ?? new()
                : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _items = new();
        }
    }

    public void Add(Entry e)
    {
        string json;
        lock (_lock)
        {
            _items.RemoveAll(i => i.Path.Equals(e.FullPath, StringComparison.OrdinalIgnoreCase));
            _items.Insert(0, new RecentItem(e.FullPath, e.Name, e.Kind, e.Target, DateTime.UtcNow));
            if (_items.Count > Max) _items.RemoveRange(Max, _items.Count - Max);
            json = JsonSerializer.Serialize(_items, new JsonSerializerOptions { WriteIndented = true });
        }
        try { File.WriteAllText(_file, json); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write(ex); }
    }

    /// <summary>Entries for the items that still exist.</summary>
    public List<Entry> Entries()
    {
        List<RecentItem> items;
        lock (_lock) items = _items.ToList();

        var list = new List<Entry>();
        foreach (var i in items)
        {
            if (i.Kind == EntryKind.Steam)
                list.Add(new Entry(i.Name, i.Path, i.Kind, 0, Target: i.Target, Detail: "STEAM"));
            else if (i.Kind == EntryKind.Game)
            {
                if (i.Target is not null && File.Exists(i.Target))
                    list.Add(new Entry(i.Name, i.Path, i.Kind, 0, Target: i.Target, Detail: System.IO.Path.GetFileName(i.Target)));
            }
            else
            {
                var f = new FileInfo(i.Path);
                if (f.Exists) list.Add(new Entry(i.Name, i.Path, i.Kind, f.Length, f.LastWriteTimeUtc.Ticks));
            }
        }
        return list;
    }
}

public static class FileOps
{
    /// <summary>Moves a file or folder to the Recycle Bin.</summary>
    public static void Recycle(string path)
    {
        if (Directory.Exists(path))
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        else
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }

    public static string FreeSpace(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root)) return "";
            return $"{root.TrimEnd('\\')} {SizeText.Format(new DriveInfo(root).AvailableFreeSpace)} free";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "";
        }
    }
}

/// <summary>Works out what to offer at the top of the root list and how far along folders are.</summary>
public sealed class Shelf
{
    readonly WatchState _watch;
    readonly LibraryIndex _index;
    readonly Dictionary<string, (int Index, int Watch, int Seen, int Total)> _progress = new(StringComparer.OrdinalIgnoreCase);

    public Shelf(WatchState watch, LibraryIndex index)
    {
        _watch = watch;
        _index = index;
    }

    static bool After(EpisodeId a, SeenMark m) =>
        a.Season != m.Season ? a.Season > m.Season : a.Episode > m.Episode;

    /// <summary>The file to play next in a series: the unfinished episode, or the one after the last finished.</summary>
    public string? NextFor(string series, SeenMark mark)
    {
        string? dir = mark.Dir;
        if (dir is null && _index.FindFile(mark.File) is { } found) dir = Path.GetDirectoryName(found);
        if (dir is null || !Directory.Exists(dir)) return null;

        List<(string Path, EpisodeId Id)> InSeries(IEnumerable<string> paths) => paths
            .Where(p => Browser.KindOf(p) == EntryKind.Video)
            .Select(p => (Path: p, Id: EpisodeParser.Of(p)))
            .Where(x => x.Id.Series == series)
            .OrderBy(x => x.Id.Season).ThenBy(x => x.Id.Episode)
            .ToList();

        List<(string Path, EpisodeId Id)> here;
        try { here = InSeries(Directory.EnumerateFiles(dir)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }

        if (!mark.Finished)
            return here.FirstOrDefault(x => x.Id.Season == mark.Season && x.Id.Episode == mark.Episode).Path;
        if (mark.Episode == 0) return null; // a finished film has no "next"

        var next = here.FirstOrDefault(x => After(x.Id, mark)).Path;
        if (next is not null) return next;

        // Next season usually lives in a sibling folder.
        var parent = Path.GetDirectoryName(dir.TrimEnd('\\'));
        return parent is null ? null
            : InSeries(_index.VideosUnder(parent).Select(i => i.Path)).FirstOrDefault(x => After(x.Id, mark)).Path;
    }

    /// <summary>Up to three "continue" rows for the most recently played series.</summary>
    public List<Entry> ContinueRows()
    {
        var rows = new List<Entry>();
        foreach (var (series, mark) in _watch.Recent(8))
        {
            if (rows.Count == 3) break;
            // A film that was only opened, never really played, is not something to continue.
            if (mark.Episode == 0 && mark.Position <= 30) continue;
            if (NextFor(series, mark) is not { } path) continue;
            var f = new FileInfo(path);
            if (!f.Exists) continue;
            string verb = mark.Finished ? "NEXT" : mark.Position > 30 ? "RESUME" : "PLAY";
            rows.Add(new Entry(f.Name, f.FullName, EntryKind.Video, f.Length, f.LastWriteTimeUtc.Ticks,
                Label: $"{verb}  {f.Name}"));
        }
        return rows;
    }

    /// <summary>Watched and total video counts below a folder. Total is 0 until the index is built.</summary>
    public (int Seen, int Total) Progress(string dir)
    {
        int iv = _index.Version, wv = _watch.Version;
        if (_progress.TryGetValue(dir, out var c) && c.Index == iv && c.Watch == wv) return (c.Seen, c.Total);

        int seen = 0, total = 0;
        foreach (var v in _index.VideosUnder(dir))
        {
            total++;
            if (WatchState.Watched(_watch.Status(EpisodeParser.Of(v.Path)))) seen++;
        }
        _progress[dir] = (iv, wv, seen, total);
        return (seen, total);
    }
}
