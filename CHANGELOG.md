# Cambios de Nullscent

## [Unreleased]

## [0.2.0-alpha] — 2027-01-02 (Canal Alpha)

### Añadido
- **Fase 9 — Sistema de Práctica Avanzada (`Core/Practice/`):**
  - Marcadores de beatmap (`Ctrl+B`, `Alt+←/→`), segmentos de práctica con políticas de frontera configurables, **A/B Loop** (`F8`/`F9`/`Shift+F8`) con estadísticas por repetición, **Velocidad progresiva**, **Smart Auto Retry** (desactivado por defecto, con periodo de gracia, cooldown, límite consecutivo y cancelación manual `Alt+R`), objetivos de práctica (`PracticeGoal`), **Countdown**, **Práctica por columnas** (`All`/`LeftHand`/`RightHand`/`Custom`) y **Metrónomo** sincronizado con `TimingPoints` (`Shift+M`, `0 B` asignaciones en gameplay).
  - Estadísticas de composición de beatmaps (`Objects`, `Tap Notes`, `Long Notes`, `LN Ratio`) y filtros en Song Select (`ln>=80%`, `ln=100%`, `taps=0`).
  - Persistencia atómica versionada `practice-data.json` con recuperación ante corrupción y exportación portable.
- **Descubrimiento y navegación de Ajustes (`Core/Settings/`):**
  - Registro centralizado (`SettingsRegistry`), 10 categorías colapsables, favoritos (`@fav`), recientes (`@recent`), búsqueda bilingüe ES/EN por intención y lenguaje cotidiano (con tolerancia ortográfica Damerau-Levenshtein local), ayuda guiada `"¿Qué quieres hacer?"` y tooltips de divulgación progresiva sin asignaciones en `Draw`.
- **Velocidad de scroll compatible con osu!mania y calibrador de offset:**
  - Escala efectiva de scroll equivalente a osu!mania (`MAX_TIME_RANGE = 11485 / scrollSpeed`, p. ej. `28 = 410 ms`) con escalado invariante de `HitPosition`.
  - Asistente interactivo de calibración de offset (`OffsetCalibrationOverlay`) con pulso BASS real, modo Solo Oído y Guía Visual, mediana robusta y ajuste fino manual.
- **Biblioteca unificada de puntuaciones, Song Select modular y recomendaciones (`Core/Scores/`, `Ui/SongSelect/`):**
  - Panel izquierdo modular de Song Select con portada adaptable, desglose Tap/LN, historial virtualizado y filtrable de puntuaciones (`Nullscent`, `osu!stable`, `osu!lazer` solo lectura, `.osr`/`.nsr`) y vista ampliada dedicada (`UnifiedScoreHistoryOverlay`).
  - Sincronización automática de `scores.db` y `Data/r/*.osr` en modo estrictamente de solo lectura, con pausa total durante gameplay, asociación automática de replays, reconstrucción asíncrona de timing (`ReplayAnalysisCoordinator`) y recomendaciones locales deterministas de práctica (`PracticeRecommendationEngine`).
- **Compatibilidad ampliada con `osu!stable` ScoreV1 (`CurrentAlgorithmVersion = 6`):**
  - Perfiles explícitos (`ManiaCompatibilityProfile`), soporte determinista de `Mirror (MR)` en keycounts pares e impares, decodificación completa de mods `.osr` y reportes multidimensionales de fidelidad sin sobrescribir datos originales.
  - Reglas verificadas experimentalmente mediante `StableCompatibilityLab` (`EXP-M1..M4`): overhold mantenido evaluado en la frontera `MehLimit` sin emitir `Miss`, ticks de combo de `100 ms` anclados a `HeadHitTime` en tiempo de mapa (tope `EndTime`), restauración de bonus a combo `384` y consumo de `Early Miss`.
  - Especificación pública en `docs/COMPATIBILITY_SPEC.md` y documentación de investigación en `docs/research/OSU_MANIA_COMPATIBILITY_RESEARCH.md`.

### Mejorado
- Endurecimiento de `.gitignore` con reglas ancladas para datos locales de usuario (`play_history.jsonl`, `hud-layout.json`, `practice-data.json`, `unified-scores-cache.json`, `Profiles`, `HudPresets`, cachés, bases de datos externas de osu!, secretos y dumps) preservando código fuente y skins integradas (`Bars`, `Circles`).
- Endurecimiento del empaquetado en `scripts/pack-release.ps1` con rechazo de directorios de salida reutilizados no vacíos, validación estricta de staging limpio (sin datos personales, logs, PDB, symlinks ni skins externas), inspección real del contenido de `.zip` y `.nupkg`, verificación de cabecera PE en `Setup.exe`, coherencia SHA-256 con el manifiesto Velopack y suite de pruebas positivas/negativas `scripts/test-packaging.ps1`.
- Fijada la versión exacta de `MonoGame.Content.Builder.Task` (`3.8.6.1`) para compilaciones reproducibles.
- Documentación pública actualizada (`README.md`, `docs/DISTRIBUTION.md`, `docs/Skinning.md`, `docs/architecture/DXGI_PRESENTATION.md`, `docs/DISCORD_RICH_PRESENCE.md`, `ThirdPartyNotices.md`).

