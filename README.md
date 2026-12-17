# EasyMedia

Quake-style drop-down file launcher for Windows. Press the open key
(by default the key left of `1` - any key or key combo can be chosen) and a retro,
keyboard-only file browser slides down from the top of the screen.
Enter on a video or game exe launches it with its Windows default association and
closes the panel.

[![EasyMedia demo](docs/demo.gif)](docs/demo.mp4)

Full-quality video: [docs/demo.mp4](docs/demo.mp4)

- Hotkey is ignored while a fullscreen app or game is in front, except the video player.
- Full filenames always on one line; over-long rows shrink their font to fit.
- Hidden background process, starts at logon, no tray icon.
- Videos show subtitle languages (embedded and separate files), resolution/codec and
  runtime, read with `ffprobe` and cached per file contents.
- Remembers the last episode per series (scene names, `1x02`, `S01E02`, plain numbers),
  playback position and finished state (PotPlayer); resume and next-episode rows on top.
- Game folders start their main exe directly; Steam libraries are listed under `STEAM`.
- `/` searches the whole library; `RECENT` lists what was launched last.
- PotPlayer starts fullscreen, single instance, single file, without the start OSD.

## Install

Download a zip from [Releases](https://github.com/visy/EasyMedia/releases), unpack it anywhere
and run `easymedia.exe`. The first start opens the setup screen.

- `easymedia-…-win-x64.zip` needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).
- `easymedia-…-win-x64-standalone.zip` needs nothing installed.

Windows 10 or 11, 64-bit. Optional, found automatically when present:

- `ffprobe` (part of FFmpeg) on `PATH` or next to the exe: runtime, picture and subtitle
  columns. Without it those columns stay empty.
- [PotPlayer](https://potplayer.daum.net/) as the video player: playback position, resume,
  watched-to-the-end detection, next episode, fullscreen start. Other players just get the
  file opened.
- `musqld.exe` (included in the zips): search index and probe cache in a database.

## Keys

| Key | Action |
|-----|--------|
| open key | close |
| Esc | back to the top list; on the top list: close |
| F1 | setup: open key, media folders, games folders, Steam on/off |
| Up / Down, PgUp / PgDn, Home / End | move |
| Enter | open folder or launch file |
| Right | open folder; on a continue, recent or search row: go to the file's folder |
| Backspace / Left | parent folder |
| letters / digits | jump to item by prefix |
| `/` | search everything |
| Space | toggle seen |
| Tab | sort by name / newest |
| Del, then Y | move to recycle bin |
| Ctrl+Q | quit |

## Setup

The first start opens the setup screen and asks for the key or key combo that opens the
panel (Esc keeps the default). There you add media folders and games folders by browsing
to them (Space chooses the highlighted folder), remove them with Del, and switch the
Steam list, starting with Windows and the PotPlayer adjustments on or off. F1 opens the
same screen any time. Everything is stored in
`easymedia.json`.

## Index and cache

All roots in `easymedia.json` are scanned in the background at startup and whenever the
panel opens; game roots (`GameRoots`) keep only folders, programs and videos. Every video
gets a content fingerprint (length plus samples from start, middle and end) and is probed
up front. A file whose contents change gets a new fingerprint and is probed again;
fingerprints are re-read at startup and every few hours.

With [musql](https://github.com/samyfodil/musql)'s `musqld.exe` next to `easymedia.exe`
the index and probe cache live in `easymedia.musq` (served on a random loopback port with
a one-off token, Hrana/Turso protocol) and searches run in the database. Without it the
app keeps the index in memory and the cache in `easymedia-cache.json`.

## Build

Requires the .NET 8 SDK.

```
dotnet test tests/EasyMedia.Tests
dotnet publish src/EasyMedia -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
dist\easymedia.exe
```

`build-release.ps1` runs the tests and builds both release zips into `release\`, fetching the
pinned musqld release. Pushing a `v*` tag makes GitHub Actions publish them as a release.

Settings (folders, key, font, colours, height, player list) live in `easymedia.json` next
to the exe, created on first run. `easymedia.exe --uninstall` removes the autostart entry.

## License

[WTFPL](LICENSE). The release zips include `musqld.exe` from
[musql](https://github.com/samyfodil/musql), Apache-2.0, licence in `musqld-LICENSE.txt`.
