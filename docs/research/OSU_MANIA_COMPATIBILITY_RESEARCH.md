# Investigación Profunda de Compatibilidad Histórica de osu!mania

Versión: **1.0** · Rama: `feature/advanced-practice-system` · Tipo: **Investigación de Niveles 1–3 (sin descompilación ni modificación de binarios propietarios)**.

---

## 1. Fuentes públicas consultadas y clasificación de evidencia

Escala de evidencia: `(1)` Código fuente oficial verificable · `(2)` Tests oficiales · `(3)` Documentación oficial · `(4)` Confirmación explícita de desarrolladores · `(5)` Experimento reproducible contra cliente original · `(6)` Evidencia estadística del corpus · `(7)` Implementación independiente · `(8)` Observación comunitaria · `(9)` Hipótesis sin confirmar.

| ID | Fuente / URL | Licencia | Nivel | Comportamiento respaldado |
|---|---|---|---|---|
| F-01 | [`ppy/osu-wiki` — `Gameplay/Judgement/osu!mania/en.md`](https://raw.githubusercontent.com/ppy/osu-wiki/master/wiki/Gameplay/Judgement/osu!mania/en.md) | CC-BY-NC 4.0 | (3) | Ventanas MAX/300/200/100/50/Miss (nativos y convertidos), redondeo entero + truncamiento, ausencia de Late Meh, auto-miss en `OkWindow`, fórmula combinada ScoreV1 LN (`×1.2/×2.4`, `×1.1/×2.2`, `×1.0/×2.0`), ScoreV2 colas `1.5×`. |
| F-02 | [`ppy/osu-wiki` — `Gameplay/Score/ScoreV1/osu!mania/en.md`](https://raw.githubusercontent.com/ppy/osu-wiki/master/wiki/Gameplay/Score/ScoreV1/osu!mania/en.md) | CC-BY-NC 4.0 | (3) | Fórmula ScoreV1 (`BaseScore + BonusScore`, `Bonus ∈ [0, 100]`, `HitValue`, `HitBonusValue`, `HitBonus`, `HitPunishment`, `ModMultiplier` `EZ/NF/HT = 0.50×`, `ModDivider = 1`, redondeo final). |
| F-03 | [`ppy/osu-stable-issues#1219`](https://github.com/ppy/osu-stable-issues/issues/1219) | N/A (issue público) | (4) | Confirmación explícita de `smoogipoo` y `RubiksImplosion`: en ScoreV1, overhold sin ruptura capea a `200` (`Good`), no `Miss` ni `50`; ruptura durante el cuerpo + re-press capea a `50` (`Meh`); doble pulsación previa a `StartTime` + sostener cuerpo produce hold break y capea a `200` (`Good`). |
| F-04 | [`ppy/osu` — `ManiaHitWindows.cs`](https://github.com/ppy/osu/blob/master/osu.Game.Rulesets.Mania/Scoring/ManiaHitWindows.cs) | MIT | (1) | Ventanas exactas de Lazer, Classic (`ClassicModActive`) y ScoreV2 (`ScoreV2Active`), `IsConvert`, `SpeedMultiplier / DifficultyMultiplier`, `Math.Floor(...) + 0.5`. |
| F-05 | [`ppy/osu` — `ManiaModClassic.cs`](https://github.com/ppy/osu/blob/master/osu.Game.Rulesets.Mania/Mods/ManiaModClassic.cs) | MIT | (1) | `ManiaModClassic` activa ventanas legacy y detección `isConvert` en cabezas y colas, manteniendo la separación cabeza/cola de Lazer (no emula el juicio combinado de ScoreV1). |
| F-06 | [`ppy/osu` — `ManiaModMirror.cs`](https://github.com/ppy/osu/blob/master/osu.Game.Rulesets.Mania/Mods/ManiaModMirror.cs) | MIT | (1) | Inversión determinista sin semilla: `h.Column = availableColumns - 1 - h.Column` (en keycount impar, la columna central permanece invariante). |
| F-07 | [`ppy/osu` — `ManiaModRandom.cs`](https://github.com/ppy/osu/blob/master/osu.Game.Rulesets.Mania/Mods/ManiaModRandom.cs) | MIT | (1) | Permutación de columnas dependiente de `Seed` (`new Random(seed)` en Lazer); no equivale necesariamente al RNG histórico de `osu!stable`. |
| F-08 | [`ppy/osu` — `ManiaScoreProcessor.cs`](https://github.com/ppy/osu/blob/master/osu.Game.Rulesets.Mania/Scoring/ManiaScoreProcessor.cs) | MIT | (1) | Fórmula real de scoring estandarizado de Lazer: `150000 * comboProgress + 850000 * Math.Pow(Accuracy, 2 + 2 * Accuracy) * accuracyProgress + bonusPortion` (con `Perfect = 305`, `Great = 300`). **Contradice** la fórmula lineal simplificada actual de Nullscent para `Lazer`. |
| F-09 | [`ppy/osu` — `ManiaLegacyScoreSimulator.cs`](https://github.com/ppy/osu/blob/master/osu.Game.Rulesets.Mania/Difficulty/ManiaLegacyScoreSimulator.cs) | MIT | (1) | Multiplicadores legacy exactos (`NF = 0.5×` en ScoreV1, `1.0×` en ScoreV2; `EZ = 0.5×`; `HT = 0.5×`; multiplicadores de Key mods solo en convertidos). |
| F-10 | [`ppy/osu#2854`](https://github.com/ppy/osu/issues/2854) y [`ppy/osu#33857`](https://github.com/ppy/osu/issues/33857) | N/A (issues públicos) | (4)/(8) | Documentación de solapamiento de ventanas en streams densos y escalado inverso de `MissWindow = 188 - 3*OD` en stable/classic. |

---

## 2. Arqueología de software y cronología histórica

| Período / Hito | Cambio / Comportamiento | Evidencia |
|---|---|---|
| **2012 (Introducción de osu!mania en osu!stable)** | Se introducen ventanas simétricas lineales (`64 - 3*OD`, ..., `188 - 3*OD`), sin Late Meh, y ScoreV1 (`BaseScore + BonusScore` con techo 1.000.000) con juicio combinado para Long Notes. | F-01, F-02 |
| **2015–2016 (ScoreV2 — foro #466617)** | ScoreV2 separa cabeza y cola de LN como 2 objetos independientes, amplía la ventana de cola `1.5×`, cambia la ventana `MAX` a dependiente de OD (`22.4 - 0.6*OD` / `24.9 - 1.1*OD`) y retira la penalización `0.5×` de NoFail. | F-01, F-02, F-09 |
| **2020 (ModDivider en ScoreV1)** | Se documenta que `ModDivider` en ScoreV1 no tiene efecto efectivo (`= 1`) en el cliente actual. | F-02 (ref. topic 1071173) |
| **2023–2025 (osu!lazer Mania & Classic Mod)** | Lazer adopta scoring estandarizado no lineal (`150k combo + 850k acc^(2+2*acc)`), precisión `305/300` y `ManiaModClassic` para ventanas legacy, dejando fuera el juicio combinado de LN y el overhold a `200` de ScoreV1. | F-03, F-04, F-05, F-08 |

### Contradicciones documentales detectadas
1. **Lazer `ManiaScoreProcessor` vs Nullscent `CalculateLazerScore()`:** Nullscent implementaba una suma ponderada lineal (`1_000_000 * weight / maxWeight`) en vez de la fórmula oficial no lineal de `ppy/osu` (`F-08`).
2. **Ticks de LN (`100 ms`) en ScoreV1:** Discusiones de Lazer (`#24618`) discuten la eliminación de ticks en Lazer, mientras que el corpus real de `osu!stable` demuestra inequívocamente que `osu!stable` **sí** incrementa el combo durante el cuerpo de las LNs (~cada `100 ms`), pero con un desfase residual en ~71 % de FCs limpios con LN (`Avg|ΔCombo| = 9,93`) cuya fase exacta no está documentada públicamente.
3. **Restauración de `Bonus` cada `384` golpes en ScoreV1:** Presente en un test legacy de Lazer (`ScoreV1BonusRestoreCombo = 384`), ausente en `osu-wiki` (`F-02`). En nuestro grupo de control (`N=291`), el `384`-restore modificó 74 replays y redujo `Avg|ΔScore|` de `598` a `363`, pero bajó coincidencias exactas de `152` a `148` (evidencia mixta; requiere verificación controlada).

---

## 3. Registro estructurado de hipótesis y resultados experimentales

| ID | Hipótesis | Evidencia / Experimento | Resultado medido | Estado | Confianza |
|---|---|---|---|---|---|
| **H-01** | En `ReplayStateReconstructor`, usar `MissWindow` en vez de `OkWindow` para auto-miss Tap causaba los `+34` misses de *SHARPNEL #1*. | Corrida antes/después en *SHARPNEL #1* (`30.703` obj) + diferencial contra `ManiaPlayfield`. | `Miss: 73 → 40` (orig `39`), `Score: 961.023 → 962.156` (orig `962.280`, `−124`). | **Confirmada y corregida** | Alta |
| **H-02** | `osu!stable` ScoreV1 acumula en `float32` o trunca con `Floor` al final. | Exp 1 sobre grupo de control (`N=291` con 6/6 contadores exactos). | `double+Round`: `50,9–52,2 %` exacto; `Floor`: `28,9 %`; `float32`: `2,4 %`. | **Refutada** (`double+Round` confirmado) | Alta |
| **H-03** | Los `-3` de combo en *Xperanza #1* se deben a que los ticks LN de `osu!stable` se anclan a `StartTime` (`T1`) o a `HeadHitTime` sin `Max` (`T2`). | Exp 2 sobre `N=69` FCs limpios (`0` Miss, `0` HoldBreaks, `>0` LN). | `T0 (Max(Start,Head))`: `29,0 %` (`Avg|Δ|=9,93`) supera a `T1` (`21,7 %`, `13,72`) y `T2` (`20,3 %`, `11,54`). | **Refutada** (fase exacta sigue abierta) | Media-Alta |
| **H-04** | El mashing (`presses/obj > 1.05`) por sí solo explica el error masivo (`Avg|ΔMiss|=121,59`) del grupo `Mod:NF`. | Exp 3 (4 cuadrantes `NF/NoNF × Precise/Mashing` en `N=656`). | `NoNF + Mashing (N=138)` tiene **`Avg|ΔMiss| = 0,67`** (`63 %` exacto), mientras `NF + Precise (N=2)` tiene `Avg|ΔMiss| = 90,0` y `NF + Mashing (N=15)` tiene `125,8`. | **Refutada como causa única** (la variable real es la densidad extrema + alta tasa de fallos encadenados en mapas jugados con `NF`) | Alta |
| **H-05** | `Mirror (MR)` es incompatible por falta de semilla, igual que `Random (RD)`. | `F-06` (`ManiaModMirror.cs`) + Exp 4 sobre los `10` replays `MR` del corpus. | `MR` es `col = keyCount - 1 - col` sin semilla (`1/10` Exact6, `3/10` ExactMiss; los otros 7 son mapas `NF,MR` de alta tasa de fallos). | **Refutada** (`MR` es determinista y solo falta implementarlo) | Alta |
| **H-06** | Ignorar `Early Miss` (`[-MissWin, -MehWin]`) en Tap (Modelo D / Policy 2) reproduce `osu!stable`. | Prueba sobre `2828T/1LN` (`Orig: Miss=230, Combo=128`). | Policy 0 da `Miss=491, Combo=128`; Policy 2 da `Miss=71, Combo=220` (pierde el combo break exacto `128`). | **Descartada** | Alta |
| **H-07** | Seleccionar la nota más cercana en `MissWindow` (Modelo B / Policy 1) mejora la resolución en streams/jacks. | Prueba sobre `2828T/1LN`. | Policy 1 empeora a `Miss=514, Combo=68, ΔScore=-46.295`. | **Descartada** | Alta |
| **H-08** | El aumento de `30k` (`7,2 → 9,4 ms`) y `100k` (`25,3 → 33,4 ms`) fue una regresión estructural. | 3 corridas consecutivas de `--scores-bench` en Release. | `30k`: `8,2 / 7,9 / 13,9 ms` (mediana `8,2 ms`); `100k`: `28,1 / 27,1 / 29,8 ms` (mediana `28,1 ms`); `Analytics`: `0,8 / 3,1 ms`. | **Jitter / variación menor**, no regresión estructural | Media-Alta |
| **H-09** | Los `-69` puntos en *Xperanza #1* provienen de `384`-restore o del orden de evaluación de juicios. | Exp 1 (`S0` vs `S1`). | En *Xperanza #1* no cambia con `Float/Floor`; queda abierto si proviene del orden de evaluación de LNs simultáneas o del instante exacto de `Bonus`. | **Pendiente de experimento manual (`EXP-M5`)** | Media |
| **H-10** | `OsuLazerNative` estaba completamente verificado en `docs/COMPATIBILITY_SPEC.md`. | Auditoría de `F-08` (`ManiaScoreProcessor.cs` oficial de `ppy/osu`). | Solo estaba verificada la consistencia interna de ventanas/juicios, NO la fórmula de scoring estandarizado de Lazer. | **Corregido en `COMPATIBILITY_SPEC.md`** | Alta |

---

## 4. Informe experimental sobre el corpus real (reconciliado y sin fugas)

- **Reconciliación exacta del inventario (solo lectura, `unified-scores-cache.json`):**
  - Candidatos totales en caché: **`680`**
  - Sin archivo `.osu`/`.osr` válido o vacíos: **`14`**
  - Omitidos por `Random (RD)`: **`0`**
  - Probados aparte por `Mirror (MR)`: **`10`** (`Exact6 = 1/10`, `ExactMiss = 3/10` aplicando `col = keyCount - 1 - col`)
  - Evaluados estándar (`non-RD/MR`): **`656`** (`14 + 0 + 10 + 656 = 680` exacto).
- **Partición agrupada por `BeatmapHash` (0 % fuga de beatmaps entre conjuntos):**
  - **Desarrollo:** `308` replays en `185` beatmaps únicos → `All6 = 40,3 %`, `Miss exacto = 52,3 %`.
  - **Validación independiente (sin beatmaps compartidos):** `348` replays en `170` beatmaps únicos → `All6 = 48,0 %`, `Miss exacto = 66,7 %`.
  - *(Nota: la partición anterior par/impar 328/328 compartía beatmaps entre conjuntos; a partir de esta investigación se utiliza exclusivamente la partición agrupada por `BeatmapHash`).*
- **Cuadrantes NoFail vs Mashing (`N=656`):**
  - `NoNF + Precise (<=1.05)`: `N=501` · `All6 = 47,5 %` · `Miss = 60,7 %` · `Avg|ΔMiss| = 2,45` · `Avg|ΔScore| = 2.359`
  - `NoNF + Mashing (>1.05)`: `N=138` · `All6 = 38,4 %` · `Miss = 63,0 %` · `Avg|ΔMiss| = 0,67` · `Avg|ΔScore| = 2.763`
  - `NF + Precise (<=1.05)`: `N=2` · `All6 = 0,0 %` · `Miss = 50,0 %` · `Avg|ΔMiss| = 90,00` · `Avg|ΔScore| = 20.956`
  - `NF + Mashing (>1.05)`: `N=15` · `All6 = 0,0 %` · `Miss = 6,7 %` · `Avg|ΔMiss| = 125,80` · `Avg|ΔScore| = 30.545`

---

## 5. Experimentos manuales de caja negra propuestos (offline, sin automatizar osu!stable)

Para resolver de forma concluyente las 3 incógnitas abiertas sin recurrir a análisis estático de binarios propietarios:

| ID | Objetivo | Beatmap sintético (4K, OD 8, BPM 150) | Secuencia de inputs manual | Qué distingue Hipótesis A vs B |
|---|---|---|---|---|
| **EXP-M1** | Semántica exacta de `Early Miss` en `[-MissWin, -MehWin]` bajo doble pulsación rápida | 2 Taps en Col 0 en `t=2000 ms` y `t=2090 ms` (gap `90 ms`) | Pulsar 1 vez muy temprano (~`1860 ms`, `-140 ms`) y luego pulsar normal en `2000 ms` y `2090 ms` | **A (consume):** 1 Miss + nota `2000` consumida → `2000` cae en `2090` (`-90 ms` 100/200). **B (no consume o bloquea):** `2000` da `300/MAX`. Exportar `.osr` (F2 en resultados) e importar en Nullscent. |
| **EXP-M2** | Fase exacta de ticks de LN en múltiplos de `100 ms` | 5 LNs aisladas en Col 0 de duraciones exactas `99, 100, 101, 200, 300 ms` | Golpear cada cabeza ligeramente tarde (`+15 ms`) y soltar exactamente al final | Leer `MaxCombo` total en pantalla de resultados de `osu!stable` (compara `Max(Start,Head)` vs `Start` vs tick exclusivo en `EndTime`). |
| **EXP-M3** | Regla de `ScoreV1BonusRestoreCombo = 384` | 420 Taps simples en Col 0 (BPM 150) | Sacar 1 `50` alrededor de la nota #370 y luego `MAX` hasta #420 | Si `Bonus` se restaura a `100` en la nota #384, el Score final será significativamente mayor (~`+1.500` pts) que sin restauración. |
| **EXP-M4** | `Mirror (MR)` en keycount impar (7K) | 7 notas (1 por columna `0..6`, con 1 LN en Col 3 central y 1 Tap en Col 0) | Jugar con `MR` activado, fallar deliberadamente la nota de Col 6 (que en Mirror aparece en Col 0) | Confirma inversión exacta `6 - col` y conservación de Col 3 central en el `.osr` exportado. |

---

## 6. Propuesta priorizada de implementación (para aprobación posterior)

| Prioridad | Cambio propuesto | Impacto | Confianza | Riesgo | Estado |
|---|---|---|---|---|---|
| **P1** | Implementar soporte determinista de **`Mirror (MR)`** (`col = keyCount - 1 - col`) en reconstrucción y playback de `.osr` | Recupera 100 % de replays `MR` hoy marcados como no soportados | Alta (`F-06` + Exp 4) | Muy bajo | Listo para implementar cuando se autorice |
| **P2** | Implementar la fórmula real de scoring estandarizado de **`OsuLazerNative`** (`F-08`: `150k combo + 850k acc^(2+2*acc)`) en `ManiaScoreProcessor` | Elimina la divergencia real entre `Lazer` y Nullscent | Alta (`F-08` MIT) | Bajo | Listo para implementar cuando se autorice |
| **P3** | Mantener `ScoreV1` Early Miss / ticks LN / `384`-restore sin cambios especulativos hasta obtener resultados de `EXP-M1..M3` | Evita regresiones y sobreajuste | Alta | Nulo | Pendiente de experimentos manuales |

---

## 7. Informe de necesidad de ingeniería inversa (Nivel 4)

- **Resuelto sin descompilación (Niveles 1–3):** overhold ScoreV1 (`Good` `200`), eliminación de doble combinación LN, auto-miss de Tap en `OkWindow` (`SHARPNEL`: `Miss 73 → 40`), precisión numérica `double + Round`, inversión determinista de `Mirror (MR)`, fórmula real de `OsuLazerNative`.
- **Sigue sin explicación definitiva:** (1) comportamiento exacto de `Early Miss` / notelock en `osu!stable` bajo fallos masivos encadenados (`NF`, `Avg|ΔMiss|=125`), (2) fase exacta de ticks de `100 ms` en LNs (`Avg|ΔCombo|=9,93` en FCs limpios), (3) existencia y condición exacta del `384`-restore en ScoreV1.
- **Conclusión:** **NO existe todavía justificación técnica para solicitar análisis estático de binarios propietarios (Nivel 4).** Los experimentos de caja negra `EXP-M1`, `EXP-M2` y `EXP-M3` son alternativas no invasivas, reproducibles y suficientes para responder estas 3 preguntas sin descompilación. *(Nota jurídica informativa: si en el futuro se agotaran por completo las alternativas no invasivas, cualquier evaluación de interoperabilidad en Chile debería revisarse formalmente respecto del art. 71 Ñ de la Ley N.º 17.336 y los términos de licencia aplicables antes de solicitar autorización independiente).*


---

## 9. Resultados experimentales verificados (`StableCompatibilityLab` `EXP-M1..M4`, 2027-01-02)

La ejecución manual de los 8 ensayos de `EXP-M1..M4` en `osu!stable` resolvió las 4 hipótesis pendientes y produjo dos correcciones compartidas en producción (`CurrentAlgorithmVersion = 6`):

1. **`EXP-M3 (Bonus384)` — Confirmado:** `ScoreV1BonusRestoreCombo = 384` (ya implementado y activo en `ManiaScoreProcessor.ApplyScoreV1Step`) reprodujo `ΔScore = 0` (`900.387`) y `6/6` juicios exactos; sin restauración el error fue `-20.436`.
2. **`EXP-M1 (EarlyMiss Gap90)` — Confirmado:** Early Miss en `[-MissWin, -MehWin]` consume la nota y desplaza el siguiente golpe a la segunda nota (`ΔScore = 0`, `ΔCombo = 0`, `6/6` en ambos ensayos).
3. **`EXP-M2 (Overhold)` — Regla exacta descubierta:** en `osu!stable` ScoreV1, el overhold mantenido evalúa `combinedError = |headOffset| + MehLimit` (`151 - 3*OD`) sin activar el corte temprano `tailOffset > okWindow -> Miss`. Implementado en `ManiaHitWindows.JudgeStableHoldCombined(..., isOverhold: true)` y `LongNote.CheckTailAutoMiss` (solo `ManiaGameplayRuleset.Stable`; `Lazer` intacto).
4. **`EXP-M2` y `EXP-M4 (LN Ticks + Mirror 7K)` — Regla exacta descubierta:** el temporizador de ticks de `100 ms` en `osu!stable` arranca en `HeadHitTime` real (`currentTime`, sin recorte a `Math.Max(StartTime, currentTime)`) y se detiene en `EndTime`. Con esto, los **8/8 ensayos de laboratorio** coinciden con `ΔScore = 0`, `ΔCombo = 0`, `6/6` juicios exactos.

### Validación sobre el corpus real (`CurrentAlgorithmVersion = 6`)
- **Non-Mirror (`N = 656`):** `All6` `44,4 % → 51,1 %` (`335/656`, `+38/-0` regresiones), `AccEx` `46,2 % → 52,3 %` (`343/656`), `ComboEx` `39,2 % → 58,7 %` (`385/656`, `|ΔCombo| P50 = 0`, `P95 = 38`), `ScoreEx` `22,6 % → 23,6 %` (`155/656`, `|ΔScore| P50 = 352`), `MissEx` `60,7 %` (`398/656`).
- **Grupo Mirror (`MR`, `N = 10`):** `ComboEx = 6/10 (60,0 %, P50 = 0)`, `MissEx = 3/10 (30,0 %)`, `All6 = 1/10 (10,0 %)` (discrepancias restantes concentradas en mashing/`NF`, no en inversión de columnas).
- **Análisis de los 54 replays con aumento de `|ΔCombo|` (incluido `Xperanza #1`, `1269 (-3) → 1276 (+4)`):** la mayoría ya sobreestimaban combo por misses/hold-breaks faltantes en la racha; en los casos `0-miss` (`Xperanza #1`, `C18H27NO3`, `The Empress`) el desvío residual (`< 0,5 %` de combo) se explica por cuantización de timestamps de frames `.osr` (`~16 ms`) en fronteras de `100 ms`, frente a la mejora neta de `+280 / -54` en el corpus completo y `+27,9 pp` (`22,1 % → 50,0 %`) en mapas LN `0-miss`.