### Corregido
- Regresión de agrupación de beatmap sets en Song Select (`BeatmapSetGroupingPolicy`) y sincronización inicial automática de puntuaciones al arrancar.
- Eliminada condición de carrera al inicializar `DiscordRichPresenceService` sin contexto previo (evita emitir `SET_ACTIVITY(null)` espurio antes del primer estado) y estabilizadas las pruebas deterministas de `Phase8DiscordRpcSelfTests` en CI.
- Coordinación e idempotencia en `.github/workflows/release.yml` para evitar colisiones de empaquetado duplicado cuando una release ya fue publicada y excluir la misma versión como origen de deltas Velopack.

## [0.1.3-tester.13] — 2027-01-02 (Canal Tester)

### Añadido
- **Fase 5 — Analítica avanzada del jugador (`PlayerAnalyticsOverlay`):** panel histórico con tendencias, desglose por beatmap/intento/sesión/columna, histogramas de timing, mapas de calor de errores, análisis de Tap / LN Head / LN Tail, comparación de intentos, persistencia compacta `CompactTimingSnapshot` v1, integración con Results y exportación CSV/JSON.
- **Fase 6 — Sistema avanzado de bibliotecas:** caché binaria v2 incremental, lectura de colecciones `collection.db`, detección en solo lectura de `osu!lazer`, motor de búsqueda/filtros asíncrono y publicación instantánea desde `osu!.db` (`>= 20191107`) con validación estructural y de modificación concurrente estricta.
- **Fase 7 — Replay System 2.0 y Ghost Replay:** formato `.nsr` v2 (`NSR2`) retrocompatible con `NSR1`, navegación temporal determinista (`←`/`→`, `Space`, `,`/`.`, `F6`/`F7` en pasos exactos `0,25×–2,00×`, `N`/`P` entre marcadores, barra interactiva `ReplayTimelineBar`), reconstrucción exacta por checkpoints compactos `O(N + C×A)` + resimulación acotada y **Ghost Replay** (`G: Jugar vs Ghost`) con línea temporal precalculada de 0 asignaciones en gameplay.
- **Fase 8 — Discord Rich Presence:** cliente IPC nativo de 0 dependencias sobre Named Pipes (`discord-ipc-0..9`) con Application ID oficial (`1588772215770325126`), niveles de privacidad configurables en caliente en **Ajustes → Controles** (`Desactivado`, `Básico`, `Detallado`), 11 estados contextuales, reconexión con backoff exponencial, coalescencia/rate-limit, soporte opcional de imágenes HTTPS externas y limpieza explícita al desactivar o cerrar.

### Corregido
- Conservación de ancho de texturas LN hasta `16384 px` por eje en `HiDef`, fallback TIFF-como-PNG, aceptación de pares `@2x` y fallback legacy `mania-note`.
- Recuperación in-place de `ExclusiveFullscreen` tras oclusión o eyección DWM sin cambiar automáticamente el modo de pantalla del usuario a `Borderless`.

## [0.1.3-tester.12] — 2027-01-01 (Canal Tester)

### Añadido
- **Fase 1 — Key Overlay y HUD modular:** Key Overlay (`Flujo`/`Compacto` + KPS), infraestructura de widgets HUD, indicador dinámico de progreso del mapa, contadores de práctica y panel de estadísticas en vivo.
- **Fase 2 — Player Data Foundation:** historial persistente `play_history.jsonl`, índices de práctica y muestras extendidas de timing.
- **Fase 3 — Adaptive UI:** soporte adaptable 4:3 (`800×600`) a ultrawide en Song Select, HUD y resultados.
- **Fase 4 — Practice Profiles y HUD Editor:** perfiles de práctica separados de configuración global, presets HUD y editor visual interactivo de HUD con soporte de teclado y ratón.
- **Hitsounds y SFX compatibles con osu!:** resolución de bancos de skin y beatmap, `DefaultSoundBank` procedural y coalescencia de acordes.
- Infraestructura de distribución y actualizaciones automáticas con Velopack y GitHub Releases (`Stable`, `Alpha`, `Tester`), aislamiento de rutas (`NullscentPaths`), presentación moderna DXGI `FlipDiscard` (`Flip Model`, `Hybrid DXGI`, `Legacy DXGI`), bloqueador de tecla Windows en gameplay (`WindowsKeyBlocker`), tamaño de cursor (`0,10×–2,00×`), acceso a carpeta de logs e ícono oficial (`Icon.ico`).

### Mejorado
- Eliminación del boxing por frame en `DxgiFlipPresentation.TryPresent` mediante delegado compilado (`Expression.Compile`) para `_currentRenderTargetCount`, con fallback automático a reflexión.
- Documentación reorganizada en `README.md`, `docs/DISTRIBUTION.md`, `docs/Skinning.md`, `docs/architecture/DXGI_PRESENTATION.md`, `docs/benchmarks/DXGI.md` y `ThirdPartyNotices.md`.

