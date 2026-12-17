# easymedia — Quake-style drop-down file launcher (design)

Date: 2026-12-17

## Intent

A personal Windows tool for getting to games, media and downloads fast. Press `§`
(the key left of `1` on a Finnish keyboard), a panel slides down from the top of the
screen, browse with the keyboard, press Enter on a video or game exe, it launches and
the panel goes away.

## Goals

- `§` toggles a panel that slides in from the top edge.
- Top level shows exactly three roots: `E:\media`, `E:\shared`, `E:\games`. Below
  them, their real subfolders and files.
- Activating a file opens it with its Windows default association (videos go to the
  default Windows video player; exes run). Launching closes the panel.
- The hotkey does nothing while a fullscreen app or game is in the foreground —
  except when that fullscreen app is the video player, so the next episode can be
  picked over a playing video.
- Retro file-browser look: large text, long filenames handled well.
- Keyboard only.

## Non-goals

- Mouse support, search across folders, thumbnails, metadata, file operations
  (copy/delete/rename), tray icon, installer, multi-monitor choice, settings UI.

## Anti-goals

- Stealing `§` or popping up over a game.
- Noticeable idle CPU/RAM use, or lag between keypress and panel.

## Approaches

- **A. C# / .NET 8 WPF single background exe (chosen).** SDK already installed;
  low-level keyboard hook, smooth animation, full control over the look.
- B. AutoHotkey script. Trivial hotkey, but weak GUI for large text, long names and
  animation; not installed.
- C. Tauri/Electron. Easy styling, heavy for an always-running tool, and still needs
  native code for the hook and the fullscreen check.

The user talked in outcomes; A is the builder's call.

## Decided by the user

- Hotkey `§`; slide from top; three roots; launch closes panel.
- Videos use the default Windows video player (no hardcoded player).
- Fullscreen blocks the hotkey, video player exempt.
- Retro look, large text, long filenames handled well.
- Keyboard only.

## Builder's calls (correct any of these)

**Layout.** Single list, drill in (not answered by the user; picked because it gives
long names the full width).

```
 E:\MEDIA\SHOWS\
 ..
 [BREAKING.BAD]
 [THE.WIRE]
>The.Long.Show.Name.S02E05.Some.Long.Episode.Title.1080p.BluRay.x265-GROUP.mkv <
 another.movie.2019.mp4                    1.8G
```

- Header line: current path. Root view lists `[MEDIA]`, `[SHARED]`, `[GAMES]`.
- Folders first, then files, natural sort (`E2` before `E10`). Hidden/system items
  skipped. All file types listed; size column right-aligned.
- Long names (user's decision): the full filename is always shown, on one line. No
  trimming, no wrapping, no marquee. If a name is wider than the row at the normal
  font size, that row's text is scaled down just enough to fit. The size column is
  hidden on a row where it would take room the name needs.
- Look: dark blue background, bold monospace (Consolas) around 28 px. Selection is
  shown with colour (user's decision): a full-width cyan bar with black text on the
  selected row. Items are colour-coded by kind: folders yellow, videos green,
  executables magenta, everything else light grey. Colours and font size in config.

**Panel.** Borderless, topmost, edge-to-edge full width of the primary monitor (no
side margins), at most 1/3 of its height (user's decision), ~150 ms slide. The list
scrolls within that height. Takes keyboard focus on open; closes if it loses focus.
Reopens where it was left (same folder, same selection) so "next episode" is one
Down + Enter.

**Keys.**

| Key | Action |
|-----|--------|
| `§` / Esc | close |
| Up / Down, PgUp / PgDn, Home / End | move |
| Enter | open folder or launch file |
| Right | open folder only (never launches) |
| Backspace / Left | parent folder (stops at root list) |
| letters / digits | jump to next item starting with typed prefix |
| Ctrl+Q | quit the app |

**Hotkey.** `WH_KEYBOARD_LL` hook matching scan code `0x29` (physical key left of
`1`), so it is layout-independent. When the panel may open or is open, the key is
swallowed; when blocked by a fullscreen app it passes through untouched.

**Fullscreen check** (run at keypress): blocked when
`SHQueryUserNotificationState` reports D3D fullscreen / presentation mode, or the
foreground window's rect covers its whole monitor and it is not the desktop/shell
(`Progman`, `WorkerW`) or our own window. Exempt when the foreground process is a
video player: the exe Windows resolves for `.mkv`/`.mp4` (`AssocQueryString`) plus a
config list defaulting to `wmplayer.exe`, `Microsoft.Media.Player.exe`,
`Video.UI.exe`. For UWP players hosted in `ApplicationFrameHost`, resolve the real
child-window process before comparing.

**Launching.** `ShellExecute` "open" with the working directory set to the file's
folder (games need that). Failure shows a one-line error in the panel footer and
keeps the panel open.

**Running** (user's decision: behaves like a service — started automatically, always
available). A real Windows service runs in session 0 and can neither show a window
nor see the keyboard, so this is a hidden per-user background process instead:
single instance (mutex), no window, no tray icon, registers itself under
`HKCU\...\Run` on every start (config `autostart`, `--uninstall` removes it),
unhandled UI exceptions are logged to `easymedia.log` and the process keeps running.
Not elevated.

**Config.** `easymedia.json` next to the exe: roots, exempt player exes, font size,
colours, panel height. Created with defaults on first run.

**Folder reads** happen off the UI thread; an unreadable or missing folder shows as
empty with a footer message.

## Structure

- `Hotkey` — hook, scan-code match, swallow/pass decision.
- `FullscreenGuard` — foreground inspection, player exemption. Pure decision logic
  separated from Win32 calls so it can be unit tested.
- `Browser` — navigation state, listing, sort, type-to-jump. No UI dependencies;
  unit tested.
- `NameFitter` — per-row font scale so a name of N characters fits the row width,
  and whether the size column fits; unit tested.
- `PanelWindow` — WPF view, animation, key handling.
- `Launcher`, `Config`.

## Left to the builder

Exact colours and spacing, animation easing, test framework (xUnit
suggested), publish settings (self-contained single file suggested).

## Known limits

- With an elevated window in the foreground the hook receives nothing; `§` simply
  does not work there.
- A borderless-windowed game counts as fullscreen (intended).
