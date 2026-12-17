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
    public void Name_that_fits_only_without_size_column_shrinks_to_keep_it()
    {
        var (scale, showSize) = NameFitter.Fit(950, 80, 1000, 20);
        Assert.Equal(900.0 / 950, scale, 6);
        Assert.True(showSize);
    }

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

public class MediaTests
{
    [Theory]
    [InlineData(5025.4, "1h 23m 45s")]
    [InlineData(3600, "1h 00m 00s")]
    [InlineData(1425, "23m 45s")]
    [InlineData(45.2, "45s")]
    public void Runtime_formats_hours_minutes_seconds(double seconds, string expected) =>
        Assert.Equal(expected, Runtime.Format(seconds));

    [Fact]
    public void Probe_output_gives_duration_and_subtitle_languages()
    {
        var info = ProbeParser.Parse("""
            {"streams":[{"codec_type":"video"},{"codec_type":"audio","tags":{"language":"jpn"}},
             {"codec_type":"subtitle","tags":{"language":"eng"}},{"codec_type":"subtitle","tags":{"language":"fin"}},
             {"codec_type":"subtitle","tags":{"language":"eng"}},{"codec_type":"subtitle"}],
             "format":{"duration":"5025.024000"}}
            """);
        Assert.Equal(5025.024, info.Seconds, 3);
        Assert.Equal(new[] { "EN", "FI", "SUB" }, info.Subs);
    }

    [Fact]
    public void Garbage_probe_output_is_empty_info()
    {
        var info = ProbeParser.Parse("not json");
        Assert.Equal(0, info.Seconds);
        Assert.Empty(info.Subs);
    }

    [Theory]
    [InlineData(new string[0], "")]
    [InlineData(new[] { "SUB" }, "[SUB]")]
    [InlineData(new[] { "FI", "SUB", "EN", "FI" }, "[EN,FI]")]
    public void Tag_lists_languages_english_first(string[] langs, string expected) =>
        Assert.Equal(expected, SubLang.Tag(langs));

    [Fact]
    public void Sidecar_next_to_video_is_matched_by_name()
    {
        var files = new[] { "It.2017.mkv", "It.2017.en.srt", "It.2017.fin.ass", "It.2017.E10.srt", "It.20170.srt", "other.srt", "It.2017.txt" };
        var langs = Sidecars.Langs("It.2017.mkv", files, Array.Empty<string>(), false);
        Assert.Equal(new[] { "EN", "FI", "SUB" }, langs.OrderBy(l => l));
    }

    [Fact]
    public void Episode_number_prefix_does_not_match_longer_number()
    {
        var langs = Sidecars.Langs("show.E1.mkv", new[] { "show.E10.srt" }, Array.Empty<string>(), false);
        Assert.Empty(langs);
    }

    [Fact]
    public void Unlabelled_sidecar_counts_as_sub()
    {
        var langs = Sidecars.Langs("movie.mp4", new[] { "movie.srt" }, Array.Empty<string>(), false);
        Assert.Equal(new[] { "SUB" }, langs);
    }

    [Fact]
    public void Subs_folder_files_belong_to_the_only_video_and_ignore_two_letter_words()
    {
        var subs = new[] { "2_English.srt", "It_Finnish.srt", "readme.txt" };
        Assert.Equal(new[] { "EN", "FI" }, Sidecars.Langs("It.2017.mkv", Array.Empty<string>(), subs, true).OrderBy(l => l));
        Assert.Empty(Sidecars.Langs("It.2017.mkv", Array.Empty<string>(), subs, false));
    }

    [Fact]
    public void Cache_round_trips_and_key_follows_name_size_and_time()
    {
        string file = Path.Combine(Path.GetTempPath(), "easymedia-cache-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var a = new Entry("Movie.MKV", @"X:\a\Movie.MKV", EntryKind.Video, 100, 5);
            var moved = a with { FullPath = @"Y:\b\Movie.MKV" };
            var changed = a with { Size = 101 };
            Assert.Equal(MediaCache.Key(a), MediaCache.Key(moved));
            Assert.NotEqual(MediaCache.Key(a), MediaCache.Key(changed));

            var cache = new MediaCache(file);
            Assert.False(cache.TryGet(MediaCache.Key(a), out _));
            cache.Set(MediaCache.Key(a), new MediaInfo(61, new() { "EN" }));
            cache.Save();

            var again = new MediaCache(file);
            Assert.True(again.TryGet(MediaCache.Key(moved), out var info));
            Assert.Equal(61, info!.Seconds);
            Assert.Equal(new[] { "EN" }, info.Subs);
        }
        finally
        {
            File.Delete(file);
        }
    }
}

