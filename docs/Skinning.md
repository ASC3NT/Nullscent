# Mania skin system

This document covers user skin installation, the native Nullscent skin format, osu!mania legacy compatibility, the internal architecture under `Nullscent/SkinSystem/`, known limits, and validation commands.

Nullscent keeps **Native Nullscent** skin semantics separate from **osu! legacy** compatibility. Legacy support targets osu!stable first; the optional Lazer profile is an explicitly experimental interpretation. Status labels below describe implemented consumers in Nullscent, **not** full osu!stable or osu!lazer parity.

---

## 1. Installing and using skins (Users)

- **Built-in skins:** Nullscent ships with two native families (`Bars` and `Circles`) selectable in **Ajustes → Skin**.
- **Using existing osu!stable skins (read-only):** link your osu!stable folder in **Ajustes → Biblioteca**. Nullscent reads skins directly from osu!stable's `Skins` directory without copying or modifying them.
- **Importing `.osk` skins:** drag and drop a `.osk` archive onto the Nullscent window. It is extracted into Nullscent's own user data directory:
  - Production install: `%LocalAppData%\Nullscent.Data\Skins\<skin-name>\`
  - Portable mode: `<portable-folder>\Skins\<skin-name>\`
  - Custom data dir (`--data-dir`): `<data-dir>\Skins\<skin-name>\`
- **Personal or custom skins:** place personal skins in your **user data `Skins` directory** above — never inside the repository's `Nullscent/Skins/` source folder (which is reserved strictly for official built-in families).
- **User preferences and precedence:**
  - `UseSkinReceptorPosition`: uses the skin's hit position when enabled; otherwise uses the user's `ReceptorPosition`.
  - `UseSkinScrollDirection`: follows `UpsideDown` (`0` = downscroll, `1` = upscroll) when enabled; toggling `Down Scroll` explicitly overrides the skin.
  - `SkinNoteHeightScale` and `SkinReceptorHeightScale` adjust sprite height without altering lane widths or hit geometry.
  - `UseSkinHitsounds` and `OverrideMapHitsounds` control hitsound precedence independently of visual assets; skin files are never mutated.
  - **Skin Resolution (`HighResolution` / `LowResolution`)** controls whether `@2x` variants are preferred over `1x` assets without changing logical display size.

---

## 2. Native skin format (`NullscentSkin.json`)

A native skin folder contains `NullscentSkin.json` alongside its PNG assets:

```text
<skin-folder>/
├── NullscentSkin.json
├── bar-note.png
├── bar-key.png
├── bar-key-pressed.png
├── bar-hold-head.png
├── bar-hold-body.png
└── bar-hold-tail.png
```

- `formatVersion` is currently `1`.
- Top-level fields: `id`, `name`, `author`, and `keymodes` (keyed by key count, e.g. `"4"`, `"7"`).
- Each keymode declares `keyCount`, `placement` (`center`, `left`, `right`, or `legacy`), optional hit position, column line settings, shared sprite styles, stage/lighting names, optional `stageStyle` (`sideHeightScale`, `hintHeightScale`, `bottomScale`), optional `flipLightingHorizontallyWhenUpsideDown` (default `false`), optional `stageAssetAnimations`, optional `judgementTiming` / `noteLightingTiming` / `holdLightingTiming`, and a `lanes` array with one entry per column.
- Sprite styles support `asset`, `pressedAsset`, `animate` (default `true`), `laneWidthRatio`, `heightMode` (`TextureAspect`, `ReferenceWidthAspect`, or `LaneWidthFraction`), `heightValue`, signed offsets, `framesPerSecond`, and optional `timing` (`minimumFrameDurationMs`, `targetAnimationDurationMs`).
- `holdAssembly.headConnectionRatio` and `tailConnectionRatio` control how far the LN body overlaps each cap (`0` = cap edge, `0.5` = cap centre).
- Numbered animations use consecutive frames `name-0.png`, `name-1.png`, …; `_blank` indicates intentional transparency. JSON enums are case-insensitive.
- `NativeSkinAdapter` validates all dimensions, ratios, finite coordinates, enums, and lane counts before activation; invalid manifests are rejected without replacing the active skin.

### Built-in families
- **`Bars`** (`Nullscent/Skins/Bars`): full-lane rectangular notes, stretched LN body, rectangular receptors, 4K/7K profiles, and final visual fallback provider.
- **`Circles`** (`Nullscent/Skins/Circles`): centered circular notes/receptors, tiled LN body with center-connected caps, and 4K/7K profiles.

### Creating a personal native skin
1. Create `<UserData>\Skins\<your-skin-id>\NullscentSkin.json` with a unique `id`, metadata, and one profile per keycount.
2. Define lane widths/gaps, sprite styles (`TextureAspect`, `ReferenceWidthAspect`, or `LaneWidthFraction`), and LN body mode (`Stretch`, `TileFromTail`, or `TileFromHead`).
3. Add `1x` (and optional exact-2× `@2x`) images, using `name-0.png`, `name-1.png` for animations.
4. Select the skin in Nullscent and review any catalog diagnostics.

*(Only official built-in families belong under `Nullscent/Skins/` in the source tree and `Nullscent.csproj`.)*

---

## 3. osu!mania legacy compatibility

### Version contract and profiles
- No `skin.ini`: uses latest legacy conventions and conventional asset names (`1K–9K` alternating `mania-note1`/`mania-note2` with `mania-noteS` at centre for odd keycounts).
- Present `skin.ini` without `Version`: treated as legacy v1.0.
- Reserved `User` folder: uses latest rules regardless of `skin.ini` version.
- v2.4+: enables two-sided column edge behavior and post-2.4 HUD scale.
- v2.5+: enables `NoteBodyStyle`, per-column lighting widths, and Stable's directional note/key flip overrides.
- `LegacySkinCompatibilityMode` defaults to **`Stable`** and only affects osu! legacy folders (native manifests keep `NullscentNative` semantics). The **`Lazer`** legacy profile is explicitly experimental.

### Property compatibility matrix

Status legend:
- **SUPPORTED**: reaches an active renderer/layout consumer.
- **ADAPTED**: applied via a documented Nullscent policy where exact osu!stable internals are unverified or differ.
- **IGNORED BY DESIGN**: parsed for diagnostics only; not part of this renderer.
- **UNSUPPORTED**: not implemented; reported in catalog diagnostics.

| Properties | Status | Current behavior |
| --- | --- | --- |
| `Keys`, `ColumnWidth`, `ColumnSpacing`, `ColumnLine`, `ColumnLineWidth` | SUPPORTED | Per-keymode lanes and line geometry; negative `ColumnLineWidth` suppresses borders, positive widths use osu!'s `0.740` transform. |
| `ColumnStart` | ADAPTED | Converts 480-high coordinate by `1.6f` (`StableScale`) to anchor the left edge. |
| `ColumnRight` | ADAPTED | Treated as an inward right-edge constraint in the responsive design canvas; exact Stable parity is uncertain. |
| `HitPosition`, `LightPosition`, `ScorePosition`, `ComboPosition` | SUPPORTED | Converted once at adapter boundary; `LightPosition` applies to `StageLight` only. |
| `WidthForNoteHeightScale` | SUPPORTED | Sets note/head/body/tail height reference; defaults to narrowest lane when absent. |
| `JudgementLine`, `KeysUnderNotes`, `ColumnLighting` | SUPPORTED | Controls judgement line visibility, receptor/note ordering, and column lighting. |
| `mania-hit#` judgement animations | ADAPTED | `StableLegacy`: fixed 60 FPS loop. `LazerLegacy`: fixed 20 FPS (`ManiaLegacySkinTransformer`). Neither uses `AnimationFramerate`. |
| `NoteImage#`, `NoteImage#H/#L/#T`, `KeyImage#`, `KeyImage#D` | SUPPORTED | Per-column assets; missing LN tail may reuse head; missing active-skin assets fall back to built-in `Bars`. |
| `NoteBodyStyle`, `NoteBodyStyle#` | ADAPTED | Applied for v2.5+: `0` stretches, `1` tiles tail→head, `2` tiles head→tail (recognized text aliases normalized with diagnostic). `LazerLegacy` collapses non-stretch styles to tail-side repeat. |
| `NoteFlipWhenUpsideDown[#][H/L/T]`, `KeyFlipWhenUpsideDown[#][D]` | SUPPORTED (Stable v2.5+); ignored (LazerLegacy) | Stable applies v2.5+ flip overrides and disables auto-flip before v2.5. `LazerLegacy` auto-flips by scroll direction and ignores these keys. |
| `UpsideDown` | ADAPTED | Applied only while "Use Skin Scroll Direction" is enabled; explicit user direction wins. |
| `Colour#`, `ColourHold`, `ColourColumnLine` | SUPPORTED | RGB + optional alpha preserved; `ColourHold` tints combo counter while holding. |
| `ColourBreak`, `ColourJudgementLine`, `ColourLight#` | SUPPORTED | RGB accepted (extra alpha ignored with diagnostic). `ColourLight#` tints `StageLight` only; `LightingN`/`LightingL` stay untinted for legacy skins. |
| `StageLeft`, `StageRight`, `StageBottom`, `StageHint`, `StageLight`, `LightFramePerSecond` | SUPPORTED | Normalized stage geometry; `StageLight` uses `LightFramePerSecond` and keeps a fixed draw rectangle while release fade changes alpha (does not reproduce Lazer's vertical squash). |
| `LightingN`, `LightingL`, `LightingNWidth`, `LightingLWidth` | ADAPTED | Additive blending and lane-centred sizing. `StableLegacy` flips horizontally on upscroll; `LazerLegacy` uses `max(1000/60 ms, 170 ms / frameCount)` without horizontal flip. |
| `SpecialStyle` | ADAPTED (Stable); ignored (LazerLegacy) | Maps `S` to configured left/right single-play lane in Stable; double-play split-stage positioning is unsupported and diagnosed. |
| `[General] Name`, `Author`, `Version`, `AnimationFramerate`; `[Fonts] ComboPrefix`, `ComboOverlap` | SUPPORTED | Metadata, general animation rate (`-1` = 1s cycle), and legacy score/combo digits. |
| `BarlineHeight`, `ColourBarline`, `[Colours] Combo1`–`Combo8` | IGNORED BY DESIGN | Parsed for diagnostics; no barline renderer or beatmap combo-colour precedence implemented. |
| `SplitStages`, `StageSeparation`, `SeparateScore`, `WarningArrow`, `ColourKeyWarning`, `ColourHold#` | UNSUPPORTED | Reported in catalog diagnostics; not converted to renderer features. |

### Long Notes, animations, and `@2x` rules
- **Legacy LN masking:** while held, the head freezes at the hit position while body and tail clip on the approach side; body UVs/tile phase remain tied to chart endpoints across SV changes. Body overlaps halfway beneath head and tail caps (adapted from osu! `DrawableHoldNote`, not verified against live osu!stable internals).
- **LN body clock:** `StableLegacy` uses `FreezeAtRelease` (holds frame on release/break); `LazerLegacy` uses `ResetToInitialFrame`.
- **Animation cadence exceptions:** Mania notes/heads/tails and lighting do not inherit `AnimationFramerate`; Nullscent uses 60 FPS for notes/heads/tails/lighting and 30 FPS for LN bodies as explicit approximations in `StableLegacy`.
- **`@2x`, image formats, and GPU limits:** when a `1x` companion exists, `@2x` is accepted when dimensions match the `2×` ratio (mismatched pairs are diagnosed and ignored). Oversized textures exceeding Direct3D 11 per-axis GPU limits (**`HiDef` `16384 px`** / **`Reach` `2048 px`**, evaluated independently on width and height) are downsampled uniformly on CPU before upload without changing `LogicalSize`, preserving sharp LN headers and tall LN bodies. Legacy skins containing TIFF-encoded images saved with a `.png` extension are decoded via a safe TIFF-as-PNG fallback, and missing explicit `NoteImage#` entries fall back cleanly to conventional `mania-note` assets before falling back to built-in `Bars`.

---

## 4. Architecture (`Nullscent/SkinSystem/`)

Native manifests and legacy folders pass through separate decoders into one shared normalized model, layout engine, and playfield renderer:

```mermaid
flowchart LR
    A[Native manifest or legacy folder] --> B[SkinCatalog / SkinSourceDecoder]
    B --> C[NativeSkinAdapter or LegacyManiaSkinAdapter]
    C --> D[ManiaSkinDefinition]
    D --> E[SkinManager resolves assets and keymode]
    E --> F[ResolvedManiaKeymode]
    F --> G[ManiaLayoutEngine]
    G --> H[ManiaPlayfield and drawables]
    H --> I[Viewport]
```

| File (`Nullscent/SkinSystem/`) | Primary types and responsibility |
| --- | --- |
| `SkinConfig.cs` | `SkinConfigParser` — reads `skin.ini` into a legacy-only structure without deciding final geometry. |
| `SkinCatalog.cs` | `SkinCatalog` — validates folders (`Valid`, `Partial`, `Invalid`) and collects structured diagnostics outside draw loops. |
| `NativeSkinAdapter.cs` | `SkinSourceDecoder`, `NativeSkinAdapter` — selects native vs legacy decoder and validates `NullscentSkin.json`. |
| `ManiaSkinModel.cs` | `ManiaSkinDefinition`, `ManiaKeymodeDefinition`, `LegacyManiaSkinAdapter` — normalized skin model and legacy-to-engine conversion (`StableScale = 1.6f` onto a 16:9 `768`-high design canvas). |
| `SkinAssetResolver.cs` / `SkinAssetCascade.cs` | `SkinAssetResolver` — resolves filenames, numbered frames, `@2x`, CPU downscaling, and per-provider texture caching (`selected -> built-in Bars -> emergency fallback`). |
| `ResolvedManiaSkin.cs` | `ResolvedManiaKeymode` — immutable per-keymode snapshot of resolved textures, animations, stage, lighting, and HUD glyphs. |
| `SkinManager.cs` | `SkinManager` — transactional staging, 1K–18K snapshot preparation, atomic activation, rollback on persistence failure, and disposal of replaced resolvers. |
| `ManiaLayoutEngine.cs` | `ManiaLayoutEngine` — maps logical lane/receptor metrics to physical viewports with uniform scaling. |
| `SkinSelectionWorkflow.cs`, `LegacySkinCompatibilityWorkflow.cs`, `HighResolutionSkinWorkflow.cs` | Shared transactional workflows used by `Game1` and DEBUG visual smoke harnesses. |
| `SkinCoreSelfTests.cs` / `SkinVisualSmokeGame.cs` | Headless deterministic suite (`--skin-tests`) and `#if DEBUG` visual regression harness. |

### Playfield layering order
1. Stage background and side pieces (`StageLeft`/`StageRight`), lane backgrounds/lines, and centered hit target (`StageHint`).
2. `StageLight` / column lighting behind notes.
3. Notes and receptors (order controlled by `KeysUnderNotes`).
4. `StageBottom` over the lane pass.
5. Flashlight mask.
6. Legacy judgement and combo display.
7. Foreground hit explosions (`LightingN`) and active LN lighting (`LightingL`).

---

## 5. Known limitations

- Beatmap-bundled skins, barlines, split stages, double-play `SpecialStyle`, other osu! rulesets, and obscure Stable-only historical quirks are not implemented.
- `LazerLegacy` remains experimental: its LN body repeat sizing does not port `LegacyBodyPiece`'s `32800 / sprite.DrawHeight` formula, and `StageLight` does not reproduce Lazer's vertical release squash.
- No osu!stable executable or source checkout was used for live runtime parity checks; Stable-specific behavior is based on official wiki documentation and public issues, so unverified details remain marked as adapted or approximate.
- No skin-name, folder-name, or asset-hash branches exist in the implementation.

---

## 6. Validation commands

### Headless deterministic tests (Debug)
```powershell
dotnet build Nullscent/Nullscent.csproj -c Debug
dotnet run --project Nullscent/Nullscent.csproj -c Debug --no-build -- --skin-tests
```

*(On non-Windows build hosts, add `-p:EnableWindowsTargeting=true` for compilation only; graphical smoke tests require Windows DirectX.)*

### Graphical smoke tests (`#if DEBUG`, Windows only)
- `--skin-visual-smoke <skinPath> <keyCount> <outputPng> [up] [width] [height]`
- `--skin-visual-resize-smoke`
- `--skin-visual-switch-smoke`
- `--skin-visual-cycle-smoke`
- `--skin-visual-profile-smoke` / `--skin-visual-profile-cycle-smoke` (supports `--stage-only`)
- `--skin-visual-timeline-smoke`
- `--skin-visual-hd-cycle-smoke`
- `--mania-ln-diagnostics` (opt-in DEBUG gameplay overlay/log trace for LN geometry)

---

## 7. External references

- [osu! `skin.ini` wiki](https://osu.ppy.sh/wiki/en/Skinning/skin.ini) and [blank template](https://osu.ppy.sh/wiki/en/Skinning/skin.ini/Blank)
- [osu!mania skinning wiki](https://osu.ppy.sh/wiki/en/Skinning/osu!mania) and [Skinning FAQ (`@2x`)](https://osu.ppy.sh/wiki/en/Skinning/FAQ#hd-images)
- osu! issues/PRs: [`NoteBodyStyle` #35502](https://github.com/ppy/osu/issues/35502), [hold masking PR #9909](https://github.com/ppy/osu/pull/9909), [CPU texture downscale PR #22389](https://github.com/ppy/osu/pull/22389)
- osu!lazer reference sources pinned at commit `1f2c791f4e54f91da75ffd712d28b7c07128e973` (verified byte-identical to `ppy/osu` `master` at `fbbb469a0f91864804a1bd2b1f39a03b020a8add`; consulted as behavioral reference only — no framework classes copied):
  - [`LegacyBodyPiece.cs`](https://github.com/ppy/osu/blob/1f2c791f4e54f91da75ffd712d28b7c07128e973/osu.Game.Rulesets.Mania/Skinning/Legacy/LegacyBodyPiece.cs)
  - [`LegacyColumnBackground.cs`](https://github.com/ppy/osu/blob/1f2c791f4e54f91da75ffd712d28b7c07128e973/osu.Game.Rulesets.Mania/Skinning/Legacy/LegacyColumnBackground.cs)
  - [`LegacyHitExplosion.cs`](https://github.com/ppy/osu/blob/1f2c791f4e54f91da75ffd712d28b7c07128e973/osu.Game.Rulesets.Mania/Skinning/Legacy/LegacyHitExplosion.cs)
  - [`LegacyNotePiece.cs`](https://github.com/ppy/osu/blob/1f2c791f4e54f91da75ffd712d28b7c07128e973/osu.Game.Rulesets.Mania/Skinning/Legacy/LegacyNotePiece.cs)
  - [`ManiaLegacySkinTransformer.cs`](https://github.com/ppy/osu/blob/1f2c791f4e54f91da75ffd712d28b7c07128e973/osu.Game.Rulesets.Mania/Skinning/Legacy/ManiaLegacySkinTransformer.cs)
  - [`LegacyManiaSkinDecoder.cs`](https://github.com/ppy/osu/blob/1f2c791f4e54f91da75ffd712d28b7c07128e973/osu.Game/Skinning/LegacyManiaSkinDecoder.cs)
