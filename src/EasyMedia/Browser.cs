using System.IO;

namespace EasyMedia;

public enum EntryKind { Parent, Folder, Video, Exe, File }

public sealed record Entry(string Name, string FullPath, EntryKind Kind, long Size);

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

    readonly IReadOnlyList<string> _roots;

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

    public Entry? Selected =>
        SelectedIndex >= 0 && SelectedIndex < Entries.Count ? Entries[SelectedIndex] : null;

    public string Title => CurrentPath is null ? "EASYMEDIA" : CurrentPath + "\\";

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

    public void Up()
    {
        if (CurrentPath is null) return;
        var here = CurrentPath;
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
            foreach (var r in _roots)
                list.Add(new Entry(RootName(r), r, EntryKind.Folder, 0));
        }
        else
        {
            list.Add(new Entry("..", path, EntryKind.Parent, 0));
            try
            {
                var dirs = new List<Entry>();
                var files = new List<Entry>();
                foreach (var info in new DirectoryInfo(path + "\\").EnumerateFileSystemInfos())
                {
                    if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    if (info is DirectoryInfo)
                        dirs.Add(new Entry(info.Name, info.FullName, EntryKind.Folder, 0));
                    else if (info is FileInfo f)
                        files.Add(new Entry(f.Name, f.FullName, KindOf(f.Name), f.Length));
                }
                Comparison<Entry> byName = (a, b) => NaturalComparer.Instance.Compare(a.Name, b.Name);
                dirs.Sort(byName);
                files.Sort(byName);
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
        if (index < 0) index = path is not null && list.Count > 1 ? 1 : 0;

        CurrentPath = path;
        Error = error;
        Entries = list;
        SelectedIndex = index;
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