public sealed class BrowserSubtitleTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "easymedia-subs-" + Guid.NewGuid().ToString("N"));

    public BrowserSubtitleTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Subs", "ep.E02"));
        File.WriteAllText(Path.Combine(_dir, "ep.E01.mkv"), "x");
        File.WriteAllText(Path.Combine(_dir, "ep.E01.en.srt"), "x");
        File.WriteAllText(Path.Combine(_dir, "ep.E02.mkv"), "x");
        File.WriteAllText(Path.Combine(_dir, "Subs", "ep.E02", "3_Finnish.srt"), "x");
        File.WriteAllText(Path.Combine(_dir, "ep.E03.mkv"), "x");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Listing_attaches_separate_subtitles_to_each_video()
    {
        var b = new Browser(new[] { _dir });
        b.Activate();
        Entry Get(string n) => b.Entries.Single(e => e.Name == n);
        Assert.Equal(new[] { "EN" }, Get("ep.E01.mkv").Subs);
        Assert.Equal(new[] { "FI" }, Get("ep.E02.mkv").Subs);
        Assert.Empty(Get("ep.E03.mkv").Subs!);
        Assert.NotEqual(0, Get("ep.E01.mkv").MTicks);
        Assert.Null(Get("ep.E01.en.srt").Subs);
    }
}

public class EpisodeParserTests
{
    [Theory]
    [InlineData("The.Show.S01E02.1080p.WEB.x264-GRP.mkv", null, "the show", 1, 2)]
    [InlineData("the show - 1x03.mkv", null, "the show", 1, 3)]
    [InlineData("THE_SHOW_s01.e04_720p.mp4", null, "the show", 1, 4)]
    [InlineData("The Show Season 2 Episode 5.mp4", null, "the show", 2, 5)]
    [InlineData("Oshin 001.mkv", @"E:\media\Oshin", "oshin", 1, 1)]
    [InlineData("OShin 265.mp4", @"E:\media\Oshin", "oshin", 1, 265)]
    [InlineData("[Group] Some Anime - 05 [1080p][ABCD1234].mkv", null, "some anime", 1, 5)]
    [InlineData("S02E07.mkv", @"X:\tv\The Show\Season 2", "the show", 2, 7)]
    [InlineData("Show.E05.mkv", @"X:\tv\Show\Season 3", "show", 3, 5)]
    [InlineData("E05.mkv", @"X:\tv\The.Show.S03.1080p.WEB-GRP", "the show", 3, 5)]
    [InlineData("Movie.Name.2019.1080p.BluRay.mkv", null, "movie name 2019 1080p bluray", 0, 0)]
    [InlineData("Nil By Mouth 1997 Remastered 1080p BluRay HEVC x265 5.1 BONE.mkv", null, "nil by mouth 1997 remastered 1080p bluray hevc x265 5 1 bone", 0, 0)]
    [InlineData("Clip.1920x1080.mkv", null, "clip 1920x1080", 0, 0)]
    public void Recognises_naming_styles(string file, string? dir, string series, int season, int episode) =>
        Assert.Equal(new EpisodeId(series, season, episode), EpisodeParser.Parse(file, dir));
}

public sealed class WatchStateTests : IDisposable
{
    readonly string _file = Path.Combine(Path.GetTempPath(), "easymedia-seen-" + Guid.NewGuid().ToString("N") + ".json");
    public void Dispose() => File.Delete(_file);

    static EpisodeId Ep(int s, int e) => new("show", s, e);

    static List<Entry> Folder() => new()
    {
        new("..", @"X:\Show", EntryKind.Parent, 0),
        new("Show.S01E01.mkv", @"X:\Show\Show.S01E01.mkv", EntryKind.Video, 1),
        new("Show.S01E02.mkv", @"X:\Show\Show.S01E02.mkv", EntryKind.Video, 1),
        new("Show.S01E03.mkv", @"X:\Show\Show.S01E03.mkv", EntryKind.Video, 1),
        new("notes.txt", @"X:\Show\notes.txt", EntryKind.File, 1),
    };

    [Fact]
    public void Launched_episode_is_current_and_earlier_ones_are_before_and_it_persists()
    {
        var w = new WatchState(_file);
        Assert.Equal(SeenStatus.None, w.Status(Ep(1, 1)));
        w.Mark(Ep(2, 3), "show.s02e03.mkv", @"X:\Show");

        var again = new WatchState(_file);
        Assert.Equal(SeenStatus.Before, again.Status(Ep(1, 9)));
        Assert.Equal(SeenStatus.Before, again.Status(Ep(2, 2)));
        Assert.Equal(SeenStatus.Current, again.Status(Ep(2, 3)));
        Assert.Equal(SeenStatus.None, again.Status(Ep(2, 4)));
        Assert.Equal(SeenStatus.None, again.Status(new EpisodeId("other show", 1, 1)));
        Assert.Equal(@"X:\Show", again.Get("show")!.Dir);
    }

    [Fact]
    public void Old_state_file_without_new_fields_still_loads()
    {
        File.WriteAllText(_file, """{"show":{"Season":1,"Episode":2,"File":"a.mkv","At":"2026-12-17T15:10:19Z"}}""");
        var w = new WatchState(_file);
        Assert.Equal(SeenStatus.Current, w.Status(Ep(1, 2)));
        Assert.Null(w.Get("show")!.Dir);
    }

