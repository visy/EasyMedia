using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace EasyMedia;

public sealed class Config
{
    /// <summary>Every folder on the top list: media folders and game folders.</summary>
    public List<string> Roots { get; set; } = new();

    /// <summary>Fullscreen apps that do not block the hotkey. The default handler for video files is added automatically.</summary>
    public List<string> PlayerExes { get; set; } = new() { "wmplayer.exe", "Microsoft.Media.Player.exe", "Video.UI.exe" };

    /// <summary>Switch PotPlayer to fullscreen after a video is launched.</summary>
    public bool PlayerFullscreen { get; set; } = true;

    /// <summary>Play the next episode when PotPlayer reaches the end of one.</summary>
    public bool AutoNext { get; set; } = true;

    /// <summary>Keep these PotPlayer preferences set: no on-screen messages, one window, no folder playlist.</summary>
    public bool PotPlayerHideMessages { get; set; } = true;
    public bool PotPlayerSingleInstance { get; set; } = true;
    public bool PotPlayerSingleFile { get; set; } = true;

    /// <summary>Roots whose subfolders are games: a folder with one obvious exe launches it on Enter.</summary>
    public List<string> GameRoots { get; set; } = new();

    /// <summary>How many folder levels below a game root are indexed for search (0 = all).</summary>
    public int GameIndexDepth { get; set; } = 3;

    /// <summary>Steam libraries besides the ones Steam itself knows about.</summary>
    /// <summary>Also list the libraries Steam itself has registered.</summary>
    public bool SteamAutoDetect { get; set; } = true;

    public List<string> SteamLibraries { get; set; } = new();

    /// <summary>List installed Steam games under STEAM on the top list.</summary>
    public bool ShowSteam { get; set; } = true;

    /// <summary>musqld program serving the search index and probe cache; a bare name is looked up next to easymedia.exe.</summary>
    public string Musqld { get; set; } = "musqld.exe";

    public bool Autostart { get; set; } = true;
    /// <summary>Key that opens the panel: hardware scan code (0x29 is the key left of 1), whether it is an
    /// extended key, and modifiers that must be held (1 Ctrl, 2 Alt, 4 Shift, 8 Win, added together).</summary>
    public int ScanCode { get; set; } = 0x29;
    public bool HotkeyExtended { get; set; }
    public int HotkeyModifiers { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public KeyCombo Hotkey
    {
        get => KeyCombo.From(ScanCode, HotkeyExtended, HotkeyModifiers);
        set => (ScanCode, HotkeyExtended, HotkeyModifiers) = (value.ScanCode, value.Extended, value.Modifiers);
    }
    public string Font { get; set; } = "Consolas";
    public double FontSize { get; set; } = 28;
    public double HeightFraction { get; set; } = 1.0 / 3;
    /// <summary>Single-line logo at the left of the top bar. Empty hides it.</summary>
    public string Logo { get; set; } = "\u2591\u2592\u2593\u2588\u258C \u039E\u039BSY\u00B7M\u039EDI\u039B \u2590\u2588\u2593\u2592\u2591";
    /// <summary>ffprobe used to read video runtime and subtitle tracks: a name looked up on PATH, or a full path.</summary>
    public string Ffprobe { get; set; } = "ffprobe";
    public int SlideMs { get; set; } = 260;

    public string Background { get; set; } = "#0000A8";
    public string BarBackground { get; set; } = "#A8A8A8";
    public string BarText { get; set; } = "#000000";
    public string SelectionBackground { get; set; } = "#55FFFF";
    public string SelectionText { get; set; } = "#000000";
    public string FolderColor { get; set; } = "#FFFF55";
    public string VideoColor { get; set; } = "#55FF55";
    public string ExeColor { get; set; } = "#FF55FF";
    public string FileColor { get; set; } = "#C0C0C0";
    /// <summary>Episodes before the last one watched.</summary>
    public string SeenColor { get; set; } = "#00A800";
    public string ErrorColor { get; set; } = "#A80000";

    /// <summary>True when no settings file existed at startup: the setup screen is shown.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool FirstRun { get; private set; }

    public static string Dir => AppContext.BaseDirectory;
    static string FilePath => Path.Combine(Dir, "easymedia.json");

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    public static Config Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath), Options) ?? new Config();
        }
        catch (Exception ex)
        {
            Log.Write(ex);
            return new Config();
        }

        var cfg = new Config { FirstRun = true };
        cfg.Save();
        return cfg;
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this, Options));
            File.Move(FilePath + ".tmp", FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write(ex);
        }
    }
}

/// <summary>The setup screen: its rows and the changes it makes to the settings.</summary>
public static class Setup
{
    public const string Path = ":setup";
    public const string Prefix = ":set:";
    public const string AddMedia = Prefix + "addmedia";
    public const string AddGames = Prefix + "addgames";
    public const string Steam = Prefix + "steam";
    public const string Done = Prefix + "done";
    public const string Key = Prefix + "key";
    public const string Startup = Prefix + "startup";
    public const string PotPlayer = Prefix + "potplayer";
    public const string Remove = Prefix + "rm:";

