# EasyMedia

Quake-style drop-down file launcher for Windows. Press `§` (the key left of `1`)
and a retro, keyboard-only file browser slides down from the top of the screen.
Enter on a video or game exe launches it with its Windows default association and
closes the panel.

- Hotkey is ignored while a fullscreen app or game is in front, except the video player.
- Full filenames always on one line; over-long rows shrink their font to fit.
- Hidden background process, starts at logon, no tray icon.

## Keys

| Key | Action |
|-----|--------|
| `§` / Esc | close |
| Up / Down, PgUp / PgDn, Home / End | move |
| Enter | open folder or launch file |
| Right | open folder |
| Backspace / Left | parent folder |
| letters / digits | jump to item by prefix |
| Ctrl+Q | quit |

## Build

Requires the .NET 8 SDK.

```
dotnet test tests/EasyMedia.Tests
dotnet publish src/EasyMedia -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
dist\easymedia.exe
```

Settings (roots, font, colours, height, player list) live in `easymedia.json` next
to the exe, created on first run. `easymedia.exe --uninstall` removes the autostart entry.
