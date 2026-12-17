using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace EasyMedia;

public sealed class PanelWindow : Window
{
    readonly Config _cfg;
    readonly Browser _browser;
    readonly PanelView _view;
    readonly HashSet<string> _players;
    readonly IntPtr _hwnd;
    readonly TranslateTransform _slide = new();
    bool _open, _busy;
    DateTime _openedAt;
    string _prefix = "";
    DateTime _prefixAt;

    public PanelWindow(Config cfg, Browser browser)
    {
        _cfg = cfg;
        _browser = browser;

        _players = new HashSet<string>(cfg.PlayerExes, StringComparer.OrdinalIgnoreCase);
        foreach (var ext in new[] { ".mkv", ".mp4", ".avi" })
            if (Native.AssociatedExe(ext) is { } exe) _players.Add(exe);

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        // The window itself stays put and is transparent; only its content slides. Moving the
        // content is composited on the render thread, moving the window each frame is not.
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Top = 0;
        Content = new System.Windows.Controls.Border
        {
            Background = PanelView.Brush(cfg.Background),
            RenderTransform = _slide,
            Child = _view = new PanelView(cfg, browser),
        };
        Place();

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        Deactivated += (_, _) =>
        {
            // Ignore the focus shuffle while the panel is still grabbing the foreground.
            if ((DateTime.UtcNow - _openedAt).TotalMilliseconds > 400) HidePanel();
        };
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
        _prefix = "";
        Place();
        _slide.BeginAnimation(TranslateTransform.YProperty, null);
        _slide.Y = -Height;
        Show();
        Native.ForceForeground(_hwnd);
        Activate();
        Focus();
        Slide(-Height, 0, EasingMode.EaseOut, null);
        RunBusy(_browser.Refresh);
    }

    void HidePanel()
    {
        if (!_open) return;
        _open = false;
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
        _view.InvalidateVisual();
    }

    void Activate(bool launch)
    {
        var sel = _browser.Selected;
        if (sel is null) return;
        if (sel.Kind is EntryKind.Parent or EntryKind.Folder)
        {
            RunBusy(() => _browser.Activate());
            return;
        }
        if (!launch) return;

        try
        {
            Process.Start(new ProcessStartInfo(sel.FullPath)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(sel.FullPath) ?? "",
            })?.Dispose();
            HidePanel();
        }
        catch (Exception ex)
        {
            _view.Message = "CANNOT OPEN: " + ex.Message;
            _view.InvalidateVisual();
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape) { HidePanel(); e.Handled = true; return; }
        if (key == Key.Q && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Application.Current.Shutdown();
            e.Handled = true;
            return;
        }
        if (_busy) { e.Handled = true; return; }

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
            case Key.Back:
            case Key.Left: RunBusy(_browser.Up); break;
            default: handled = false; break;
        }
        if (!handled) return;

        _prefix = "";
        if (_view.Message is not null && key is not Key.Enter) _view.Message = null;
        e.Handled = true;
        _view.InvalidateVisual();
    }

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        base.OnPreviewTextInput(e);
        if (_busy || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;

        var now = DateTime.UtcNow;
        if ((now - _prefixAt).TotalSeconds > 1) _prefix = "";
        _prefixAt = now;
        _prefix += e.Text;
        if (!_browser.JumpTo(_prefix))
        {
            _prefix = e.Text;
            _browser.JumpTo(_prefix);
        }
        e.Handled = true;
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

    public PanelView(Config cfg, Browser browser)
    {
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

        var entries = _browser.Entries;
        int sel = Math.Clamp(_browser.SelectedIndex, 0, Math.Max(0, entries.Count - 1));
        int rows = Math.Max(1, (int)Math.Round(h / rowH) - 2);
        VisibleRows = rows;
        if (sel < _top) _top = sel;
        if (sel >= _top + rows) _top = sel - rows + 1;
        _top = Math.Clamp(_top, 0, Math.Max(0, entries.Count - rows));

        // Header: path on the left, position on the right.
        dc.DrawRectangle(_barBack, null, new Rect(0, 0, w, rowH));
        var counter = Text(entries.Count == 0 ? "0/0" : $"{sel + 1}/{entries.Count}", _barText, _cfg.FontSize);
        dc.DrawText(counter, new Point(w - pad - counter.Width, (rowH - counter.Height) / 2));
        DrawFitted(dc, _browser.Title, _barText, pad, 0, avail - counter.Width - gap, rowH);

        // Rows.
        for (int i = 0; i < rows && _top + i < entries.Count; i++)
        {
            var e = entries[_top + i];
            bool selected = _top + i == sel;
            double y = (i + 1) * rowH;
            if (selected) dc.DrawRectangle(_selBack, null, new Rect(0, y, w, rowH));

            Brush brush = selected ? _selText : e.Kind switch
            {
                EntryKind.Parent or EntryKind.Folder => _folder,
                EntryKind.Video => _video,
                EntryKind.Exe => _exe,
                _ => _file,
            };

            string name = e.Kind == EntryKind.Folder ? "[" + e.Name + "]" : e.Name;
            bool hasSize = e.Kind is not (EntryKind.Parent or EntryKind.Folder);
            var sizeText = hasSize ? Text(SizeText.Format(e.Size), brush, _cfg.FontSize) : null;

            double nameW = Text(name, brush, _cfg.FontSize).WidthIncludingTrailingWhitespace;
            var (scale, showSize) = NameFitter.Fit(nameW, sizeText?.Width ?? 0, avail, gap);

            DrawFitted(dc, name, brush, pad, y, avail, rowH, scale);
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
            DrawFitted(dc, "ENTER open   BKSP back   A-Z jump   ESC close", _barText, pad, fy, avail, rowH);
    }
}
