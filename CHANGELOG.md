# Cambios de Nullscent

## [Unreleased]

### Añadido
- Infraestructura de distribución y actualizaciones automáticas con Velopack y GitHub Releases, con canales independientes (`Stable`, `Alpha`, `Tester`), notificaciones de progreso en `ClientNotifications`, bloqueo total del actualizador durante gameplay/preparación de mapas y validación de compatibilidad ante downgrades.
- Centralización y aislamiento de rutas (`NullscentPaths`): separación entre binarios de instalación (`%LocalAppData%\Nullscent\current`), datos de producción (`%LocalAppData%\Nullscent.Data`), desarrollo (`%LocalAppData%\Nullscent.Dev`), modo `Portable` y modo `Custom` (`--data-dir`), con migración segura, reanudable y verificada por archivo (`UserDataMigration`).
- Presentación moderna DXGI `FlipDiscard` (`3` buffers, `AllowTearing` en Ventana/Sin bordes, `AllowModeSwitch` en Exclusivo, `MaximumFrameLatency = 2` sin VSync / `1` con VSync) y selector **Backend de presentación** en Ajustes (`Flip Model`, `Hybrid DXGI`, `Legacy DXGI`) con reinicio controlado, overrides CLI (`--legacy-dxgi`, `--experimental-exclusive-flip`), diagnóstico bajo demanda (`--dxgi-diag`, desactivado por defecto) y guardia anti crash-loop.
- Opción en Ajustes para bloquear las teclas Windows izquierda y derecha exclusivamente durante gameplay activo (`WindowsKeyBlocker`).
- Opción en Ajustes (**Skin y efectos → Tamaño del cursor**, `0,10×–2,00×`) para escalar en vivo el cursor actual cargado (skin o interno) y su estela, y acceso directo **Biblioteca → Carpeta de logs** para abrir los registros de diagnóstico.
- Insignia de versión y canal activo en el menú principal.
- Integración del ícono oficial de Nullscent (`Icon.ico`) en el ejecutable, ventana e instalador Velopack.
- **Fase 5 — Analítica avanzada del jugador (`PlayerAnalyticsOverlay`):** panel histórico con tendencias, desglose por beatmap/intento/sesión/columna, histogramas de timing, mapas de calor de errores, análisis de Tap / LN Head / LN Tail, comparación de intentos, persistencia compacta `CompactTimingSnapshot` v1, integración con Results y exportación CSV/JSON.
- **Fase 6 — Sistema avanzado de bibliotecas:** caché binaria v2 incremental, lectura de colecciones `collection.db`, detección en solo lectura de `osu!lazer`, motor de búsqueda/filtros asíncrono y publicación instantánea desde `osu!.db` (`>= 20191107`) con validación estructural/concurrente estricta.
- **Fase 7 — Replay System 2.0 y Ghost Replay:** formato `.nsr` v2 (`NSR2`) retrocompatible con `NSR1`, navegación temporal determinista (`←`/`→`, `Space`, `,`/`.`, `F6`/`F7` en pasos exactos `0,25×–2,00×`, `N`/`P` entre marcadores, barra interactiva `ReplayTimelineBar`), reconstrucción exacta por checkpoints compactos `O(N + C×A)` + resimulación acotada y **Ghost Replay** (`G: Jugar vs Ghost`) con línea temporal precalculada de 0 asignaciones en gameplay.
- **Fase 8 — Discord Rich Presence:** cliente IPC nativo de 0 dependencias sobre Named Pipes (`discord-ipc-0..9`) con Application ID oficial (`1588772215770325126`), niveles de privacidad configurables en caliente en **Ajustes → Controles** (`Desactivado`, `Básico`, `Detallado`), 11 estados contextuales, reconexión con backoff exponencial, coalescencia/rate-limit, soporte opcional de imágenes HTTPS externas y limpieza explícita al desactivar o cerrar.

### Mejorado
- Eliminación del boxing por frame en `DxgiFlipPresentation.TryPresent` mediante delegado compilado (`Expression.Compile`) para `_currentRenderTargetCount`, con fallback automático a reflexión.
- Documentación reorganizada en `README.md`, `docs/DISTRIBUTION.md`, `docs/Skinning.md`, `docs/architecture/DXGI_PRESENTATION.md`, `docs/benchmarks/DXGI.md` y `ThirdPartyNotices.md`.

### Corregido
- Ajuste automático de resoluciones recortadas por la barra de tareas al pasar a `ExclusiveFullscreen` y endurecimiento de la comprobación de ventana activa en `WindowsKeyBlocker`.
- Recuperación robusta ante errores DXGI (`DXGI_ERROR_NOT_CURRENTLY_AVAILABLE`, `E_ACCESSDENIED`), `_switchingFullScreen` de WinForms y pérdida de dispositivo D3D11.
- Endurecimiento diagnóstico del sistema de presentación DXGI: rechazo de persistencia cuando falla la consulta del SwapChain, reemplazo atómico `FlipDiscard -> Sequential` ante errores recuperables de `TryPresent()`, bloqueo de `base.EndDraw()` en `DeviceLost`, revalidación de foco/minimización al finalizar el fundido (`FadeOut`), preservación de solicitudes más recientes del usuario, consistencia de `DxgiLifecycleState` y enumeración de resoluciones diferenciada por modo de pantalla (pendiente de validación en hardware externo del tester afectado).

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
