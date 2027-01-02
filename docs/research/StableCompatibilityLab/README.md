# StableCompatibilityLab — Beatmaps sintéticos para validación manual en osu!stable

Esta carpeta contiene **4 beatmaps sintéticos aislados** (sin audio propietario ni datos personales) diseñados para distinguir de forma no invasiva y offline las 4 preguntas abiertas sobre `osu!stable` ScoreV1.

## Instrucciones generales
1. Copiar temporalmente el archivo `.osu` deseado a una carpeta nueva dentro de `Songs/` (o arrastrarlo a `osu!stable` en modo offline).
2. Jugar el mapa según la secuencia indicada (no se exige precisión de sub-milisegundo: el análisis usa los timestamps reales grabados en el `.osr`).
3. En la pantalla de resultados de `osu!stable`, pulsar **F2** para exportar el replay `.osr`.
4. Importar el `.osr` en Nullscent (Historial unificado → Conectar osu! → Importar replays) o analizarlo con el harness de investigación.

## Experimentos incluidos

| Archivo | Objetivo | Secuencia | Qué distingue |
|---|---|---|---|
| `EXP-M1-EarlyMiss.osu` | Semántica de `Early Miss` en `[-MissWin, -MehWin]` en Taps con gap de `90 ms` | En cada par (2 notas en Col 0 separadas por `90 ms`), pulsar 1 vez muy temprano (~`-140 ms`) y luego normal sobre ambas notas | **A (consume):** 1 Miss + la 1ª nota se consume, desplazando el 2º golpe a la 2ª nota. **B (no consume):** la 1ª nota sigue recibiendo MAX/300. |
| `EXP-M2-LnTicks.osu` | Fase exacta de ticks de combo de `100 ms` en LNs | 5 LNs aisladas en Col 0 de `99, 100, 101, 200, 300 ms`: golpear ligeramente tarde (`+15 ms`) y soltar al final | El `MaxCombo` final en resultados distingue anclaje a `StartTime` vs `Max(Start,Head)` vs `TailReleaseTime`. |
| `EXP-M3-Bonus384.osu` | Confirmar o refutar `ScoreV1BonusRestoreCombo = 384` | 420 Taps simples en Col 0: sacar un `50` deliberado cerca de la nota #370 y luego `MAX` hasta el final | Si existe restauración a `100` en la nota #384, el Score final será ~`+1.500` puntos superior al modelo sin restauración. |
| `EXP-M4-Mirror7K.osu` | Verificar `Mirror (MR)` en keycount impar (`7K`) | Activar mod `MR`, fallar deliberadamente la nota de la columna izquierda visual (Col 6 original) y acertar la columna central (Col 3) | Confirma inversión exacta `6 - col` y conservación de la columna central `3`. |
