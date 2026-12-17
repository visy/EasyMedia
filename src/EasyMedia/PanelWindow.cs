using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace EasyMedia;

public sealed class PanelWindow : Window
{
    const string SearchPath = ":search";

    readonly Config _cfg;
    readonly Browser _browser;
    readonly PanelView _view;
    readonly HashSet<string> _players;
    readonly IntPtr _hwnd;
    readonly TranslateTransform _slide = new();
    readonly MediaCache _cache;
    readonly MediaProber _prober;
    readonly WatchState _watch;
    readonly LibraryIndex _index;
    readonly Musql? _db;
    readonly Shelf _shelf;
    readonly RecentStore _recent;
    readonly DispatcherTimer _playTimer;
    bool _open, _busy;
    DateTime _openedAt;
    string _prefix = "";
    DateTime _prefixAt;

    // Search mode: typing edits the query, the list shows matches from the whole library.
    bool _searching;
    string _query = "";
    string? _beforeSearchPath, _beforeSearchName;

    // Delete waits for a Y.
    Entry? _confirmDelete;

    // Playback being followed in PotPlayer.
    Entry? _playing;
    DateTime _playStart;
    double _lastPos, _lastTotal;

    public PanelWindow(Config cfg, Browser browser)
    {
        _cfg = cfg;
        _browser = browser;

        _players = new HashSet<string>(cfg.PlayerExes, StringComparer.OrdinalIgnoreCase)
        {
            "PotPlayerMini64.exe", "PotPlayer64.exe", "PotPlayerMini.exe", "PotPlayer.exe",
        };
        foreach (var ext in new[] { ".mkv", ".mp4", ".avi" })
            if (Native.AssociatedExe(ext) is { } exe) _players.Add(exe);

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;

        _watch = new WatchState(Path.Combine(Config.Dir, "easymedia-seen.json"));
        _recent = new RecentStore(Path.Combine(Config.Dir, "easymedia-recent.json"));
        _db = Musql.Start(
            Path.IsPathRooted(cfg.Musqld) ? cfg.Musqld : Path.Combine(Config.Dir, cfg.Musqld),
            Path.Combine(Config.Dir, "easymedia.musq"));
        var store = MusqlStore.TryOpen(_db);
        _index = new LibraryIndex(store);
        _shelf = new Shelf(_watch, _index);
        _cache = new MediaCache(Path.Combine(Config.Dir, "easymedia-cache.json"), store);
        _prober = new MediaProber(_cache, MediaProber.Find(cfg.Ffprobe), Repaint);

        browser.Preferred = _watch.PreferredIndex;
        browser.VirtualLister = ListVirtual;
        browser.GameFolder = GameEntry;
        browser.ProgramsOnly = IsGameRoot;
        _cache.HashOf = _index.HashOf;
        browser.RootExtras = () =>
        {
            var bottom = new List<Entry>();
            if (_cfg.ShowSteam) bottom.Add(new("STEAM", ":steam", EntryKind.Folder, 0));
            bottom.Add(new("RECENT", ":recent", EntryKind.Folder, 0));
            return (_shelf.ContinueRows(), bottom);
        };

        // The window itself stays put and is transparent; only its content slides. Moving the
        // content is composited on the render thread, moving the window each frame is not.
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Top = 0;
        Content = new System.Windows.Controls.Border
        {
            Background = PanelView.Brush(cfg.Background),
            RenderTransform = _slide,
            Child = _view = new PanelView(cfg, browser, _cache, _watch, _shelf),
        };
        Place();

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        Deactivated += (_, _) =>
        {
            // Ignore the focus shuffle while the panel is still grabbing the foreground.
            if ((DateTime.UtcNow - _openedAt).TotalMilliseconds > 400) HidePanel();
        };

        _playTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _playTimer.Tick += (_, _) => TrackPlayback();

        RebuildIndex();
        // The root list was built before the hooks above existed.
        RunBusy(_browser.Refresh);
    }

    /// <summary>Saves state and stops the database server; called when the app exits.</summary>
    public void Shutdown()
    {
        _watch.Save();
        _cache.Save();
        _db?.Dispose();
    }

    void Repaint() => Dispatcher.BeginInvoke(() => _view.InvalidateVisual());

