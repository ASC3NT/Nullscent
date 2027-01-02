# Nullscent — Especificación de Compatibilidad de osu!mania

Versión de especificación: **1.2** (`UnifiedScoreCacheDocument.CurrentAlgorithmVersion = 6`).

Este documento define formalmente los perfiles de compatibilidad soportados por Nullscent, sus fuentes verificables, las diferencias documentadas y las limitaciones conocidas.

## 1. Perfiles de compatibilidad

La resolución de perfil se realiza una sola vez al iniciar una sesión o reconstrucción mediante `ManiaCompatibilityResolver` (`Nullscent/Rulesets/Mania/Compatibility/ManiaCompatibilityProfile.cs`), separando cliente de origen, sistema de scoring, semántica de juicio, política de combo/LN y mods.

| Perfil | Descripción | Estado general | Tipo de evidencia |
|---|---|---|---|
| `OsuStableScoreV1` | Reglas clásicas de `osu!stable` ScoreV1 (juicio combinado de LN, overhold capeado a `200`, ventanas con redondeo entero y auto-miss en `OkWindow`). | **Compatible dentro de límites documentados** | Verificación externa parcial (corpus de 656 replays reales + `osu-wiki` + `osu-stable-issues#1219`) |
| `OsuStableScoreV2` | `osu!stable` con mod ScoreV2 (juicio separado de cabeza/cola LN, ventana de cola `1.5×`, ventana MAX dependiente de OD). | **Compatibilidad parcial** | Documentación oficial (`osu-wiki`) + consistencia interna |
| `OsuLazerNative` | Reglas nativas de `osu!lazer` (juicios separados de LN, ventanas `1.5×` en cola, precisión `305/300`, overhold emite `Miss`). | **Parcialmente compatible** *(ventanas y juicios verificados vs `ppy/osu`; fórmula de scoring estandarizado actualmente simplificada/lineal)* | Código fuente oficial `ppy/osu` (MIT) + consistencia interna |
| `OsuLazerClassic` | Mod `CL` en `osu!lazer` (ventanas legacy de `ManiaModClassic` pero con colas separadas y scoring moderno). | **Parcialmente compatible** | Código fuente oficial `ppy/osu` (`ManiaModClassic.cs`) |
| `NullscentNative` | Gameplay y replays nativos `NSR1`/`NSR2` de Nullscent. | **Verificado** | Pruebas diferenciales y property-based internas |
| `Indeterminate` | Replays externos sin metadatos suficientes para identificar el perfil. | **Indeterminado** (nunca se oculta como fiel) | Política de seguridad |

## 2. Matriz de comportamientos y fuentes