    static string Trim(string p) => p.Length > 3 ? p.TrimEnd('\\') : p;

    static bool Same(string a, string b) => Trim(a).Equals(Trim(b), StringComparison.OrdinalIgnoreCase);

    public static bool IsGame(Config cfg, string root) => cfg.GameRoots.Any(g => Same(g, root));

    public static List<Entry> Rows(Config cfg, string keyName)
    {
        var rows = new List<Entry>();
        rows.Add(new Entry("key", Key, EntryKind.File, 0, Label: "OPEN KEY  " + keyName, Detail: "ENTER changes"));
        foreach (var r in cfg.Roots.Where(r => !IsGame(cfg, r)))
            rows.Add(new Entry("media " + r, Remove + r, EntryKind.File, 0, Label: "MEDIA  " + r, Detail: "DEL removes"));
        rows.Add(new Entry("+ media", AddMedia, EntryKind.Folder, 0, Label: "+ add media folder", Detail: ""));
        foreach (var r in cfg.Roots.Where(r => IsGame(cfg, r)))
            rows.Add(new Entry("games " + r, Remove + r, EntryKind.Exe, 0, Label: "GAMES  " + r, Detail: "DEL removes"));
        rows.Add(new Entry("+ games", AddGames, EntryKind.Folder, 0, Label: "+ add games folder", Detail: ""));
        rows.Add(new Entry("steam", Steam, EntryKind.File, 0,
            Label: (cfg.ShowSteam ? "[x]" : "[ ]") + " show Steam games", Detail: "ENTER toggles"));
        rows.Add(new Entry("startup", Startup, EntryKind.File, 0,
            Label: (cfg.Autostart ? "[x]" : "[ ]") + " start with Windows", Detail: "ENTER toggles"));
        rows.Add(new Entry("potplayer", PotPlayer, EntryKind.File, 0,
            Label: (TunesPotPlayer(cfg) ? "[x]" : "[ ]") + " set up PotPlayer: fullscreen, one window, one file, no start messages",
            Detail: "ENTER toggles"));
        rows.Add(new Entry("done", Done, EntryKind.Folder, 0, Label: "DONE", Detail: ""));
        return rows;
    }

    public static bool TunesPotPlayer(Config cfg) =>
        cfg.PlayerFullscreen || cfg.PotPlayerHideMessages || cfg.PotPlayerSingleInstance || cfg.PotPlayerSingleFile;

    /// <summary>Switches every PotPlayer adjustment on or off together.</summary>
    public static void SetPotPlayer(Config cfg, bool on) =>
        cfg.PlayerFullscreen = cfg.PotPlayerHideMessages = cfg.PotPlayerSingleInstance = cfg.PotPlayerSingleFile = on;

    /// <summary>Adds a folder as a media or games folder; one already listed changes its kind. False when nothing changed.</summary>
    public static bool Add(Config cfg, string path, bool games)
    {
        path = Trim(path);
        bool listed = cfg.Roots.Any(r => Same(r, path));
        if (listed && IsGame(cfg, path) == games) return false;
        if (!listed) cfg.Roots.Add(path);
        cfg.GameRoots.RemoveAll(g => Same(g, path));
        if (games) cfg.GameRoots.Add(path);
        return true;
    }

    public static bool RemoveRoot(Config cfg, string path)
    {
        cfg.GameRoots.RemoveAll(g => Same(g, path));
        return cfg.Roots.RemoveAll(r => Same(r, path)) > 0;
    }
}

public static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "easymedia";

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (!enabled)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return;
            }

            var exe = Environment.ProcessPath;
            // Only a published exe registers itself; dev builds and `dotnet run` do not.
            if (exe is null
                || !Path.GetFileName(exe).Equals("easymedia.exe", StringComparison.OrdinalIgnoreCase)
                || exe.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase))
                return;
            key.SetValue(ValueName, "\"" + exe + "\"");
        }
        catch (Exception ex)
        {
            Log.Write(ex);
        }
    }
}

public static class PotPlayerTweaks
{
    /// <summary>Writes the configured PotPlayer preferences; PotPlayer reads them when it starts.</summary>
    public static void Apply(Config cfg)
    {
        try
        {
            foreach (var product in new[] { "PotPlayerMini64", "PotPlayer64", "PotPlayerMini", "PotPlayer" })
            {
                using var key = Registry.CurrentUser.OpenSubKey($@"Software\DAUM\{product}\Settings", writable: true);
                if (key is null) continue;
                if (cfg.PotPlayerHideMessages) key.SetValue("MessageVisible", 0, RegistryValueKind.DWord);
                if (cfg.PotPlayerSingleInstance) key.SetValue("AllowMultiple", 0, RegistryValueKind.DWord);
                if (cfg.PotPlayerSingleFile) key.SetValue("OpenWithSameName", 0, RegistryValueKind.DWord);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            Log.Write(ex);
        }
    }
}

public static class Log
{
    public static void Write(Exception ex) => Write(ex.ToString());

    public static void Write(string message)
    {
        try
        {
            File.AppendAllText(Path.Combine(Config.Dir, "easymedia.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never take the app down.
        }
    }
}