### Corregido
- Independencia del volumen de hitsounds de skin/predeterminados frente a `TimingPoint` con volumen bajo del beatmap.
- Ajuste automático de resoluciones recortadas por la barra de tareas al pasar a `ExclusiveFullscreen`, endurecimiento de `WindowsKeyBlocker` y endurecimiento diagnóstico del sistema DXGI (`v0.1.3-tester.11`).

## [0.1.3-Alpha]

### Añadido
- Motor completo de Replays locales: grabación, reproducción, exportación/importación `.nsr` e importación de `.osr` (decodificador LZMA puro en C#), con Autoplay ejecutándose como replay.
- Herramientas de práctica: tasas personalizadas (`0,50×–2,00×` en pasos de `0,05×`), bucle de secciones A–B (`F8`/`F9`), métricas reales en tiempo real y resultados (UR, media Early/Late, ratio MA:PA y gráfico de dispersión con marcas de Miss).
- Agrupación y ordenamiento avanzado en Song Select (`F2` mapa aleatorio, `Shift+F2` anterior, `F3` ordenamiento, `F4` agrupación), tarjetas de récords locales clicables hacia Results, Favoritos y Listas de práctica.
- Control rápido global de volumen (consola vertical interactiva de 3 canales `MST`/`MUS`/`SFX` acoplada al borde derecho, usable con cursor, rueda, arrastre o atajos `Alt`).
- Barra lateral vertical de íconos generados por código y buscador en vivo en Ajustes (`Ctrl+O`).
- Sistema de diseño nativo y temas configurables en Apariencia con vista previa y exportación/importación.

### Mejorado
- Curva perceptual de volumen y headroom equilibrado para hitsounds, haciendo usable todo el rango `0–100%`.
- Refresco manual (`F5`) silencioso sin ocultar el carrusel, preselección central en navegación y secuencia animada original en Fail.
- Estabilidad de `RawKeyboardInput` ante concurrencia y pérdida de foco, y optimizaciones de arranque y caché en menús y selector.

### Corregido
- Eliminado el hitsound indebido al soltar la cola de una Long Note (LN).
- Conservación de la altura lógica en texturas repetidas de LN y correcciones visuales de superposición en Mods, Fail y barra superior de Song Select.
- Inclusión del ícono de aplicación (`Icon.ico`) tanto en el ejecutable compilado como en la ventana en builds Release/single-file.

## [0.1.2-Alpha]

### Añadido
- Perfiles Classic y Lazer. Classic usa ScoreV1, con juicio combinado y ticks de combo en las notas largas; sus récords se guardan aparte de los puntajes normalizados.
- Salto de intros y descansos, transición animada a resultados y pantalla de fallo renovada.
- Modo de pantalla completa exclusivo, resoluciones 4:3 y panel de rendimiento (F11).

### Mejorado
- Índice persistente de mapas y escaneo incremental, sin copiar la biblioteca de osu!stable.
- El selector muestra los mapas por tandas y reaprovecha los metadatos de osu!.db en solo lectura. El cálculo de estrellas continúa en segundo plano y se pausa al entrar a jugar.
- Avisos animados abajo a la derecha, con texto adaptable y acceso a la carpeta de capturas.
- Navegación de canciones con selección conservada, carga de fondos en segundo plano y previews más ligeras.
- Captura Win32 de teclado en un hilo dedicado, reloj de gameplay interpolado y menor trabajo al cargar skins y fondos.

### Corregido
- El contador animado de combo refleja los ticks de las notas largas sin esperar al juicio de la cola.
- El mapa termina después del último objeto, sin esperar al audio sobrante.
- Se ajustaron el scroll con DT/HT, los receptores legacy y la recuperación ante fallos al cambiar el modo de pantalla.
- Cada dificultad usa su propio audio y fondo; la búsqueda incluye etiquetas, nombres Unicode y filtros numéricos.
- El selector conserva la posición al actualizar el índice, separa canciones distintas dentro de packs y elimina copias duplicadas.
- Las importaciones en partida quedan en cola y el audio se prepara antes de iniciar el reloj de juego.
- Ajustes al scroll con tempos extremos en Classic, a la máscara de Flashlight y al medidor de precisión, ahora hasta 3,0×.
- Compatibilidad de escalado y layout en 800×600 y resoluciones 4:3 para el playfield (sin letterboxing vertical), skins legacy, menú principal, selector, HUD y resultados.

## [0.1.1-Alpha]

### Añadido
- Progreso visible, tiempo transcurrido y estimación del tiempo restante al cargar bibliotecas grandes de mapas.
- Acceso de solo lectura a mapas y skins de osu!stable desde sus carpetas originales, sin copiarlos a Nullscent.
- Notificaciones de la aplicación y registro local de errores graves.

### Mejorado
- Preparación asíncrona de bibliotecas y mapas para reducir trabajo durante el gameplay.
- Navegación, respuesta de controles, escalado de ventana y límites de FPS.
- Volumen inicial más bajo y flujo de entrada a gameplay con tiempo de preparación.

### Corregido
- Guardado de récords manuales y exclusión de resultados Auto de los récords.
- Comportamiento de menús y selección al cambiar resolución o volver de configuración.