    [Fact]
    public void Episode_is_done_only_after_most_of_it_played()
    {
        var w = new WatchState(_file);
        w.Mark(Ep(1, 2), "a", null);
        Assert.False(w.Progress(Ep(1, 2), 600, 1200));
        Assert.Equal(SeenStatus.Current, w.Status(Ep(1, 2)));
        Assert.Equal(600, w.Get("show")!.Position);
        Assert.True(w.Progress(Ep(1, 2), 1090, 1200));
        Assert.Equal(SeenStatus.Done, w.Status(Ep(1, 2)));
        Assert.False(w.Progress(Ep(1, 2), 30, 1200)); // seeking back does not un-watch it
        Assert.Equal(SeenStatus.Done, w.Status(Ep(1, 2)));
        Assert.False(w.Progress(Ep(1, 3), 1199, 1200)); // reports for another episode are ignored
        Assert.Equal(SeenStatus.None, w.Status(Ep(1, 3)));
    }

    [Fact]
    public void Relaunching_keeps_position_of_unfinished_but_restarts_a_finished_one()
    {
        var w = new WatchState(_file);
        w.Mark(Ep(1, 2), "a", null);
        w.Progress(Ep(1, 2), 500, 1200);
        w.Mark(Ep(1, 2), "a", null);
        Assert.Equal(500, w.Get("show")!.Position);
        w.Progress(Ep(1, 2), 1199, 1200);
        w.Mark(Ep(1, 2), "a", null);
        Assert.Equal(SeenStatus.Current, w.Status(Ep(1, 2)));
        Assert.Equal(0, w.Get("show")!.Position);
    }

    [Fact]
    public void Cursor_goes_to_the_unfinished_episode_or_the_one_after_a_finished_one()
    {
        var w = new WatchState(_file);
        var entries = Folder();
        Assert.Null(w.PreferredIndex(entries));
        w.Mark(Ep(1, 1), "x", null);
        Assert.Equal(1, w.PreferredIndex(entries));
        w.Progress(Ep(1, 1), 99, 100);
        Assert.Equal(2, w.PreferredIndex(entries));
        w.SetDone(Ep(1, 3), "x", null);
        Assert.Equal(3, w.PreferredIndex(entries)); // last video: stay on it
    }

    [Fact]
    public void Space_toggles_watched_along_the_series()
    {
        var w = new WatchState(_file);
        var entries = Folder();
        w.Toggle(entries[2], entries);                       // E02 watched => E01 too
        Assert.Equal(SeenStatus.Before, w.Status(Ep(1, 1)));
        Assert.Equal(SeenStatus.Done, w.Status(Ep(1, 2)));
        w.Toggle(entries[2], entries);                       // E02 unwatched => mark falls back to E01
        Assert.Equal(SeenStatus.Done, w.Status(Ep(1, 1)));
        Assert.Equal(SeenStatus.None, w.Status(Ep(1, 2)));
        w.Toggle(entries[1], entries);                       // E01 unwatched => nothing left
        Assert.Equal(SeenStatus.None, w.Status(Ep(1, 1)));
        Assert.Null(w.Get("show"));
    }

    [Fact]
    public void Version_changes_when_statuses_change()
    {
        var w = new WatchState(_file);
        int v = w.Version;
        w.Mark(Ep(1, 1), "x", null);
        Assert.NotEqual(v, v = w.Version);
        w.Progress(Ep(1, 1), 10, 100);
        Assert.Equal(v, w.Version);
        w.Progress(Ep(1, 1), 95, 100);
        Assert.NotEqual(v, w.Version);
    }
}

public class LibraryTests
{
    static IndexItem It(string path, EntryKind kind) => LibraryIndex.Item(path, kind, 1, 1);

    static readonly IndexItem[] Items =
    {
        It(@"E:\media\Night Train", EntryKind.Folder),
        It(@"E:\media\Night Train\Night.Train.S01E01.1080p.mkv", EntryKind.Video),
        It(@"E:\media\Night Train\Night.Train.S01E02.1080p.mkv", EntryKind.Video),
        It(@"E:\media\Overnight.Express.2019.mkv", EntryKind.Video),
        It(@"E:\games\Train Tycoon\train.exe", EntryKind.Exe),
    };

    [Fact]
    public void Search_needs_every_word_and_ignores_case_and_punctuation()
    {
        var hits = LibraryIndex.Search(Items, "TRAIN night", 10).Select(i => i.Name).ToList();
        Assert.Equal(new[] { "Night.Train.S01E01.1080p.mkv", "Night.Train.S01E02.1080p.mkv", "Night Train" }, hits);
        Assert.Empty(LibraryIndex.Search(Items, "train zebra", 10));
        Assert.Empty(LibraryIndex.Search(Items, "   ", 10));
    }

