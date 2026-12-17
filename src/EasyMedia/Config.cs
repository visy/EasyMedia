using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace EasyMedia;

public sealed class Config
{
    public List<string> Roots { get; set; } = new() { @"E:\media", @"E:\shared", @"E:\games" };

    /// <summary>Fullscreen apps that do not block the hotkey. The default handler for video files is added automatically.</summary>
    public List<string> PlayerExes { get; set; } = new() { "wmplayer.exe", "Microsoft.Media.Player.exe", "Video.UI.exe" };

    public bool Autostart { get; set; } = true;
    public int ScanCode { get; set; } = 0x29;
    public string Font { get; set; } = "Consolas";
    public double FontSize { get; set; } = 28;
    public double HeightFraction { get; set; } = 1.0 / 3;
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
    public string ErrorColor { get; set; } = "#A80000";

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

        var cfg = new Config();
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(cfg, Options)); }
        catch (Exception ex) { Log.Write(ex); }
        return cfg;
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
