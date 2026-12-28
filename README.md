# Nullscent

Standalone offline practice client for osu!mania, written in C# with MonoGame (WindowsDX / Direct3D 11). It is designed for local chart playback, timing analysis, replays, and practice workflows — without online leaderboards, multiplayer, a beatmap editor, or other osu! game modes.

> **Development status:** Alpha (`0.1.3-alpha` line). The core mania gameplay loop, replay engine, practice tools, and updater are functional, but Nullscent is still under active development and does **not** claim full parity with osu!stable or osu!lazer.

---

## Installation

Pre-built Windows x64 builds are published on [GitHub Releases](https://github.com/ASC3NT/Nullscent/releases):

- **Installer (`Nullscent-win-<channel>-Setup.exe`):** installs binaries under `%LocalAppData%\Nullscent\current` via [Velopack](https://velopack.io/) and keeps persistent user data separated in `%LocalAppData%\Nullscent.Data`. Supports differential updates on the selected channel (`Stable`, `Alpha`, `Tester`) and never checks or downloads updates during gameplay or beatmap preparation.
- **Portable (`Nullscent-<version>-win-x64-portable.zip`):** self-contained archive marked with `portable.txt` (or launched with `--portable`). Keeps settings, scores, replays, cache, and logs inside its own folder and disables automatic updates by design.

See [docs/DISTRIBUTION.md](docs/DISTRIBUTION.md) for full details on channels, storage paths, `--data-dir`, and data migration.

---

## Importing beatmaps and skins

- **Link an existing osu!stable folder (read-only):** configure the osu!stable path in **Ajustes → Biblioteca**. Nullscent reads `osu!.db`, beatmaps, and skins directly from their original folders without copying or modifying osu!stable files.
- **Direct import:** drag and drop `.osz` beatmaps or `.osk` skins onto the game window to import them into Nullscent's own user data directory (`Songs` / `Skins`).

---

## Implemented features

### Gameplay, rulesets, and timing
- **Scrolling mania engine:** tap notes, Long Notes (LNs), inherited Scroll Velocity (SV), BPM changes, upscroll/downscroll, and independent note/receptor height scaling.
- **Classic and Lazer profiles:**
  - **Classic:** osu!stable-oriented ScoreV1 scoring (500,000 base + 500,000 bonus), combined LN head/tail judgement, and LN combo ticks.
  - **Lazer:** normalized scoring and separate LN head/tail judgements.
  - Classic and Lazer local records are stored separately.
- **Input and loop architecture:** `Game1` runs with a variable timestep (`IsFixedTimeStep = false`) and configurable frame pacing (VSync, VSync VRR, refresh-rate multiples, 1000 FPS cap, or uncapped). Keyboard transitions are captured on a dedicated Win32 `WM_INPUT` Raw Input thread (`RawKeyboardInput`) with high-resolution `Stopwatch` timestamps decoupled from the main render/update loop, paired with an interpolated gameplay clock (`GameplayClock`).
- **Mods:** Autoplay (`AT`, executed through the replay player), Easy (`EZ`), No Fail (`NF`), Half Time (`HT`), Hard Rock (`HR`), Double Time (`DT`), Hidden (`HD`), Flashlight (`FL`), Random (`RD`), Mirror (`MR`), and key-count modifiers (`1K`/`4K`/`7K`).
- **Windows key blocker:** optional setting to block Left/Right Windows keys strictly during active gameplay.
- **Offline star ratings:** adapted from osu!lazer's mania difficulty calculator (calculation version `20241007`), supporting custom playback rates (`DT`/`HT`/custom). Native tap/LN charts are rated; converted charts requiring legacy slider/spinner conversion display an unavailable rating rather than an estimate.

### Replays and practice tools
- **Local replays (`.nsr` and `.osr`):** automatic recording, playback, export/import of Nullscent's native `.nsr` format, and import of legacy osu!stable `.osr` replays via a built-in pure C# LZMA decoder.
- **Custom playback rates:** `0.50×` to `2.00×` (in `0.05×` steps) with audio pitch/speed adjustment and dynamic star rating recalculation.
- **A–B section loop practice:** mark start (`F8`) and end (`F9`) timestamps in-game to loop difficult sections with instant restart; practice sessions never overwrite local score records.
- **Precision metrics:** live hit error bar and Results screen with Unstable Rate (UR), Early/Late mean offset, `MA:PA` ratio, hit-error scatter plot with Miss markers, and clickable local score cards in Song Select.

### Library, UI, audio, and presentation
- **Song Select:** incremental scanning with persistent cache, advanced search (`keys`, `od`, `hp`, `bpm`, `sr`/`stars` at active rate, `length`, `objects`, `tag:`), sorting (`F3`), collapsible grouping (`F4`), random chart selection (`F2` / `Shift+F2`), Favorites, and Practice Lists.
- **Themes and Settings:** native Design System with built-in presets (Nullscent dark, Light, Slate, Custom), live preview/rollback, `theme.json` import/export, icon sidebar, and live search in Settings (`Ctrl+O`).
- **Audio:** perceptual volume curve, balanced hitsound headroom, and a 3-channel interactive quick volume mixer (`MST` / `MUS` / `SFX`).
- **DXGI presentation & telemetry:** selectable Direct3D 11 presentation backends (**Flip Model**, **Hybrid DXGI**, **Legacy DXGI**) with controlled restart, CLI overrides (`--legacy-dxgi`, `--experimental-exclusive-flip`), startup crash-loop guard, and an expandable `F11` performance overlay (frametime, P50/P95/P99, 1% Low, Update/Draw/Present breakdown, and GC).

---

## Compatibility and current limitations

- **Platform:** Windows x64 only (Direct3D 11 / MonoGame WindowsDX, Win32 Raw Input, BASS).
- **Skins:** built-in `Bars` and `Circles` families plus a partial osu!mania legacy adapter are functional, but legacy compatibility is a documented subset — beatmap skins, barlines, split stages, and some osu!stable quirks are not implemented. See [docs/Skinning.md](docs/Skinning.md).
- **Mods:** some visual/gameplay edge cases in mods (such as Hidden fade and Flashlight behavior) remain under refinement and are not guaranteed to match osu!stable pixel-for-pixel.
- **Exclusive Fullscreen:** hot resolution changes in `ExclusiveFullscreen` under Flip Model can trigger MonoGame's internal `ResizeBuffers(2, ...)` conflict and fall back safely to `Sequential` until mode change or restart. See [docs/architecture/DXGI_PRESENTATION.md](docs/architecture/DXGI_PRESENTATION.md).
- **Scope:** offline singleplayer only; no online services, score submission, storyboards, or beatmap editor.

---

## Technical requirements

- **Runtime:** Windows 10/11 (x64) with Direct3D 11-capable GPU.
- **Building from source:** [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`8.0.x`) on Windows (Visual Studio 2022+ is optional).

## Building from a clean clone

```powershell
git clone https://github.com/ASC3NT/Nullscent.git
cd Nullscent

# Debug build + deterministic self-tests
dotnet build Nullscent/Nullscent.csproj -c Debug
dotnet run --project Nullscent/Nullscent.csproj -c Debug --no-build -- --skin-tests

# Release build
dotnet build Nullscent/Nullscent.csproj -c Release

# Run the client
dotnet run --project Nullscent/Nullscent.csproj -c Release --no-build
```

*(By default, Debug builds store development data in `%LocalAppData%\Nullscent.Dev` so they do not mix with production data in `%LocalAppData%\Nullscent.Data`. You can also pass `--data-dir <path>` or `--portable`.)*

---

## Documentation

- [CHANGELOG.md](CHANGELOG.md) — Version history and unreleased changes.
- [docs/DISTRIBUTION.md](docs/DISTRIBUTION.md) — Installation, Velopack channels, storage directories, portable/custom modes, and reproducible packaging.
- [docs/Skinning.md](docs/Skinning.md) — Skin installation, native format, osu!mania legacy compatibility matrix, architecture, and validation commands.
- [docs/architecture/DXGI_PRESENTATION.md](docs/architecture/DXGI_PRESENTATION.md) — Direct3D 11 / DXGI presentation backends, lifecycle, fallback, and known limitations.
- [docs/benchmarks/DXGI.md](docs/benchmarks/DXGI.md) — Recorded PresentMon measurements on Intel Iris Xe and NVIDIA RTX 4060 with methodology and caveats.
- [ThirdPartyNotices.md](ThirdPartyNotices.md) — Third-party attributions, adapted code notices, and dependency licenses.