    [Fact]
    public void Word_start_matches_rank_above_mid_word_matches()
    {
        var hits = LibraryIndex.Search(Items, "night", 10).Select(i => i.Name).ToList();
        Assert.Equal("Night.Train.S01E01.1080p.mkv", hits[0]);
        Assert.Equal("Overnight.Express.2019.mkv", hits[^1]);
        Assert.Single(LibraryIndex.Search(Items, "s01e02", 10));
        Assert.Equal(2, LibraryIndex.Search(Items, "night", 2).Count);
    }

    [Theory]
    [InlineData("Space Game", new[] { "SpaceGame.exe", "unins000.exe", "UnityCrashHandler64.exe" }, "SpaceGame.exe")]
    [InlineData("Whatever", new[] { "play.exe", "vcredist_x64.exe", "dxsetup.exe" }, "play.exe")]
    [InlineData("Doom Clone", new[] { "doomclone.exe", "editor.exe" }, "doomclone.exe")]
    [InlineData("Racer", new[] { "racer.exe", "racer64.exe", "mapper.exe" }, "racer.exe")]
    [InlineData("Racer HD", new[] { "racer.exe", "racer64.exe", "mapper.exe" }, "racer.exe")]
    [InlineData("Racer", new[] { "racer_dx11.exe", "racer_x64.exe", "mapper.exe" }, "racer_x64.exe")]
    [InlineData("Tools", new[] { "alpha.exe", "beta.exe" }, null)]
    [InlineData("Empty", new string[0], null)]
    [InlineData("Only Junk", new[] { "setup.exe", "unins000.exe" }, null)]
    public void Game_folder_picks_the_one_obvious_program(string folder, string[] exes, string? expected) =>
        Assert.Equal(expected, GameFinder.Pick(folder, exes));

    [Fact]
    public void Steam_manifest_gives_id_and_name_and_skips_runtimes()
    {
        const string acf = "\"AppState\"\n{\n\t\"appid\"\t\t\"220\"\n\t\"Universe\"\t\t\"1\"\n\t\"name\"\t\t\"Half-Life 2\"\n}";
        Assert.Equal(("220", "Half-Life 2"), SteamLibrary.ParseManifest(acf));
        Assert.Null(SteamLibrary.ParseManifest(acf.Replace("Half-Life 2", "Steamworks Common Redistributables")));
        Assert.Null(SteamLibrary.ParseManifest("garbage"));
    }

    [Theory]
    [InlineData("hevc", 3840, 2160, "4K HEVC")]
    [InlineData("h264", 1920, 1080, "1080p H264")]
    [InlineData("h264", 1920, 800, "1080p H264")]
    [InlineData("av1", 1280, 720, "720p AV1")]
    [InlineData("mpeg4", 640, 480, "480p MPEG4")]
    [InlineData(null, 0, 0, "")]
    public void Picture_tag(string? codec, int w, int h, string expected) =>
        Assert.Equal(expected, VideoTag.Format(codec, w, h));

    [Fact]
    public void Probe_reads_picture_and_ignores_cover_art()
    {
        var info = ProbeParser.Parse("""
            {"streams":[{"codec_type":"video","codec_name":"mjpeg","width":600,"height":600},
             {"codec_type":"video","codec_name":"hevc","width":1920,"height":1080}],
             "format":{"duration":"10"}}
            """);
        Assert.Equal("1080p HEVC", info.Video);
    }
}

