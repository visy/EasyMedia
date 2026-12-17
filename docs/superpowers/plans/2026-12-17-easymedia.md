# easymedia Implementation Plan

**Goal:** Hidden background app; `§` slides a retro keyboard-only file launcher down from the top of the screen.

**Architecture:** One .NET 8 WPF exe. Pure logic (`Browser`, `NaturalComparer`, `NameFitter`, `FullscreenGuard`, `SizeText`) has no UI or Win32 dependency and is unit tested; `Native` wraps Win32; `PanelWindow`/`PanelView` render with `OnRender`; `Hotkey` owns the low-level keyboard hook.

**Tech Stack:** C# 12, .NET 8 (`net8.0-windows`), WPF, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-17-easymedia-design.md`

## Global Constraints

- Roots: `E:\media`, `E:\shared`, `E:\games`.
- Hotkey scan code `0x29`; passes through when a modifier is held or a fullscreen non-player app is in front.
- Panel: full primary-monitor width, height ≤ 1/3 of screen, snapped to whole rows.
- Full filename always on one line: no trim, wrap or marquee; over-wide rows scale their font down.
- Keyboard only. Launch via shell default association, working dir = file's folder.
- Autostart via `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `easymedia`.

## Review Focus

1. Root or folder missing/unreadable (drive asleep, access denied) → empty list plus footer message, no crash. (Browser test)
2. `E2` vs `E10` ordering and leading zeros. (NaturalComparer test)
3. Name wider than the row → scale < 1 and size column hidden; never truncated. (NameFitter test)
4. Maximized (not fullscreen) window with auto-hide taskbar must not block the hotkey. (Native, manual)
5. Fullscreen UWP player hosted by `ApplicationFrameHost.exe` must count as a player. (Native, manual)

## Files

- `src/EasyMedia/EasyMedia.csproj`
- `src/EasyMedia/Browser.cs` — `Entry`, `EntryKind`, `Browser`, `NaturalComparer`, `SizeText`
- `src/EasyMedia/NameFitter.cs`
- `src/EasyMedia/FullscreenGuard.cs` — `ForegroundInfo`, `FullscreenGuard.Blocks`
- `src/EasyMedia/Config.cs` — `Config.Load()`, `Autostart.Set(bool)`, `Log.Write`
- `src/EasyMedia/Native.cs` — P/Invoke, `GetForegroundInfo`, `ForceForeground`, `AssociatedExe`
- `src/EasyMedia/Hotkey.cs`
- `src/EasyMedia/PanelWindow.cs` — `PanelWindow`, `PanelView`
- `src/EasyMedia/Program.cs`
- `tests/EasyMedia.Tests/` — `LogicTests.cs`

## Tasks

- [ ] **1. Logic + tests.** `Browser` (root list, drill in, `..`, Up reselects the folder left, folders first, natural sort, hidden/system skipped, prefix jump, error on unreadable folder), `NaturalComparer`, `SizeText.Format`, `NameFitter.Fit(nameWidth, sizeWidth, rowWidth, gap) -> (Scale, ShowSize)`, `FullscreenGuard.Blocks(ForegroundInfo, ISet<string> players)`. Verify: `dotnet test` green.
- [ ] **2. Shell.** `Config`, `Autostart`, `Native`, `Hotkey`, `PanelWindow`, `Program`. Verify: `dotnet build` clean.
- [ ] **3. Publish + smoke.** `dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist`; start `dist\easymedia.exe`, press `§`, confirm panel, Esc closes, Run key present.