| Comportamiento | Perfil | Fuente verificable | Implementación | Prueba | Estado |
|---|---|---|---|---|---|
| Ventanas Tap (MAX/300/200/100/50/Miss) y redondeo `Floor(...) + 0.5` | `OsuStableScoreV1`, `OsuLazerNative` | [osu-wiki: Judgement/osu!mania](https://osu.ppy.sh/wiki/en/Gameplay/Judgement/osu%21mania), [`ppy/osu` `ManiaHitWindows.cs`](https://github.com/ppy/osu/blob/master/osu.Game.Rulesets.Mania/Scoring/ManiaHitWindows.cs) | `ManiaHitWindows` | `MenuFlowSelfTests`, `Phase9NUnifiedScoreTests` | Verificado |
| Auto-miss de Tap al expirar `OkWindow` (sin Late Meh) | `OsuStableScoreV1` | [osu-wiki: Judgement/osu!mania](https://osu.ppy.sh/wiki/en/Gameplay/Judgement/osu%21mania) | `ManiaHitWindows.IsPastAutoMissWindow`, `ReplayStateReconstructor`, `ManiaPlayfield` | `TestDifferentialGameplayVsSimulator` | Verificado |
| Juicio combinado LN (`×1.2/×2.4`, `×1.1/×2.2`, `×1.0/×2.0`) | `OsuStableScoreV1` | [osu-wiki: Judgement/osu!mania](https://osu.ppy.sh/wiki/en/Gameplay/Judgement/osu%21mania) | `ManiaHitWindows.JudgeStableHoldCombined`, `LongNote.TryJudgeTail` | `Phase9NUnifiedScoreTests` | Verificado |
| Overhold de LN sin ruptura (`Holding` pasado `OkWindow` → `JudgeStableHoldCombined(headErr, mehLimit, broken, isOverhold: true)`, nunca `Miss`) | `OsuStableScoreV1` | Experimento controlado `EXP-M2 Overhold` (`ΔScore=0`, `6/6` exacto) + corpus 656 replays (`All6 +38/-0`) + [`ppy/osu-stable-issues#1219`](https://github.com/ppy/osu-stable-issues/issues/1219) | `ManiaHitWindows.JudgeStableHoldCombined`, `LongNote.CheckTailAutoMiss` | `Phase9NUnifiedScoreTests.TestStableCompatibilityLabRegressions`, `MenuFlowSelfTests` | Verificado |
| Overhold de LN en Lazer/ScoreV2 (`Holding` pasado `1.5× MissWindow` → `Miss`) | `OsuLazerNative`, `OsuStableScoreV2` | [`ppy/osu` `DrawableHoldNoteTail.cs`](https://github.com/ppy/osu/blob/master/osu.Game.Rulesets.Mania/Objects/Drawables/DrawableHoldNoteTail.cs) | `LongNote.CheckTailAutoMiss` | `Phase9NUnifiedScoreTests` | Verificado |
| Ruptura de LN en cuerpo → cap `Meh` (`50`); sin re-press → `Miss`; doble pulsación previa a `StartTime` → cap `Good` (`200`) | `OsuStableScoreV1` | [`ppy/osu-stable-issues#1219`](https://github.com/ppy/osu-stable-issues/issues/1219) | `LongNote.TryJudgeTail`, `LongNote.BreakHold` | `Phase9NUnifiedScoreTests` | Verificado |
| Combo LN ScoreV1 (`+1` cabeza + ticks cada `100 ms` en tiempo de mapa desde `HeadHitTime` real hasta `EndTime`, independiente de `DT`/`HT`, sin `+1` duplicado en cola; `TryResumeStableHold < EndTime`) | `OsuStableScoreV1` | Experimentos controlados `EXP-M2` (None/Overhold/DT) y `EXP-M4` (7K None/MR) (`8/8` exactos) + corpus 656 replays (`ComboEx 39,8%→58,7%`, `P95 ΔCombo 91→38`) | `LongNote.TryJudgeHead`, `LongNote.TakeStableBodyTicks`, `LongNote.TryResumeStableHold`, `LongNote.ShouldIncrementComboOnTail` | `Phase9NUnifiedScoreTests.TestStableCompatibilityLabRegressions`, `MenuFlowSelfTests` | Verificado dentro de límites de cuantización `.osr` |
| Fórmula ScoreV1 (`BaseScore + BonusScore`, `Bonus ∈ [0,100]`, restauración a `100` tras golpe #384 `ScoreV1BonusRestoreCombo = 384`, multiplicadores `EZ/NF/HT = 0.5x`) | `OsuStableScoreV1` | Experimento controlado `EXP-M3` (`ΔScore=0` con restore vs `-20.436` sin restore) + [osu-wiki: ScoreV1/osu!mania](https://osu.ppy.sh/wiki/en/Gameplay/Score/ScoreV1/osu%21mania) | `ManiaScoreProcessor.ApplyScoreV1Step` | `MenuFlowSelfTests.TestScoreV1Fidelity`, `Phase9NUnifiedScoreTests.TestStableCompatibilityLabRegressions` | Verificado |
| Decodificación `.osr` (cabecera, LZMA, sentinel `-12345`, dummy `(256,-500)`, mods `NF/EZ/HD/HR/SD/DT/NC/HT/FL/AT/PF/FI/RD/CO/V2/MR`) | `OsuStableScoreV1`, `OsuStableScoreV2` | [osu-wiki: osr file format](https://osu.ppy.sh/wiki/en/Client/File_formats/osr_%28file_format%29) | `OsrReplayDecoder` | `Phase9NUnifiedScoreTests` | Verificado |
| Reconstrucción bajo mashing extremo / notelock histórico cerrado de `osu!stable` | `OsuStableScoreV1` | Código fuente de `osu!stable` no público; observación empírica en corpus | `ReplayStateReconstructor` + aviso `JudgementDiscrepancy` | Corpus real (656 replays) | Parcialmente compatible (limitación comunicada) |
| Mod `Mirror (MR)` en gameplay, playback y reconstrucción headless | Todos | [`ppy/osu` `ManiaModMirror.cs`](https://github.com/ppy/osu/blob/master/osu.Game.Rulesets.Mania/Mods/ManiaModMirror.cs) (`col = keyCount - 1 - col`, determinista sin semilla) | `PreparedManiaMap`, `UnifiedScoreLibraryService`, `ManiaCompatibilityResolver` | `Phase9NUnifiedScoreTests` + 10 replays `MR` reales | Verificado |
| Mod `Random (RD)` en reconstrucción headless | Todos | Semilla RNG histórica de `osu!stable` no verificable | `ManiaCompatibilityResolver` + flag `UnsupportedMods` | `Phase9NUnifiedScoreTests` | No soportado (marcado explícitamente) |
| HP de `osu!stable` en replays externos | `OsuStableScoreV1` | El archivo `.osr` no contiene trazas de drenaje por evento | `ManiaScoreProcessor` (`healthDrainEnabled: false` en análisis) | N/A | Estimación / no disponible |

## 3. Política de transparencia e integridad

- Los valores originales importados (`OriginalScore`, `OriginalAccuracy`, `MaxCombo`, `CountPerfect..CountMiss`, `MA:PA original`) jamás se sobrescriben ni se ajustan artificialmente.
- La evaluación multidimensional (`UnifiedScoreEntry.EvaluateFidelityReport()`) combina flags independientes (`Miss`, `Judgement`, `Combo`, `Scoring`, `Accuracy`, `UnsupportedMods`, `UnsupportedProfile`) sin ocultar diferencias enteras de combo o misses bajo tolerancias de redondeo.
- Las recomendaciones de práctica descartan automáticamente métricas de timing procedentes de reconstrucciones con discrepancias de fidelidad.