public sealed class ShelfTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "easymedia-shelf-" + Guid.NewGuid().ToString("N"));
    readonly string _s1, _s2;
    readonly WatchState _watch;
    readonly Shelf _shelf;
    readonly Browser _browser;

    public ShelfTests()
    {
        _s1 = Path.Combine(_dir, "Show", "Season 1");
        _s2 = Path.Combine(_dir, "Show", "Season 2");
        Directory.CreateDirectory(_s1);
        Directory.CreateDirectory(_s2);
        foreach (var f in new[] { "Show.S01E01.mkv", "Show.S01E02.mkv", "Other.S01E05.mkv" })
            File.WriteAllText(Path.Combine(_s1, f), "x");
        File.WriteAllText(Path.Combine(_s2, "Show.S02E01.mkv"), "x");

        _watch = new WatchState(Path.Combine(_dir, "seen.json"));
        var index = new LibraryIndex();
        using var built = new ManualResetEventSlim();
        index.Rebuild(new[] { new IndexRoot(_dir, int.MaxValue, true) }, true, built.Set);
        Assert.True(built.Wait(10000));
        _shelf = new Shelf(_watch, index);
        _browser = new Browser(new[] { _dir });
    }

    public void Dispose() => Directory.Delete(_dir, true);

    static EpisodeId Ep(int s, int e) => new("show", s, e);

    [Fact]
    public void Continue_offers_resume_then_next_then_next_season_then_nothing()
    {
        Assert.Empty(_shelf.ContinueRows());

        _watch.Mark(Ep(1, 1), "Show.S01E01.mkv", _s1);
        var row = Assert.Single(_shelf.ContinueRows());
        Assert.Equal("Show.S01E01.mkv", row.Name);
        Assert.Contains("PLAY", row.Label);

        _watch.Progress(Ep(1, 1), 100, 1000);
        Assert.Contains("RESUME", Assert.Single(_shelf.ContinueRows()).Label);

        _watch.Progress(Ep(1, 1), 990, 1000);
        row = Assert.Single(_shelf.ContinueRows());
        Assert.Equal("Show.S01E02.mkv", row.Name);
        Assert.Contains("NEXT", row.Label);

        _watch.SetDone(Ep(1, 2), "Show.S01E02.mkv", _s1);
        Assert.Equal("Show.S02E01.mkv", Assert.Single(_shelf.ContinueRows()).Name);

        _watch.SetDone(Ep(2, 1), "Show.S02E01.mkv", _s2);
        Assert.Empty(_shelf.ContinueRows());
    }

    [Fact]
    public void Folder_progress_counts_watched_videos_below_it()
    {
        Assert.Equal((0, 4), _shelf.Progress(Path.Combine(_dir, "Show")));
        _watch.SetDone(Ep(1, 2), "Show.S01E02.mkv", _s1);
        Assert.Equal((2, 4), _shelf.Progress(Path.Combine(_dir, "Show")));
        Assert.Equal((2, 3), _shelf.Progress(_s1));
        Assert.Equal((0, 1), _shelf.Progress(_s2));
    }

    [Fact]
    public void Browser_shows_extra_root_rows_virtual_folders_and_newest_first()
    {
        _browser.RootExtras = () => (new List<Entry> { new("top.mkv", @"X:\top.mkv", EntryKind.Video, 1) },
                                     new List<Entry> { new("STEAM", ":steam", EntryKind.Folder, 0) });
        _browser.VirtualLister = p => new List<Entry> { new("Game", "steam:1", EntryKind.Steam, 0) };
        _browser.Refresh();
        Assert.Equal(new[] { "top.mkv", Path.GetFileName(_dir), "STEAM" }, _browser.Entries.Select(e => e.Name));

        _browser.MoveTo(2);
        Assert.Null(_browser.Activate());
        Assert.Equal(":steam", _browser.CurrentPath);
        Assert.Equal("STEAM", _browser.Title);
        Assert.Equal(new[] { "..", "Game" }, _browser.Entries.Select(e => e.Name));
        _browser.Up();
        Assert.Null(_browser.CurrentPath);
        Assert.Equal("STEAM", _browser.Selected!.Name);

        File.SetLastWriteTimeUtc(Path.Combine(_s1, "Show.S01E02.mkv"), DateTime.UtcNow.AddDays(1));
        _browser.SortNewest = true;
        _browser.Open(_s1);
        Assert.Equal("Show.S01E02.mkv", _browser.Entries[1].Name);
    }

    [Fact]
    public void Recent_keeps_newest_first_without_duplicates_and_drops_missing_files()
    {
        var store = new RecentStore(Path.Combine(_dir, "recent.json"));
        var a = new Entry("Show.S01E01.mkv", Path.Combine(_s1, "Show.S01E01.mkv"), EntryKind.Video, 1);
        var b = new Entry("Show.S01E02.mkv", Path.Combine(_s1, "Show.S01E02.mkv"), EntryKind.Video, 1);
        store.Add(a);
        store.Add(b);
        store.Add(a);
        store.Add(new Entry("gone.mkv", Path.Combine(_s1, "gone.mkv"), EntryKind.Video, 1));
        store.Add(new Entry("Half-Life 2", "steam:220", EntryKind.Steam, 0, Target: "steam://rungameid/220"));

        var again = new RecentStore(Path.Combine(_dir, "recent.json"));
        Assert.Equal(new[] { "Half-Life 2", "Show.S01E01.mkv", "Show.S01E02.mkv" }, again.Entries().Select(e => e.Name));
        Assert.Equal("steam://rungameid/220", again.Entries()[0].Target);
    }
}

