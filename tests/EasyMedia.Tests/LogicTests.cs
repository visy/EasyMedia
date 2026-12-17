using EasyMedia;
using Xunit;

public sealed class BrowserTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "easymedia-tests-" + Guid.NewGuid().ToString("N"));
    readonly string _media, _games;

    public BrowserTests()
    {
        _media = Path.Combine(_dir, "media");
        _games = Path.Combine(_dir, "games");
        Directory.CreateDirectory(Path.Combine(_media, "shows"));
        Directory.CreateDirectory(Path.Combine(_media, "Anime"));
        Directory.CreateDirectory(_games);
        File.WriteAllText(Path.Combine(_media, "show.E10.mkv"), "x");
        File.WriteAllText(Path.Combine(_media, "show.E2.mkv"), "x");
        File.WriteAllText(Path.Combine(_media, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(_media, "hidden.mkv"), "x");
        File.SetAttributes(Path.Combine(_media, "hidden.mkv"), FileAttributes.Hidden);
        File.WriteAllText(Path.Combine(_games, "game.exe"), "x");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    Browser New() => new(new[] { _media, _games + "\\" });

    [Fact]
    public void Starts_at_root_list_with_configured_folders()
    {
        var b = New();
        Assert.Null(b.CurrentPath);
        Assert.Equal(new[] { "media", "games" }, b.Entries.Select(e => e.Name));
        Assert.All(b.Entries, e => Assert.Equal(EntryKind.Folder, e.Kind));
        Assert.Equal(0, b.SelectedIndex);
    }

    [Fact]
    public void Folder_lists_parent_then_folders_then_files_naturally_sorted_without_hidden()
    {
        var b = New();
        Assert.Null(b.Activate());
        Assert.Equal(_media, b.CurrentPath);
        Assert.Equal(new[] { "..", "Anime", "shows", "notes.txt", "show.E2.mkv", "show.E10.mkv" },
            b.Entries.Select(e => e.Name));
        Assert.Equal(1, b.SelectedIndex); // first real item, not ".."
        Assert.Equal(EntryKind.Video, b.Entries[4].Kind);
        Assert.Equal(EntryKind.File, b.Entries[3].Kind);
    }

    [Fact]
    public void Activate_on_file_returns_its_path_and_does_not_navigate()
    {
        var b = New();
        b.Move(1);
        b.Activate();
        b.JumpTo("game");
        Assert.Equal(Path.Combine(_games, "game.exe"), b.Activate());
        Assert.Equal(EntryKind.Exe, b.Selected!.Kind);
        Assert.Equal(_games, b.CurrentPath);
    }

    [Fact]
    public void Up_reselects_the_folder_that_was_left_and_stops_at_root()
    {
        var b = New();
        b.Activate();          // media
        b.JumpTo("shows");
        b.Activate();          // media\shows
        Assert.Equal(Path.Combine(_media, "shows"), b.CurrentPath);
        b.Up();
        Assert.Equal(_media, b.CurrentPath);
        Assert.Equal("shows", b.Selected!.Name);
        b.Up();
        Assert.Null(b.CurrentPath);
        Assert.Equal("media", b.Selected!.Name);
        b.Up();
        Assert.Null(b.CurrentPath);
    }

    [Fact]
    public void Parent_entry_goes_up()
    {
        var b = New();
        b.Activate();
        b.MoveTo(0);
        Assert.Null(b.Activate());
        Assert.Null(b.CurrentPath);
    }

    [Fact]
    public void Move_clamps_and_jump_is_case_insensitive()
    {
        var b = New();
        b.Activate();
        b.Move(-100);
        Assert.Equal(0, b.SelectedIndex);
        b.Move(100);
        Assert.Equal(b.Entries.Count - 1, b.SelectedIndex);
        Assert.True(b.JumpTo("SHOW."));
        Assert.Equal("show.E2.mkv", b.Selected!.Name);
        Assert.False(b.JumpTo("zzz"));
        Assert.Equal("show.E2.mkv", b.Selected!.Name);
    }

    [Fact]
    public void Refresh_keeps_selection_by_name()
    {
        var b = New();
        b.Activate();
        b.JumpTo("show.E10");
        File.WriteAllText(Path.Combine(_media, "aaa.mkv"), "x");
        b.Refresh();
        Assert.Equal("show.E10.mkv", b.Selected!.Name);
    }

    [Fact]
    public void Missing_root_shows_error_and_only_parent()
    {
        var b = new Browser(new[] { Path.Combine(_dir, "nope") });
        b.Activate();
        Assert.NotNull(b.Error);
        Assert.Equal(new[] { ".." }, b.Entries.Select(e => e.Name));
        b.Up();
        Assert.Null(b.CurrentPath);
        Assert.Null(b.Error);
    }
}

public class NaturalComparerTests
{
    [Theory]
    [InlineData("E2", "E10", -1)]
    [InlineData("E10", "E2", 1)]
    [InlineData("s01e02", "S01E02", 0)]
    [InlineData("a", "ab", -1)]
    [InlineData("file007", "file7a", -1)]
    [InlineData("file10", "file9", 1)]
    [InlineData("abc", "abd", -1)]
    public void Orders_digit_runs_numerically(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(NaturalComparer.Instance.Compare(a, b)));
}

public class SizeTextTests
{
    [Theory]
    [InlineData(0, "0B")]
    [InlineData(1023, "1023B")]
    [InlineData(1024, "1.0K")]
    [InlineData(1536, "1.5K")]
    [InlineData(734003200, "700M")]
    [InlineData(4509715660, "4.2G")]
    public void Formats(long bytes, string expected) => Assert.Equal(expected, SizeText.Format(bytes));
}

public class NameFitterTests
{
    [Fact]
    public void Short_name_keeps_full_size_and_size_column() =>
        Assert.Equal((1.0, true), NameFitter.Fit(300, 80, 1000, 20));

    [Fact]
    public void Name_that_fits_only_without_size_column_hides_it() =>
        Assert.Equal((1.0, false), NameFitter.Fit(950, 80, 1000, 20));

    [Fact]
    public void Name_wider_than_row_is_scaled_to_fit_never_cut()
    {
        var (scale, showSize) = NameFitter.Fit(2000, 80, 1000, 20);
        Assert.Equal(0.5, scale, 6);
        Assert.False(showSize);
    }

    [Fact]
    public void Folder_row_without_size_fits_at_full_scale() =>
        Assert.Equal((1.0, false), NameFitter.Fit(300, 0, 1000, 20));
}

public class FullscreenGuardTests
{
    static readonly HashSet<string> Players = new(StringComparer.OrdinalIgnoreCase) { "wmplayer.exe" };

    static ForegroundInfo Fg(bool own = false, bool shell = false, bool covers = false, bool d3d = false, string? exe = "game.exe")
        => new(own, shell, covers, d3d, exe);

    [Fact] public void Windowed_app_does_not_block() => Assert.False(FullscreenGuard.Blocks(Fg(), Players));
    [Fact] public void Fullscreen_game_blocks() => Assert.True(FullscreenGuard.Blocks(Fg(covers: true), Players));
    [Fact] public void D3d_exclusive_blocks() => Assert.True(FullscreenGuard.Blocks(Fg(d3d: true), Players));
    [Fact] public void Fullscreen_player_does_not_block() =>
        Assert.False(FullscreenGuard.Blocks(Fg(covers: true, d3d: true, exe: "WMPlayer.exe"), Players));
    [Fact] public void Desktop_does_not_block() => Assert.False(FullscreenGuard.Blocks(Fg(shell: true, covers: true, exe: "explorer.exe"), Players));
    [Fact] public void Own_panel_does_not_block() => Assert.False(FullscreenGuard.Blocks(Fg(own: true, covers: true), Players));
    [Fact] public void Unknown_process_fullscreen_blocks() => Assert.True(FullscreenGuard.Blocks(Fg(covers: true, exe: null), Players));
}