    bool IsGameRoot(string path) => _cfg.GameRoots.Any(r =>
        path.Equals(r.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(r.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));

    Entry? GameEntry(string parent, string dir, long changed) =>
        IsGameRoot(parent) && GameFinder.Find(dir) is { } exe
            ? new Entry(Path.GetFileName(dir), dir, EntryKind.Game, 0, changed, Target: exe, Detail: Path.GetFileName(exe))
            : null;

    DateTime _rehashedAt;

    /// <summary>
    /// Scans every configured root into the index. Video contents are fingerprinted again at
    /// startup and every few hours; in between only files whose size or date changed are read.
    /// Afterwards every video not probed yet is queued, so the whole library is cached up front.
    /// </summary>
    void RebuildIndex()
    {
        bool rehash = (DateTime.UtcNow - _rehashedAt).TotalHours > 6;
        if (rehash) _rehashedAt = DateTime.UtcNow;
        var roots = _cfg.Roots.Select(r => IsGameRoot(r.TrimEnd('\\'))
            ? new IndexRoot(r, _cfg.GameIndexDepth <= 0 ? int.MaxValue : _cfg.GameIndexDepth, AllFiles: false)
            : new IndexRoot(r, int.MaxValue, AllFiles: true)).ToList();
        _index.Rebuild(roots, rehash, () =>
        {
            _prober.Backlog(_index.Videos.Select(i => new Entry(i.Name, i.Path, EntryKind.Video, i.Size, i.MTicks)));
            Repaint();
        });
    }

    List<Entry> ListVirtual(string path) => path switch
    {
        ":steam" => SteamLibrary.Games(_cfg.SteamLibraries, _cfg.SteamAutoDetect),
        ":recent" => _recent.Entries(),
        Setup.Path => Setup.Rows(_cfg, _cfg.Hotkey.Name()),
        PickPath => DriveInfo.GetDrives().Where(d => d.IsReady)
            .Select(d => new Entry(d.Name.TrimEnd('\\'), d.Name, EntryKind.Folder, 0, Label: "[" + d.Name + "]")).ToList(),
        SearchPath => SearchResults(),
        _ => new(),
    };

    List<Entry> SearchResults()
    {
        var list = new List<Entry>();
        foreach (var i in _index.Search(_query, 200))
        {
            // Rows look as they do in their folder; the top bar names the highlighted one's folder.
            if (i.Kind == EntryKind.Folder)
                list.Add(GameEntry(Path.GetDirectoryName(i.Path) ?? "", i.Path, i.MTicks)
                    ?? new Entry(i.Name, i.Path, EntryKind.Folder, 0, i.MTicks));
            else
                list.Add(new Entry(i.Name, i.Path, i.Kind, i.Size, i.MTicks));
        }
        return list;
    }

    /// <summary>Called from the keyboard hook. Returns true when the key press was consumed.</summary>
    public bool OnHotkey()
    {
        if (_open)
        {
            Dispatcher.BeginInvoke(HidePanel);
            return true;
        }
        if (FullscreenGuard.Blocks(Native.GetForegroundInfo(_hwnd), _players)) return false;
        Dispatcher.BeginInvoke(ShowPanel);
        return true;
    }

    void Place()
    {
        double rowH = PanelView.RowHeight(_cfg);
        double screenH = SystemParameters.PrimaryScreenHeight;
        int rows = Math.Max(4, (int)(screenH * _cfg.HeightFraction / rowH));
        Left = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = rows * rowH;
    }

    void ShowPanel()
    {
        if (_open) return;
        _open = true;
        _openedAt = DateTime.UtcNow;
        _view.Message = null;
        _confirmDelete = null;
        _prefix = "";
        if (_searching) EndSearch(restore: true);
        if (_picking is not null)
        {
            _picking = null;
            _browser.Open(Setup.Path);
        }
        Place();
        _slide.BeginAnimation(TranslateTransform.YProperty, null);
        _slide.Y = -Height;
        Show();
        Native.ForceForeground(_hwnd);
        Activate();
        Focus();
        Slide(-Height, 0, EasingMode.EaseOut, null);
        if ((DateTime.UtcNow - _index.BuiltAt).TotalMinutes > 10) RebuildIndex();

        RunBusy(() =>
        {
            _browser.Refresh();
            // Sitting on an episode that has since been watched to the end: step to the next one.
            if (_browser.Selected is { Kind: EntryKind.Video } sel
                && _watch.Status(EpisodeParser.Of(sel)) == SeenStatus.Done
                && _watch.PreferredIndex(_browser.Entries) is int next)
                _browser.MoveTo(next);
        });
    }

    void HidePanel()
    {
        if (!_open) return;
        _open = false;
        EndCapture();
        Slide(_slide.Y, -Height, EasingMode.EaseIn, () => { if (!_open) Hide(); });
    }

    void Slide(double from, double to, EasingMode mode, Action? done)
    {
        var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(_cfg.SlideMs))
        {
            EasingFunction = new CubicEase { EasingMode = mode },
        };
        Timeline.SetDesiredFrameRate(anim, 120);
        if (done is not null) anim.Completed += (_, _) => done();
        _slide.BeginAnimation(TranslateTransform.YProperty, anim);
    }