/// <summary>Runs against the real musqld when tools/musql/musqld.exe is present; otherwise does nothing.</summary>
public sealed class MusqlTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "easymedia-musql-" + Guid.NewGuid().ToString("N"));
    readonly Musql? _db;

    public MusqlTests()
    {
        Directory.CreateDirectory(_dir);
        string? exe = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null && exe is null; d = d.Parent)
        {
            string candidate = Path.Combine(d.FullName, "tools", "musql", "musqld.exe");
            if (File.Exists(candidate)) exe = candidate;
        }
        if (exe is not null) _db = Musql.Start(exe, Path.Combine(_dir, "test.musq"));
    }

    public void Dispose()
    {
        _db?.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Index_round_trips_and_searches_in_the_database()
    {
        if (_db is null) return;
        var store = MusqlStore.TryOpen(_db);
        Assert.NotNull(store);

        var items = new[]
        {
            LibraryIndex.Item(@"E:\media\Night Train", EntryKind.Folder, 0, 5),
            LibraryIndex.Item(@"E:\media\Night Train\Night.Train.S01E01.mkv", EntryKind.Video, 123456789012, 638000000000000000),
            LibraryIndex.Item(@"E:\media\Tähti ja meri (2020).mkv", EntryKind.Video, 7, 8),
            LibraryIndex.Item(@"E:\media\100% Wolf.mkv", EntryKind.Video, 7, 8),
            LibraryIndex.Item(@"E:\games\Train Tycoon\train.exe", EntryKind.Exe, 9, 10),
        };
        store!.ApplyItems(items, Array.Empty<string>());
        store.ApplyItems(items, Array.Empty<string>()); // applying again must not duplicate

        var loaded = store.LoadItems().OrderBy(i => i.Path, StringComparer.Ordinal).ToList();
        Assert.Equal(items.OrderBy(i => i.Path, StringComparer.Ordinal), loaded);

        Assert.Equal(3, store.Search(new[] { "train" }, 100).Count);
        Assert.Equal("Night.Train.S01E01.mkv", Assert.Single(store.Search(new[] { "train", "s01e01" }, 100)).Name);
        Assert.Single(store.Search(new[] { "tähti" }, 100));
        Assert.Empty(store.Search(new[] { "%" }, 100));   // wildcard characters are taken literally
        Assert.Empty(store.Search(new[] { "tra_n" }, 100));
        Assert.Equal(2, store.Search(new[] { "train" }, 2).Count);

        // A changed row replaces the old one and a removed path goes away.
        store.ApplyItems(new[] { items[1] with { Hash = "ABC123", Size = 5 } }, new[] { items[4].Path });
        var night = Assert.Single(store.Search(new[] { "s01e01" }, 10));
        Assert.Equal("ABC123", night.Hash);
        Assert.Equal(5, night.Size);
        Assert.Equal(2, store.Search(new[] { "train" }, 100).Count);
        store.ApplyItems(new[] { items[1], items[4] }, Array.Empty<string>());

        var index = new LibraryIndex(store);
        Assert.Equal(5, index.Items.Count);
        Assert.Equal("Night.Train.S01E01.mkv", index.Search("night TRAIN", 10)[0].Name);
        Assert.Single(index.VideosUnder(@"E:\media\Night Train"));
    }

    [Fact]
    public void Media_cache_lives_in_the_database_and_imports_the_old_json_once()
    {
        if (_db is null) return;
        var store = MusqlStore.TryOpen(_db)!;
        string json = Path.Combine(_dir, "cache.json");
        File.WriteAllText(json, """{"v2|old.mkv|1|2":{"Seconds":61.5,"Subs":["EN","FI"],"Video":"1080p HEVC"}}""");

        var cache = new MediaCache(json, store);
        Assert.True(cache.TryGet("v2|old.mkv|1|2", out var old));
        Assert.Equal(new MediaInfo(61.5, new() { "EN", "FI" }, "1080p HEVC").Video, old!.Video);
        Assert.Equal(new[] { "EN", "FI" }, old.Subs);

        cache.Set("v2|new ä.mkv|3|4", new MediaInfo(5025.024, new(), null));
        cache.Save();
        File.Delete(json);

        var again = new MediaCache(json, store);
        Assert.True(again.TryGet("v2|old.mkv|1|2", out _));
        Assert.True(again.TryGet("v2|new ä.mkv|3|4", out var fresh));
        Assert.Equal(5025.024, fresh!.Seconds, 3);
        Assert.Empty(fresh.Subs);
        Assert.Null(fresh.Video);
    }
}

