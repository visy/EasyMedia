using System.IO;

namespace EasyMedia;

/// <summary>Game = a folder that launches its one obvious exe; Steam = an installed Steam game.</summary>
public enum EntryKind { Parent, Folder, Video, Exe, File, Game, Steam }

/// <param name="MTicks">Last write time, part of the media cache key.</param>
/// <param name="Subs">Languages of separate subtitle files found for a video.</param>
/// <param name="Label">Text shown instead of the name.</param>
/// <param name="Target">What to launch when it is not FullPath itself (a game folder's exe, a steam:// link).</param>
/// <param name="Detail">Text for the right-hand column instead of the usual one.</param>
public sealed record Entry(string Name, string FullPath, EntryKind Kind, long Size,
    long MTicks = 0, IReadOnlyList<string>? Subs = null,
    string? Label = null, string? Target = null, string? Detail = null);

/// <summary>Navigation state: a virtual root list of configured folders, then the real file system below.</summary>
public sealed class Browser
{
    static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".m4v", ".webm", ".mpg", ".mpeg",
        ".ts", ".m2ts", ".flv", ".ogv", ".divx", ".vob", ".3gp",
    };

    static readonly HashSet<string> ExeExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".lnk", ".url", ".msi",
    };

    IReadOnlyList<string> _roots;

    /// <summary>Replaces the folders on the top list; the caller refreshes.</summary>
    public void SetRoots(IEnumerable<string> roots) => _roots = roots.Select(Trim).ToList();

    public Browser(IEnumerable<string> roots)
    {
        _roots = roots.Select(Trim).ToList();
        Load(null, null);
    }

    /// <summary>Null means the root list.</summary>
    public string? CurrentPath { get; private set; }
    public IReadOnlyList<Entry> Entries { get; private set; } = Array.Empty<Entry>();
    public int SelectedIndex { get; private set; }
    public string? Error { get; private set; }

    /// <summary>Asked for the row to select when a folder is opened fresh; null keeps the default.</summary>
    public Func<IReadOnlyList<Entry>, int?>? Preferred { get; set; }

    /// <summary>Lists a virtual location; its path starts with ':' (":steam", ":recent", ":search").</summary>
    public Func<string, List<Entry>>? VirtualLister { get; set; }

    /// <summary>Extra rows for the root list: Top goes above the configured folders, Bottom below.</summary>
    public Func<(List<Entry> Top, List<Entry> Bottom)>? RootExtras { get; set; }

    /// <summary>Given (listed folder, subfolder), returns a Game entry when the subfolder is a launchable game.</summary>
    public Func<string, string, long, Entry?>? GameFolder { get; set; }

    /// <summary>True for folders where only subfolders and programs are listed (game folders).</summary>
    public Func<string, bool>? ProgramsOnly { get; set; }

    /// <summary>Newest first instead of by name.</summary>
    public bool SortNewest { get; set; }

    public static bool IsVirtual(string? path) => path is not null && path.StartsWith(':');

    public Entry? Selected =>
        SelectedIndex >= 0 && SelectedIndex < Entries.Count ? Entries[SelectedIndex] : null;

    public string Title => CurrentPath is null ? "EASYMEDIA"
        : IsVirtual(CurrentPath) ? CurrentPath[1..].ToUpperInvariant()
        : CurrentPath + "\\";

    /// <summary>Goes straight to a folder or virtual location.</summary>
    public void Open(string path, string? selectName = null) => Load(IsVirtual(path) ? path : Trim(path), selectName);

    public static EntryKind KindOf(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return VideoExts.Contains(ext) ? EntryKind.Video
             : ExeExts.Contains(ext) ? EntryKind.Exe
             : EntryKind.File;
    }

    public void Refresh() => Load(CurrentPath, Selected?.Name);

    public void Move(int delta) => MoveTo(SelectedIndex + delta);

    public void MoveTo(int index) =>
        SelectedIndex = Entries.Count == 0 ? 0 : Math.Clamp(index, 0, Entries.Count - 1);

    /// <summary>Opens the selected folder, or returns the selected file's path for launching.</summary>
    public string? Activate()
    {
        var e = Selected;
        if (e is null) return null;
        switch (e.Kind)
        {
            case EntryKind.Parent: Up(); return null;
            case EntryKind.Folder: Load(e.FullPath, null); return null;
            default: return e.FullPath;
        }
    }

    /// <summary>Back to the top list from anywhere.</summary>
    public void Top() => Load(null, null);

    public void Up()
    {
        if (CurrentPath is null) return;
        var here = CurrentPath;
        if (IsVirtual(here))
        {
            Load(null, here[1..].ToUpperInvariant());
            return;
        }
        if (_roots.Contains(here, StringComparer.OrdinalIgnoreCase))
        {
            Load(null, RootName(here));
            return;
        }
        var parent = Path.GetDirectoryName(here);
        if (parent is null) Load(null, null);
        else Load(Trim(parent), Path.GetFileName(here));
    }

    /// <summary>Selects the first entry whose name starts with the prefix.</summary>
    public bool JumpTo(string prefix)
    {
        if (prefix.Length == 0) return false;
        for (int i = 0; i < Entries.Count; i++)
        {
            if (Entries[i].Kind == EntryKind.Parent) continue;
            if (Entries[i].Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                SelectedIndex = i;
                return true;
            }
        }
        return false;
    }

    void Load(string? path, string? selectName)
    {
        var list = new List<Entry>();
        string? error = null;

        if (path is null)
        {
            var extras = RootExtras?.Invoke();
            if (extras is { } x) list.AddRange(x.Top);
            foreach (var r in _roots)
                list.Add(new Entry(RootName(r), r, EntryKind.Folder, 0));
            if (extras is { } y) list.AddRange(y.Bottom);
        }
        else if (IsVirtual(path))
        {
            list.Add(new Entry("..", path, EntryKind.Parent, 0));
            try
            {
                if (VirtualLister is not null) list.AddRange(VirtualLister(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = ex.Message;
            }
        }
        else
        {
            list.Add(new Entry("..", path, EntryKind.Parent, 0));
            try
            {
                var dirs = new List<Entry>();
                var files = new List<Entry>();
                var infos = new DirectoryInfo(path + "\\").EnumerateFileSystemInfos()
                    .Where(i => (i.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0).ToList();
                if (ProgramsOnly?.Invoke(path) == true)
                    infos = infos.Where(i => i is DirectoryInfo || KindOf(i.Name) == EntryKind.Exe).ToList();
                var names = infos.OfType<FileInfo>().Select(f => f.Name).ToList();
                bool oneVideo = names.Count(n => KindOf(n) == EntryKind.Video) == 1;
                var subsDir = infos.OfType<DirectoryInfo>().FirstOrDefault(d => Sidecars.IsSubsFolder(d.Name));
                var subsNames = FileNames(subsDir?.FullName);

                foreach (var info in infos)
                {
                    if (info is DirectoryInfo)
                    {
                        long changed = info.LastWriteTimeUtc.Ticks;
                        dirs.Add(GameFolder?.Invoke(path, info.FullName, changed)
                                 ?? new Entry(info.Name, info.FullName, EntryKind.Folder, 0, changed));
                    }
                    else if (info is FileInfo f)
                    {
                        var kind = KindOf(f.Name);
                        IReadOnlyList<string>? subs = null;
                        if (kind == EntryKind.Video)
                        {
                            var langs = Sidecars.Langs(f.Name, names, subsNames, oneVideo);
                            if (subsDir is not null)
                            {
                                // Season packs keep each episode's subtitles in Subs\<episode name>\.
                                var own = FileNames(Path.Combine(subsDir.FullName, Path.GetFileNameWithoutExtension(f.Name)));
                                langs.UnionWith(Sidecars.Langs(f.Name, Array.Empty<string>(), own, true));
                            }
                            subs = langs.ToList();
                        }
                        files.Add(new Entry(f.Name, f.FullName, kind, f.Length, f.LastWriteTimeUtc.Ticks, subs));
                    }
                }
                Comparison<Entry> order = SortNewest
                    ? (a, b) => b.MTicks.CompareTo(a.MTicks)
                    : (a, b) => NaturalComparer.Instance.Compare(a.Name, b.Name);
                dirs.Sort(order);
                files.Sort(order);
                list.AddRange(dirs);
                list.AddRange(files);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                error = ex.Message;
            }
        }

        int index = selectName is null
            ? -1
            : list.FindIndex(e => e.Kind != EntryKind.Parent && string.Equals(e.Name, selectName, StringComparison.OrdinalIgnoreCase));
        if (index < 0 && selectName is null && Preferred?.Invoke(list) is int wanted && wanted >= 0 && wanted < list.Count)
            index = wanted;
        if (index < 0) index = path is not null && list.Count > 1 ? 1 : 0;

        CurrentPath = path;
        Error = error;
        Entries = list;
        SelectedIndex = index;
    }

    static List<string> FileNames(string? dir)
    {
        if (dir is null) return new();
        try
        {
            return Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir).Select(f => Path.GetFileName(f)!).ToList()
                : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    static string Trim(string path)
    {
        var p = path.Trim().Replace('/', '\\').TrimEnd('\\');
        return p;
    }

    static string RootName(string root)
    {
        var name = Path.GetFileName(root);
        return string.IsNullOrEmpty(name) ? root : name;
    }
}

/// <summary>Case-insensitive ordering where digit runs compare as numbers (E2 before E10).</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    static bool IsDigit(char c) => c is >= '0' and <= '9';

    public int Compare(string? a, string? b)
    {
        a ??= "";
        b ??= "";
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (IsDigit(a[i]) && IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && IsDigit(a[i])) i++;
                while (j < b.Length && IsDigit(b[j])) j++;
                var na = a.AsSpan(si, i - si).TrimStart('0');
                var nb = b.AsSpan(sj, j - sj).TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                int c = na.CompareTo(nb, StringComparison.Ordinal);
                if (c != 0) return c;
            }
            else
            {
                int c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                if (c != 0) return c;
                i++;
                j++;
            }
        }
        int rest = (a.Length - i).CompareTo(b.Length - j);
        return rest != 0 ? rest : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }
}

public static class SizeText
{
    public static string Format(long bytes)
    {
        if (bytes < 1024) return bytes + "B";
        string[] units = { "K", "M", "G", "T" };
        double v = bytes;
        int u = -1;
        do { v /= 1024; u++; } while (v >= 1024 && u < units.Length - 1);
        return (v >= 100 ? v.ToString("0", System.Globalization.CultureInfo.InvariantCulture)
                         : v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)) + units[u];
    }
}
