namespace EasyMedia;

/// <summary>What is known about the foreground window at the moment the hotkey is pressed.</summary>
public sealed record ForegroundInfo(bool IsOwn, bool IsShell, bool CoversMonitor, bool D3DFullscreen, string? ExeName);

public static class FullscreenGuard
{
    /// <summary>True when the hotkey must be ignored: a fullscreen app that is not a video player is in front.</summary>
    public static bool Blocks(ForegroundInfo fg, ISet<string> playerExes)
    {
        if (fg.IsOwn) return false;
        if (fg.ExeName is not null && playerExes.Contains(fg.ExeName)) return false;
        if (fg.IsShell) return false;
        return fg.CoversMonitor || fg.D3DFullscreen;
    }
}