public sealed class FingerprintTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "easymedia-hash-" + Guid.NewGuid().ToString("N"));
    readonly string _video;
    readonly DateTime _stamp = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    public FingerprintTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "games", "Thing"));
        _video = Path.Combine(_dir, "a.mkv");
        Write(_video, 1);
        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(_dir, "games", "Thing", "thing.exe"), "x");
        File.WriteAllText(Path.Combine(_dir, "games", "Thing", "data.pak"), "x");
        File.WriteAllText(Path.Combine(_dir, "games", "Thing", "intro.mkv"), "x");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>300 KB file whose middle differs by seed; size and date are always the same.</summary>
    void Write(string path, byte seed)
    {
        var bytes = new byte[300_000];
        bytes[150_000] = seed;
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, _stamp);
    }

    IndexItem Scan(LibraryIndex index, bool rehash)
    {
        using var done = new ManualResetEventSlim();
        index.Rebuild(new[]
        {
            new IndexRoot(_dir, 1, true),
            new IndexRoot(Path.Combine(_dir, "games"), 3, false),
        }, rehash, done.Set);
        Assert.True(done.Wait(10000));
        return index.Items.Single(i => i.Path == _video);
    }

    [Fact]
    public void Fingerprint_follows_contents_not_name_or_date()
    {
        string a = ContentHash.Of(_video)!;
        string copy = Path.Combine(_dir, "renamed.mkv");
        File.Copy(_video, copy);
        File.SetLastWriteTimeUtc(copy, DateTime.UtcNow);
        Assert.Equal(a, ContentHash.Of(copy));

        Write(_video, 2);
        Assert.NotEqual(a, ContentHash.Of(_video));
        Assert.Null(ContentHash.Of(Path.Combine(_dir, "missing.mkv")));
    }

    [Fact]
    public void Rescan_with_rehash_notices_changed_contents_behind_same_size_and_date()
    {
        var index = new LibraryIndex();
        var first = Scan(index, rehash: true);
        Assert.NotNull(first.Hash);

        Write(_video, 2);
        Thread.Sleep(100); // let the previous scan's thread finish
        Assert.Equal(first.Hash, Scan(index, rehash: false).Hash);    // size and date unchanged: carried over
        Thread.Sleep(100);
        Assert.NotEqual(first.Hash, Scan(index, rehash: true).Hash);  // contents read again
    }

    [Fact]
    public void Media_roots_index_every_file_and_game_roots_only_folders_programs_and_videos()
    {
        var index = new LibraryIndex();
        Scan(index, rehash: true);
        var names = index.Items.Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "Thing", "a.mkv", "games", "intro.mkv", "notes.txt", "thing.exe" }, names);
        Assert.Null(index.Items.Single(i => i.Name == "notes.txt").Hash);
    }

    [Fact]
    public void Cache_misses_when_the_fingerprint_changes_and_survives_a_rename()
    {
        var cache = new MediaCache(Path.Combine(_dir, "cache.json"));
        string hash = "AAA";
        cache.HashOf = _ => hash;
        var e = new Entry("a.mkv", _video, EntryKind.Video, 300_000, _stamp.Ticks);

        Assert.False(cache.TryGet(e, out _));
        cache.Set(e, hash, new MediaInfo(60, new()));
        Assert.True(cache.TryGet(e, out _));
        Assert.True(cache.TryGet(e with { Name = "b.mkv", FullPath = @"X:\b.mkv", MTicks = 1 }, out _)); // same contents elsewhere

        hash = "BBB"; // contents replaced, same name, size and date
        Assert.False(cache.TryGet(e, out _));

        cache.HashOf = _ => null; // not fingerprinted yet: falls back to name, size and date
        Assert.True(cache.TryGet(e, out _));
    }

    [Fact]
    public void Game_folders_list_only_folders_and_programs()
    {
        var b = new Browser(new[] { _dir }) { ProgramsOnly = p => p.Contains("games") };
        b.Open(Path.Combine(_dir, "games", "Thing"));
        Assert.Equal(new[] { "..", "thing.exe" }, b.Entries.Select(e => e.Name));
        b.Open(_dir);
        Assert.Contains("notes.txt", b.Entries.Select(e => e.Name));
    }
}

