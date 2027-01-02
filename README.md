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

### Replays, analytics, and practice tools
- **Replay System 2.0 (`.nsr` v2 and `.osr`):** backward-compatible `NSR2` format (with `NSR1` support), read-only import of legacy `.osr` replays via a built-in pure C# LZMA1 decoder, interactive `ReplayTimelineBar` with automatic miss-cluster and large-error markers (`N`/`P`), pause/frame-step (`Space`, `,`/`.`), discrete playback speed steps (`F6`/`F7` from `0.25×` to `2.00×`), and deterministic seek reconstruction (`O(N + C×A)` compact checkpoints + bounded resimulation).
- **Ghost Replay:** precomputed zero-allocation gameplay comparison (`G: Jugar vs Ghost`) showing live `ΔScore`, `ΔAcc`, `ΔCombo`, and column activity without interfering with player inputs, audio, judgements, or local stats.
- **Modular HUD, Key Overlay, and HUD Editor:** extensible widget host with Key Overlay (`Flow`/`Compact` + KPS), dynamic map progress indicator, practice counters (pauses/restarts), live stats HUD, and an interactive visual HUD Editor with keyboard/mouse positioning and shareable HUD presets.
- **Practice Profiles:** separate global hardware/library preferences from reusable practice profiles and per-keycount HUD/gameplay presets.
- **Player Data Foundation & Advanced Player Analytics:** append-only `play_history.jsonl` attempt ledger, compact timing snapshots (`CompactTimingSnapshot` v1), and `PlayerAnalyticsOverlay` with historical trends, per-beatmap/session/column breakdowns, timing histograms, error heatmaps, Tap / LN Head / LN Tail analysis, attempt comparison, Results integration, and CSV/JSON export.
- **Custom playback rates & A–B section loops:** `0.50×` to `2.00×` (in `0.05×` steps) with audio pitch/speed adjustment, dynamic star rating recalculation, and in-game A–B section looping (`F8`/`F9`).

### Library, UI, audio, Discord, and presentation
- **Advanced Library System & Song Select:** incremental binary cache v2, instant read-only listing from osu!stable's `osu!.db` (strict structural and concurrent-modification validation) and `collection.db`, read-only detection of osu!lazer installations (metadata/database import from `client.realm` is currently deferred), asynchronous search/filter engine (`keys`, `od`, `hp`, `bpm`, `sr`/`stars` at active rate, `length`, `objects`, `tag:`), sorting (`F3`), collapsible grouping (`F4`), random chart selection (`F2` / `Shift+F2`), Favorites, and Practice Lists.
- **Adaptive UI, Themes, and Settings:** responsive 4:3 (`800×600`) to ultrawide layouts, native Design System with built-in presets (Nullscent dark, Light, Slate, Custom), live preview/rollback, `theme.json` import/export, icon sidebar, live search in Settings (`Ctrl+O`), cursor size scaling (`0.10×–2.00×`), and direct access to the logs folder.
- **Audio, Hitsounds & SFX:** osu!-compatible hitsound and skin SFX resolution with a built-in procedural `DefaultSoundBank`, chord coalescing, perceptual volume curve, independent hitsound volume control, and a 3-channel interactive quick volume mixer (`MST` / `MUS` / `SFX`).
- **Discord Rich Presence (optional):** native zero-dependency IPC client (`discord-ipc-0..9`) disabled by default, with hot-swappable privacy modes (**Ajustes → Controles**: `Desactivado`, `Básico`, `Detallado`), 11 contextual states, and automatic cleanup on disable or exit. See [docs/DISCORD_RICH_PRESENCE.md](docs/DISCORD_RICH_PRESENCE.md).
- **DXGI presentation & telemetry:** selectable Direct3D 11 presentation backends (**Flip Model**, **Hybrid DXGI**, **Legacy DXGI**) with controlled restart, in-place Exclusive Fullscreen recovery, CLI overrides (`--legacy-dxgi`, `--experimental-exclusive-flip`), startup crash-loop guard, and an expandable `F11` performance overlay (frametime, P50/P95/P99, 1% Low, Update/Draw/Present breakdown, and GC).

---

## Compatibility and current limitations

- **Platform:** Windows x64 only (Direct3D 11 / MonoGame WindowsDX, Win32 Raw Input, BASS).
- **Skins:** built-in `Bars` and `Circles` families plus a partial osu!mania legacy adapter are functional, but legacy compatibility is a documented subset — beatmap skins, barlines, split stages, and some osu!stable quirks are not implemented. See [docs/Skinning.md](docs/Skinning.md).
- **Mods:** some visual/gameplay edge cases in mods (such as Hidden fade and Flashlight behavior) remain under refinement and are not guaranteed to match osu!stable pixel-for-pixel.
- **osu!lazer libraries:** Nullscent detects osu!lazer installations in read-only mode, but direct `client.realm` database reading is not implemented yet.
- **Exclusive Fullscreen:** hot resolution changes in `ExclusiveFullscreen` under Flip Model can trigger MonoGame's internal `ResizeBuffers(2, ...)` conflict and fall back safely to `Sequential` until mode change or restart; Windows Snipping Tool (`Win+Shift+S`) cannot capture an active D3D11 exclusive fullscreen surface (known Windows/DXGI limitation). See [docs/architecture/DXGI_PRESENTATION.md](docs/architecture/DXGI_PRESENTATION.md).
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
- [docs/DISCORD_RICH_PRESENCE.md](docs/DISCORD_RICH_PRESENCE.md) — Optional Discord Rich Presence privacy modes, data boundaries, and IPC architecture.
- [docs/Skinning.md](docs/Skinning.md) — Skin installation, native format, osu!mania legacy compatibility matrix, architecture, and validation commands.
- [docs/architecture/DXGI_PRESENTATION.md](docs/architecture/DXGI_PRESENTATION.md) — Direct3D 11 / DXGI presentation backends, lifecycle, fallback, and known limitations.
- [docs/benchmarks/DXGI.md](docs/benchmarks/DXGI.md) — Recorded PresentMon measurements on Intel Iris Xe and NVIDIA RTX 4060 with methodology and caveats.
- [ThirdPartyNotices.md](ThirdPartyNotices.md) — Third-party attributions, adapted code notices, and dependency licenses.