    /// <summary>Runs a folder read off the UI thread; keys are ignored until it finishes.</summary>
    async void RunBusy(Action work)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            await Task.Run(work);
        }
        catch (Exception ex)
        {
            Log.Write(ex);
            _view.Message = ex.Message;
        }
        finally
        {
            _busy = false;
        }
        AfterListing();
    }

    /// <summary>Header, footer and background probing for whatever the list shows now.</summary>
    void AfterListing()
    {
        bool setup = _browser.CurrentPath == Setup.Path;
        string choose = _picking == true ? "CHOOSE GAMES FOLDER" : "CHOOSE MEDIA FOLDER";
        _view.Header = _capturing ? $"PRESS THE KEY OR KEY COMBO THAT SHOULD OPEN EASYMEDIA   (ESC keeps {_cfg.Hotkey.Name()})"
            : _searching ? SearchHeader()
            : _picking is not null ? choose + (_browser.CurrentPath == PickPath ? "" : ": " + _browser.CurrentPath!.TrimEnd('\\') + "\\")
            : setup ? $"SETUP  v{Version} - F1 opens this any time"
            : null;
        _view.Hint = _searching ? "type to search   ENTER open   → go to folder   BKSP erase   ESC back"
            : _picking is not null ? "ENTER open   SPACE choose highlighted folder   BKSP back   ESC cancel"
            : setup ? "ENTER select   DEL remove folder   BKSP back   ESC top"
            : "ENTER open  → folder  BKSP back  / search  SPACE seen  TAB sort  DEL delete  F1 setup  ESC "
              + (_browser.CurrentPath is null ? "close" : "top");

        string? path = _browser.CurrentPath;
        var drives = Browser.IsVirtual(path) || path is null ? _cfg.Roots : new List<string> { path };
        string free = string.Join("  ", drives.Select(FileOps.FreeSpace).Where(f => f.Length > 0).Distinct());
        _view.Status = (_browser.SortNewest ? "NEWEST FIRST  " : "") + free;
        _view.InvalidateVisual();

        // Probe this folder's videos, starting at the selection.
        var entries = _browser.Entries;
        int from = Math.Clamp(_browser.SelectedIndex, 0, Math.Max(0, entries.Count - 1));
        _prober.Request(entries.Skip(from).Concat(entries.Take(from)));
    }

    // ---- search ----

    void BeginSearch()
    {
        _searching = true;
        _query = "";
        _beforeSearchPath = _browser.CurrentPath;
        _beforeSearchName = _browser.Selected?.Name;
        _browser.Open(SearchPath);
        AfterListing();
    }

    void EndSearch(bool restore)
    {
        _searching = false;
        _query = "";
        if (!restore) return;
        string? path = _beforeSearchPath, name = _beforeSearchName;
        RunBusy(() =>
        {
            if (path is null) _browser.Open(SearchPath); // then Up() lands on the root list
            if (path is null) _browser.Up();
            else _browser.Open(path, name);
        });
    }

    /// <summary>The query, then the folder the highlighted match is in.</summary>
    string SearchHeader()
    {
        string head = "SEARCH: " + _query + "_";
        return _browser.Selected is { Kind: not EntryKind.Parent } sel && Path.GetDirectoryName(sel.FullPath) is { } dir
            ? head + "    " + dir.TrimEnd('\\') + "\\"
            : head;
    }

    void Requery()
    {
        _browser.Open(SearchPath);
        _browser.MoveTo(1);
        AfterListing();
    }

    // ---- setup ----

    const string PickPath = ":pick";

    static readonly string Version = typeof(PanelWindow).Assembly.GetName().Version?.ToString(3) ?? "";

    // Choosing a folder to add: false = media, true = games, null = not choosing.
    bool? _picking;

    /// <summary>The keyboard hook; set once it exists.</summary>
    internal Hotkey? Hotkey { get; set; }

    // Waiting for the key combination that should open the panel.
    bool _capturing;

    /// <summary>Opens the panel on the setup screen and asks for the key; used on the first run.</summary>
    public void ShowSetup() => Dispatcher.BeginInvoke(() =>
    {
        _browser.Open(Setup.Path);
        ShowPanel();
        BeginCapture();
    });

    void BeginCapture()
    {
        if (Hotkey is null) return;
        _capturing = true;
        Hotkey.Capture(combo => Dispatcher.BeginInvoke(() =>
        {
            _capturing = false;
            if (combo is not null)
            {
                _cfg.Hotkey = combo;
                _cfg.Save();
                Hotkey.Combo = combo;
            }
            if (_browser.CurrentPath == Setup.Path) _browser.Refresh();
            AfterListing();
        }));
        AfterListing();
    }

    void EndCapture()
    {
        if (!_capturing) return;
        _capturing = false;
        Hotkey?.Capture(null);
    }

    void OpenSetup(string? select = null)
    {
        if (_searching) EndSearch(restore: false);
        _picking = null;
        _browser.Open(Setup.Path, select);
        AfterListing();
    }

    void SetupAction(Entry row)
    {
        switch (row.FullPath)
        {
            case Setup.AddMedia:
            case Setup.AddGames:
                _picking = row.FullPath == Setup.AddGames;
                _browser.Open(PickPath);
                _browser.MoveTo(1);
                AfterListing();
                break;
            case Setup.Key:
                BeginCapture();
                break;
            case Setup.Steam:
                _cfg.ShowSteam = !_cfg.ShowSteam;
                _cfg.Save();
                _browser.Refresh();
                AfterListing();
                break;
            case Setup.Startup:
                _cfg.Autostart = !_cfg.Autostart;
                _cfg.Save();
                Autostart.Set(_cfg.Autostart);
                _browser.Refresh();
                AfterListing();
                break;
            case Setup.PotPlayer:
                Setup.SetPotPlayer(_cfg, !Setup.TunesPotPlayer(_cfg));
                _cfg.Save();
                PotPlayerTweaks.Apply(_cfg);
                _browser.Refresh();
                AfterListing();
                break;
            case Setup.Done:
                RunBusy(_browser.Up);
                break;
        }
    }

    void RemoveRoot(Entry row)
    {
        if (!row.FullPath.StartsWith(Setup.Remove, StringComparison.Ordinal)) return;
        int at = _browser.SelectedIndex;
        if (Setup.RemoveRoot(_cfg, row.FullPath[Setup.Remove.Length..])) FoldersChanged();
        _browser.Refresh();
        _browser.MoveTo(at);
        AfterListing();
    }

    void ChoosePicked()
    {
        if (_picking is not { } games || _browser.CurrentPath == null) return;
        if (_browser.Selected is not { Kind: EntryKind.Folder or EntryKind.Game } folder) return;
        if (Setup.Add(_cfg, folder.FullPath, games)) FoldersChanged();
        OpenSetup((games ? "games " : "media ") + (folder.FullPath.Length > 3 ? folder.FullPath.TrimEnd('\\') : folder.FullPath));
    }

    void PickUp()
    {
        string here = _browser.CurrentPath ?? PickPath;
        if (here == PickPath)
        {
            OpenSetup(_picking == true ? "+ games" : "+ media");
            return;
        }
        string? parent = here.Length <= 3 ? null : Path.GetDirectoryName(here);
        RunBusy(() =>
        {
            if (parent is null) _browser.Open(PickPath, here.TrimEnd('\\'));
            else _browser.Open(parent, Path.GetFileName(here));
        });
    }

    void FoldersChanged()
    {
        _cfg.Save();
        _browser.SetRoots(_cfg.Roots);
        RebuildIndex();
    }

    // ---- launching ----

    void Activate(bool launch)
    {
        var sel = _browser.Selected;
        if (sel is null) return;
        if (sel.FullPath.StartsWith(Setup.Prefix, StringComparison.Ordinal))
        {
            SetupAction(sel);
            return;
        }
        if (_picking is not null)
        {
            launch = false;
            if (sel.Kind is not (EntryKind.Parent or EntryKind.Folder or EntryKind.Game)) return;
        }

        switch (sel.Kind)
        {
            case EntryKind.Parent:
                GoUp();
                return;
            case EntryKind.Folder:
                if (_searching) EndSearch(restore: false);
                RunBusy(() => _browser.Activate());
                return;
            case EntryKind.Game when !launch:
                if (_searching) EndSearch(restore: false);
                RunBusy(() => _browser.Open(sel.FullPath));
                return;
        }
        if (!launch)
        {
            // Right on a file listed away from home (continue rows, recent, search): go to its folder.
            if ((_browser.CurrentPath is null || Browser.IsVirtual(_browser.CurrentPath))
                && Path.IsPathRooted(sel.FullPath) && Path.GetDirectoryName(sel.FullPath) is { } dir)
            {
                if (_searching) EndSearch(restore: false);
                RunBusy(() => _browser.Open(dir, Path.GetFileName(sel.FullPath)));
            }
            return;
        }

        if (Launch(sel)) HidePanel();
    }

    void GoUp()
    {
        if (_searching) EndSearch(restore: true);
        else if (_picking is not null) PickUp();
        else RunBusy(_browser.Up);
    }

    /// <summary>Starts a file, game or Steam link. False (with a footer message) when that fails.</summary>
    bool Launch(Entry e)
    {
        string target = e.Target ?? e.FullPath;
        try
        {
            var psi = new ProcessStartInfo(target) { UseShellExecute = true };
            if (!target.Contains("://")) psi.WorkingDirectory = Path.GetDirectoryName(target) ?? "";
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex)
        {
            _view.Message = "CANNOT OPEN: " + ex.Message;
            _view.InvalidateVisual();
            return false;
        }

        if (e.Kind == EntryKind.Video)
        {
            if (_cfg.PlayerFullscreen) _ = Native.PotPlayerFullscreenAsync();
            _watch.Mark(EpisodeParser.Of(e), e.Name, Path.GetDirectoryName(e.FullPath));
            _playing = e;
            _playStart = DateTime.UtcNow;
            _lastPos = _lastTotal = 0;
            _playTimer.Start();
        }
        _recent.Add(e);
        return true;
    }

    /// <summary>
    /// Once a second while a launched video is open in PotPlayer: record how far it has played,
    /// and when it reaches the end start the next episode.
    /// </summary>
    void TrackPlayback()
    {
        var e = _playing;
        if (e is null) { _playTimer.Stop(); return; }

        bool starting = (DateTime.UtcNow - _playStart).TotalSeconds < 15;
        IntPtr player = Native.FindPotPlayer();
        if (player == IntPtr.Zero || !Native.WindowTitle(player).StartsWith(e.Name, StringComparison.OrdinalIgnoreCase))
        {
            // Not open yet, closed, or playing something else by now.
            if (!starting) StopTracking();
            return;
        }

        int? total = Native.PotQuery(player, Native.PotTotalMs);
        int? pos = Native.PotQuery(player, Native.PotPositionMs);
        int? status = Native.PotQuery(player, Native.PotStatus);
        if (total is null or <= 0 || pos is null) return;

        double t = total.Value / 1000.0, p = pos.Value / 1000.0;
        var id = EpisodeParser.Of(e);
        // The end: it was within the last seconds and then stopped, or wrapped round (repeat mode).
        bool ended = _lastTotal > 0 && _lastPos >= _lastTotal - 4 && (status != Native.PotPlaying || p < _lastPos - 10);
        if (!ended)
        {
            if (_watch.Progress(id, p, t)) _view.InvalidateVisual();
            _lastPos = p;
            _lastTotal = t;
            return;
        }

        _watch.Progress(id, t, t);
        string? next = _cfg.AutoNext && id.Episode > 0 && _watch.Get(id.Series) is { } mark ? _shelf.NextFor(id.Series, mark) : null;
        StopTracking();
        if (next is not null && new FileInfo(next) is { Exists: true } f)
            Launch(new Entry(f.Name, f.FullName, EntryKind.Video, f.Length, f.LastWriteTimeUtc.Ticks));
    }

    void StopTracking()
    {
        _playTimer.Stop();
        _playing = null;
        _watch.Save();
        _view.InvalidateVisual();
    }

    // ---- delete ----

    static bool Deletable(Entry e, string? listedIn) =>
        listedIn is not null && e.Kind is not (EntryKind.Parent or EntryKind.Steam) && !Browser.IsVirtual(e.FullPath);

    void AskDelete()
    {
        var sel = _browser.Selected;
        if (sel is null || !Deletable(sel, _browser.CurrentPath)) return;
        _confirmDelete = sel;
        _view.Message = $"MOVE TO RECYCLE BIN: {sel.Name} ?   Y = yes, any other key = no";
        _view.InvalidateVisual();
    }

    void Delete(Entry e)
    {
        int at = _browser.SelectedIndex;
        RunBusy(() =>
        {
            FileOps.Recycle(e.FullPath);
            _browser.Refresh();
            _browser.MoveTo(at);
        });
    }

    // ---- keys ----

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (_confirmDelete is { } doomed)
        {
            _confirmDelete = null;
            _view.Message = null;
            if (key == Key.Y) Delete(doomed);
            else _view.InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (key == Key.Escape)
        {
            if (_searching) EndSearch(restore: true);
            else if (_picking is not null) OpenSetup(_picking == true ? "+ games" : "+ media");
            else if (_browser.CurrentPath is not null) RunBusy(_browser.Top); // Esc closes only from the top list
            else HidePanel();
            e.Handled = true;
            return;
        }
        if (key == Key.Q && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Application.Current.Shutdown();
            e.Handled = true;
            return;
        }
        if (_busy || _capturing) { e.Handled = true; return; }

        int page = _view.VisibleRows;
        bool handled = true;
        switch (key)
        {
            case Key.Up: _browser.Move(-1); break;
            case Key.Down: _browser.Move(1); break;
            case Key.PageUp: _browser.Move(-page); break;
            case Key.PageDown: _browser.Move(page); break;
            case Key.Home: _browser.MoveTo(0); break;
            case Key.End: _browser.MoveTo(int.MaxValue); break;
            case Key.Enter: Activate(launch: true); break;
            case Key.Right: Activate(launch: false); break;
            case Key.F1: OpenSetup(); break;
            case Key.Delete when _picking is not null: break;
            case Key.Delete when _browser.CurrentPath == Setup.Path:
                if (_browser.Selected is { } row) RemoveRoot(row);
                break;
            case Key.Space when _picking is not null: ChoosePicked(); break;
            case Key.Delete: AskDelete(); break;
            case Key.Back when _searching:
                if (_query.Length == 0) EndSearch(restore: true);
                else { _query = _query[..^1]; Requery(); }
                break;
            case Key.Back:
            case Key.Left: GoUp(); break;
            case Key.Tab when !_searching:
                _browser.SortNewest = !_browser.SortNewest;
                RunBusy(_browser.Refresh);
                break;
            case Key.Space when !_searching:
                if (_browser.Selected is { Kind: EntryKind.Video } video)
                    _watch.Toggle(video, _browser.Entries);
                break;
            default: handled = false; break;
        }
        if (!handled) return;

        _prefix = "";
        if (_searching) _view.Header = SearchHeader();
        if (_view.Message is not null && key is not (Key.Enter or Key.Delete)) _view.Message = null;
        e.Handled = true;
        _view.InvalidateVisual();
    }

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        base.OnPreviewTextInput(e);
        if (_busy || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        e.Handled = true;

        if (_searching)
        {
            _query += e.Text;
            Requery();
            return;
        }
        if (e.Text == "/" && _picking is null)
        {
            BeginSearch();
            return;
        }

        var now = DateTime.UtcNow;
        if ((now - _prefixAt).TotalSeconds > 1) _prefix = "";
        _prefixAt = now;
        _prefix += e.Text;
        if (!_browser.JumpTo(_prefix))
        {
            _prefix = e.Text;
            _browser.JumpTo(_prefix);
        }
        _view.InvalidateVisual();
    }
}