public class SetupTests
{
    [Fact]
    public void Adding_removing_and_listing_folders()
    {
        var cfg = new Config();
        Assert.Empty(cfg.Roots);
        Assert.True(cfg.ShowSteam);

        Assert.True(Setup.Add(cfg, @"D:\films\", games: false));
        Assert.False(Setup.Add(cfg, @"d:\FILMS", games: false));      // already there
        Assert.True(Setup.Add(cfg, @"D:\games", games: true));
        Assert.True(Setup.Add(cfg, @"X:\", games: false));            // a whole drive keeps its backslash
        Assert.Equal(new[] { @"D:\films", @"D:\games", @"X:\" }, cfg.Roots);
        Assert.Equal(new[] { @"D:\games" }, cfg.GameRoots);

        var labels = Setup.Rows(cfg, "F8").Select(r => r.Label).ToList();
        Assert.Equal(new[]
        {
            "OPEN KEY  F8", @"MEDIA  D:\films", @"MEDIA  X:\", "+ add media folder",
            @"GAMES  D:\games", "+ add games folder", "[x] show Steam games", "[x] start with Windows",
            "[x] set up PotPlayer: fullscreen, one window, one file, no start messages", "DONE",
        }, labels);
        Assert.Equal(Setup.Rows(cfg, "F8").Count, Setup.Rows(cfg, "F8").Select(r => r.Name).Distinct().Count());

        Assert.True(Setup.Add(cfg, @"D:\films", games: true));        // media folder becomes a games folder
        Assert.Equal(2, cfg.GameRoots.Count);
        Assert.Equal(3, cfg.Roots.Count);

        Assert.True(Setup.RemoveRoot(cfg, @"d:\games\"));
        Assert.False(Setup.RemoveRoot(cfg, @"D:\games"));
        Assert.Equal(new[] { @"D:\films", @"X:\" }, cfg.Roots);
        Assert.Equal(new[] { @"D:\films" }, cfg.GameRoots);

        cfg.ShowSteam = false;
        Setup.SetPotPlayer(cfg, false);
        Assert.False(cfg.PlayerFullscreen || cfg.PotPlayerHideMessages || cfg.PotPlayerSingleInstance || cfg.PotPlayerSingleFile);
        Assert.False(Setup.TunesPotPlayer(cfg));
        Setup.SetPotPlayer(cfg, true);
        Assert.True(cfg.PotPlayerSingleFile && Setup.TunesPotPlayer(cfg));
        Assert.Contains("[ ] show Steam games", Setup.Rows(cfg, "F8").Select(r => r.Label));
    }

    [Fact]
    public void Top_returns_to_the_top_list_from_a_folder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "easymedia-top-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "a", "b"));
        try
        {
            var b = new Browser(new[] { dir });
            b.Open(Path.Combine(dir, "a", "b"));
            Assert.NotNull(b.CurrentPath);
            b.Top();
            Assert.Null(b.CurrentPath);
            Assert.Single(b.Entries);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Top_list_follows_changed_roots()
    {
        var b = new Browser(Array.Empty<string>());
        Assert.Empty(b.Entries);
        b.SetRoots(new[] { @"D:\films" });
        b.Refresh();
        Assert.Equal(new[] { "films" }, b.Entries.Select(e => e.Name));
    }
}

public class KeyComboTests
{
    [Fact]
    public void Matches_only_the_exact_key_and_modifiers()
    {
        var plain = new KeyCombo(0x29);
        Assert.True(plain.Matches(0x29, false, 0));
        Assert.False(plain.Matches(0x29, false, KeyCombo.ShiftBit));
        Assert.False(plain.Matches(0x29, true, 0));
        Assert.False(plain.Matches(0x02, false, 0));

        var combo = new KeyCombo(0x32, Ctrl: true, Alt: true);
        Assert.True(combo.Matches(0x32, false, KeyCombo.CtrlBit | KeyCombo.AltBit));
        Assert.False(combo.Matches(0x32, false, KeyCombo.CtrlBit));
        Assert.False(combo.Matches(0x32, false, KeyCombo.CtrlBit | KeyCombo.AltBit | KeyCombo.WinBit));
    }

    [Fact]
    public void Round_trips_through_settings_and_names_itself()
    {
        var cfg = new Config();
        Assert.Equal(new KeyCombo(0x29), cfg.Hotkey);

        cfg.Hotkey = new KeyCombo(0x47, Extended: true, Ctrl: true, Shift: true, Win: true);
        Assert.Equal(0x47, cfg.ScanCode);
        Assert.True(cfg.HotkeyExtended);
        Assert.Equal(KeyCombo.CtrlBit | KeyCombo.ShiftBit | KeyCombo.WinBit, cfg.HotkeyModifiers);
        Assert.Equal(cfg.Hotkey, KeyCombo.From(0x47, true, 13));

        Assert.Equal("Ctrl+Shift+Win+HOME", cfg.Hotkey.Name((_, _) => "HOME"));
        Assert.Equal("Alt+key 0x7F", new KeyCombo(0x7F, Alt: true).Name((_, _) => null));
    }
}

public class RightColumnsTests
{
    [Fact]
    public void Every_cell_starts_or_ends_at_the_same_place_on_every_row()
    {
        string a = RightColumns.Format("[EN,FI]", "1080p HEVC", "12m 22s /", "47m 05s", "1.5G", 10, 9);
        string b = RightColumns.Format("", "4K AV1", "", "1h 58m 17s", "22.4G", 10, 9);
        string c = RightColumns.Format("[EN,FI,SV]", "", "", "", "358M", 10, 9);

        Assert.Equal("[EN,FI]    1080p HEVC 12m 22s /    47m 05s   1.5G", a);
        Assert.Equal("           4K AV1               1h 58m 17s  22.4G", b);
        Assert.Equal(a.Length, b.Length);
        Assert.Equal(a.Length, c.Length);
        Assert.Equal(a.IndexOf("1080p"), b.IndexOf("4K"));          // picture starts together
        Assert.Equal(a.IndexOf("05s") + 3, b.IndexOf("17s") + 3);   // runtime ends together
        Assert.EndsWith("  358M", c);
    }

    [Fact]
    public void Columns_nobody_uses_take_no_room()
    {
        string a = RightColumns.Format("", "720p H264", "", "1h 28m 50s", "1.1G", 0, 0);
        Assert.Equal("720p H264  1h 28m 50s   1.1G", a);
    }
}

public class NameFitterColumnTests
{
    [Fact]
    public void Slightly_long_name_shrinks_to_keep_the_columns()
    {
        var (scale, show) = NameFitter.Fit(nameWidth: 800, sizeWidth: 300, rowWidth: 1000, gap: 20);
        Assert.True(show);
        Assert.Equal(680.0 / 800, scale, 6);
    }

    [Fact]
    public void Very_long_name_takes_the_whole_row_instead()
    {
        var (scale, show) = NameFitter.Fit(nameWidth: 1500, sizeWidth: 300, rowWidth: 1000, gap: 20);
        Assert.False(show);
        Assert.Equal(1000.0 / 1500, scale, 6);

        Assert.Equal((1.0, false), NameFitter.Fit(nameWidth: 1200, sizeWidth: 0, rowWidth: 1200, gap: 20));
    }
}