/// <summary>Draws the header bar, the list and the footer bar.</summary>
internal sealed class PanelView : FrameworkElement
{
    readonly Config _cfg;
    readonly Browser _browser;
    readonly Typeface _typeface;
    readonly Brush _barBack, _barText, _selBack, _selText, _folder, _video, _exe, _file, _error;
    int _top;
    IReadOnlyList<Entry>? _shown;

    readonly MediaCache _cache;
    readonly WatchState _watch;
    readonly Shelf _shelf;
    readonly Brush _seen;

    public PanelView(Config cfg, Browser browser, MediaCache cache, WatchState watch, Shelf shelf)
    {
        _cache = cache;
        _watch = watch;
        _shelf = shelf;
        _seen = Brush(cfg.SeenColor);
        _cfg = cfg;
        _browser = browser;
        _typeface = new Typeface(new FontFamily(cfg.Font), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        _barBack = Brush(cfg.BarBackground);
        _barText = Brush(cfg.BarText);
        _selBack = Brush(cfg.SelectionBackground);
        _selText = Brush(cfg.SelectionText);
        _folder = Brush(cfg.FolderColor);
        _video = Brush(cfg.VideoColor);
        _exe = Brush(cfg.ExeColor);
        _file = Brush(cfg.FileColor);
        _error = Brush(cfg.ErrorColor);
        SnapsToDevicePixels = true;
    }

    public string? Message { get; set; }

    /// <summary>Replaces the path in the top bar (search prompt).</summary>
    public string? Header { get; set; }

    /// <summary>Key help on the left of the bottom bar.</summary>
    public string Hint { get; set; } = "";

    /// <summary>Sort mode and free disk space on the right of the bottom bar.</summary>
    public string Status { get; set; } = "";
    public int VisibleRows { get; private set; } = 1;

    public static double RowHeight(Config cfg) => Math.Ceiling(cfg.FontSize * 1.35);

    public static Brush Brush(string hex)
    {
        Brush b;
        try { b = (Brush)new BrushConverter().ConvertFromString(hex)!; }
        catch { b = Brushes.Magenta; }
        if (b.CanFreeze) b.Freeze();
        return b;
    }

    FormattedText Text(string s, Brush brush, double size) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _typeface, size, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>
    /// BBS-style logo on a black box. Every character gets one fixed cell; block characters are
    /// painted as cells filling the full bar height (font glyphs for them are a different height
    /// than the letters), plain letters are white, everything else (Greek, digits, symbols) yellow. Returns the box width.
    /// </summary>
    double DrawLogo(DrawingContext dc, double rowH)
    {
        string s = _cfg.Logo;
        double cell = Math.Ceiling(Text("M", Brushes.White, _cfg.FontSize).WidthIncludingTrailingWhitespace);
        double width = cell * s.Length;
        dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, rowH));
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            double x = i * cell;
            switch (c)
            {
                case '\u2591': dc.DrawRectangle(Shade1, null, new Rect(x, 0, cell, rowH)); break;
                case '\u2592': dc.DrawRectangle(Shade2, null, new Rect(x, 0, cell, rowH)); break;
                case '\u2593': dc.DrawRectangle(Shade3, null, new Rect(x, 0, cell, rowH)); break;
                case '\u2588': dc.DrawRectangle(LogoBlock, null, new Rect(x, 0, cell, rowH)); break;
                case '\u258C': dc.DrawRectangle(LogoBlock, null, new Rect(x, 0, cell / 2, rowH)); break;
                case '\u2590': dc.DrawRectangle(LogoBlock, null, new Rect(x + cell / 2, 0, cell / 2, rowH)); break;
                case ' ': break;
                default:
                    var ft = Text(c.ToString(), char.IsAsciiLetter(c) ? Brushes.White : LogoLeet, _cfg.FontSize);
                    dc.DrawText(ft, new Point(x + (cell - ft.WidthIncludingTrailingWhitespace) / 2, (rowH - ft.Height) / 2));
                    break;
            }
        }
        return width;
    }

    static readonly Brush LogoBlock = Brush("#55FFFF"), LogoLeet = Brush("#FFFF55");
    static readonly Brush Shade1 = Dither(1), Shade2 = Dither(2), Shade3 = Dither(3);

    /// <summary>Tiled 2x2 dither with the given number of lit pixels, like the DOS shade characters.</summary>
    static Brush Dither(int lit)
    {
        (int X, int Y)[] order = { (0, 0), (1, 1), (1, 0), (0, 1) };
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Black, null, new RectangleGeometry(new Rect(0, 0, 2, 2))));
        for (int i = 0; i < lit; i++)
            group.Children.Add(new GeometryDrawing(LogoBlock, null, new RectangleGeometry(new Rect(order[i].X, order[i].Y, 1, 1))));
        RenderOptions.SetEdgeMode(group, EdgeMode.Aliased);
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 4, 4),
            ViewportUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Right-hand column. Videos: subtitle languages, picture, runtime (or position / runtime for
    /// the one being watched) and size. Folders: watched / total. Games: the program they start.
    /// </summary>
    string RightColumn(Entry e, SeenStatus seen, int subsWidth, int positionWidth)
    {
        if (e.Detail is not null) return e.Detail;
        if (e.Kind == EntryKind.Folder)
        {
            if (Browser.IsVirtual(e.FullPath)) return "";
            var (done, total) = _shelf.Progress(e.FullPath);
            return done > 0 ? $"{done}/{total}" : "";
        }
        if (e.Kind is EntryKind.Parent or EntryKind.Game or EntryKind.Steam) return "";

        string size = SizeText.Format(e.Size);
        if (e.Kind != EntryKind.Video) return size.PadLeft(RightColumns.SizeWidth);

        _cache.TryGet(e, out var info);
        string runtime = info is { Seconds: > 0 } ? Runtime.Format(info.Seconds) : "";
        string position = Position(e, seen);
        if (position.Length > 0 && runtime.Length == 0
            && _watch.Get(EpisodeParser.Of(e).Series) is { Duration: > 0 } mark)
            runtime = Runtime.Format(mark.Duration);

        return RightColumns.Format(SubsTag(e, info), info?.Video ?? "", position, runtime, size, subsWidth, positionWidth);
    }

    static string SubsTag(Entry e, MediaInfo? info)
    {
        IEnumerable<string> langs = e.Subs ?? (IEnumerable<string>)Array.Empty<string>();
        if (info is not null) langs = langs.Concat(info.Subs);
        return SubLang.Tag(langs);
    }

    /// <summary>"12m 22s /" for the episode being watched, otherwise empty.</summary>
    string Position(Entry e, SeenStatus seen) =>
        seen == SeenStatus.Current && _watch.Get(EpisodeParser.Of(e).Series) is { Position: > 30 } mark
            ? Runtime.Format(mark.Position) + " /"
            : "";

    /// <summary>
    /// Widths of the two columns that are not always present, taken over the whole list so that
    /// every row puts subtitles, picture, runtime and size at the same place.
    /// </summary>
    (int Subs, int Position) ColumnWidths(IReadOnlyList<Entry> entries)
    {
        int subs = 0, position = 0;
        foreach (var e in entries)
        {
            if (e.Kind != EntryKind.Video || e.Detail is not null) continue;
            _cache.TryGet(e, out var info);
            subs = Math.Max(subs, SubsTag(e, info).Length);
            position = Math.Max(position, Position(e, _watch.Status(EpisodeParser.Of(e))).Length);
        }
        return (subs, position);
    }

    /// <summary>Draws the whole string on one line, scaling the font down if it is wider than the space.</summary>
    void DrawFitted(DrawingContext dc, string s, Brush brush, double x, double y, double avail, double rowH, double scale = 1)
    {
        var ft = Text(s, brush, _cfg.FontSize * scale);
        if (ft.WidthIncludingTrailingWhitespace > avail && avail > 0)
            ft = Text(s, brush, _cfg.FontSize * scale * avail / ft.WidthIncludingTrailingWhitespace * 0.995);
        dc.DrawText(ft, new Point(x, y + (rowH - ft.Height) / 2));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        double rowH = RowHeight(_cfg);
        double pad = _cfg.FontSize * 0.6;
        double avail = w - 2 * pad;
        double gap = _cfg.FontSize;
        double rowX = pad + _cfg.FontSize * 0.85; // list rows leave a one-character gutter for the seen mark
        double rowAvail = w - rowX - pad;

        var entries = _browser.Entries;
        int sel = Math.Clamp(_browser.SelectedIndex, 0, Math.Max(0, entries.Count - 1));
        int rows = Math.Max(1, (int)Math.Round(h / rowH) - 2);
        VisibleRows = rows;
        if (!ReferenceEquals(entries, _shown)) { _shown = entries; _top = 0; } // a new list starts at its top
        if (sel < _top) _top = sel;
        if (sel >= _top + rows) _top = sel - rows + 1;
        _top = Math.Clamp(_top, 0, Math.Max(0, entries.Count - rows));

        // Header: path on the left, position on the right.
        dc.DrawRectangle(_barBack, null, new Rect(0, 0, w, rowH));
        var counter = Text(entries.Count == 0 ? "0/0" : $"{sel + 1}/{entries.Count}", _barText, _cfg.FontSize);
        dc.DrawText(counter, new Point(w - pad - counter.Width, (rowH - counter.Height) / 2));
        double x = pad;
        if (_cfg.Logo.Length > 0)
        {
            double lw = DrawLogo(dc, rowH);
            x = lw + pad;
        }
        if (Header is not null || _browser.CurrentPath is not null)
            DrawFitted(dc, Header ?? _browser.Title, _barText, x, 0, w - pad - counter.Width - gap - x, rowH);

        // Rows.
        var (subsWidth, positionWidth) = ColumnWidths(entries);
        for (int i = 0; i < rows && _top + i < entries.Count; i++)
        {
            var e = entries[_top + i];
            bool selected = _top + i == sel;
            double y = (i + 1) * rowH;
            if (selected) dc.DrawRectangle(_selBack, null, new Rect(0, y, w, rowH));

            var seen = e.Kind == EntryKind.Video ? _watch.Status(EpisodeParser.Of(e)) : SeenStatus.None;

            Brush brush = selected ? _selText : e.Kind switch
            {
                EntryKind.Parent or EntryKind.Folder => _folder,
                EntryKind.Video => WatchState.Watched(seen) ? _seen : _video,
                EntryKind.Exe or EntryKind.Game or EntryKind.Steam => _exe,
                _ => _file,
            };

            string name = e.Label ?? (e.Kind is EntryKind.Folder or EntryKind.Game ? "[" + e.Name + "]" : e.Name);
            string right = RightColumn(e, seen, subsWidth, positionWidth).TrimStart(); // right-aligned, so the columns stay put
            var sizeText = right.Length > 0 ? Text(right, brush, _cfg.FontSize) : null;

            double nameW = Text(name, brush, _cfg.FontSize).WidthIncludingTrailingWhitespace;
            var (scale, showSize) = NameFitter.Fit(nameW, sizeText?.Width ?? 0, rowAvail, gap);

            // Gutter mark: arrow on the episode being watched, tick on the watched ones.
            if (seen != SeenStatus.None)
            {
                var mark = Text(seen == SeenStatus.Current ? "\u25BA" : "\u221A",
                    selected ? _selText : seen == SeenStatus.Before ? _seen : _folder, _cfg.FontSize);
                dc.DrawText(mark, new Point(pad, y + (rowH - mark.Height) / 2));
            }
            DrawFitted(dc, name, brush, rowX, y, rowAvail, rowH, scale);
            if (showSize && sizeText is not null)
                dc.DrawText(sizeText, new Point(w - pad - sizeText.Width, y + (rowH - sizeText.Height) / 2));
        }

        // Footer: error or key hints.
        double fy = h - rowH;
        dc.DrawRectangle(_barBack, null, new Rect(0, fy, w, rowH));
        string? problem = Message ?? _browser.Error;
        if (problem is not null)
            DrawFitted(dc, problem.ReplaceLineEndings(" "), _error, pad, fy, avail, rowH);
        else
        {
            var status = Text(Status, _barText, _cfg.FontSize);
            dc.DrawText(status, new Point(w - pad - status.Width, fy + (rowH - status.Height) / 2));
            DrawFitted(dc, Hint, _barText, pad, fy, avail - status.Width - gap, rowH);
        }
    }
}
