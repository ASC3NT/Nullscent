# Presentación gráfica DXGI en Nullscent

Este documento registra la arquitectura de los backends de presentación Direct3D 11 / DXGI en Nullscent (sobre MonoGame WindowsDX 3.8.4.1), los resultados medidos con **PresentMon 2.6.1** (`--v2_metrics`, `0 overflows`) en **Intel Iris Xe** y **NVIDIA GeForce RTX 4060**, las limitaciones conocidas y las pruebas pendientes en hardware externo.

---

## 1. Backends de presentación

Todos los backends utilizan **Direct3D 11** y se configuran en `Ajustes → Pantalla → Backend de presentación` (aplicación mediante reinicio controlado del cliente; bloqueado durante gameplay o preparación de mapas):

| Orden en UI | Enum (`settings.json`) | Comportamiento |
|---|---|---|
| **1. Flip Model (recomendado)** | `FlipModel = 1` *(predeterminado en nuevas instalaciones)* | `SwapEffect.FlipDiscard`, `BufferCount = 3`, `MaximumFrameLatency = 2` sin VSync (`1` con VSync) en `Windowed`, `Borderless` (`AllowTearing`) y `ExclusiveFullscreen` (`AllowModeSwitch`, sin `AllowTearing`). |
| **2. Hybrid DXGI** | `HybridDxgi = 0` *(conserva configuraciones previas `0`)* | `FlipDiscard` en `Windowed` y `Borderless`; `Sequential` nativo de MonoGame (`2` buffers, `MaxFrameLatency = 1`) en `ExclusiveFullscreen`. |
| **3. Legacy DXGI** | `LegacyDxgi = 2` | Backend nativo de MonoGame WindowsDX (`Sequential`, `2` buffers, `MaxFrameLatency = 1`) en todos los modos. |

### Prioridad de argumentos CLI y recuperación
- Prioridad de sesión (overrides temporales que no modifican `settings.json`):
  1. `--legacy-dxgi` → fuerza `LegacyDxgi`
  2. `--experimental-exclusive-flip` → fuerza `FlipModel` (mantenido por compatibilidad)
  3. Preferencia persistida en `settings.json`
- **Guardia anti crash-loop:** si un arranque con `FlipModel` se interrumpe antes de presentar el primer frame, la siguiente sesión degrada automáticamente a `HybridDxgi` y notifica al usuario mediante `ClientNotifications`.
- **Migración segura:** se conservan intactos los valores enteros serializados (`0 = HybridDxgi`, `1 = FlipModel`, `2 = LegacyDxgi`), de modo que ninguna preferencia explícita existente se sobrescribe y las instalaciones nuevas (o `settings.json` antiguos sin el campo) arrancan en `FlipModel`.

---

## 2. Throughput (FPS), latencia de presentación e input-to-photon

Es fundamental no equiparar tres métricas distintas:

1. **Throughput (FPS / `FrameTime`):** velocidad a la que la aplicación completa ciclos `Update → Draw → Present`. Un `FrameTime` menor no implica automáticamente menor latencia visible si el compositor (DWM) descarta la mayoría de los frames o añade cola de composición.
2. **Latencia de presentación (`DisplayLatency` en PresentMon 2.6.1):** tiempo desde el inicio de CPU del frame hasta que el frame es efectivamente mostrado en el monitor (scanout). Refleja el coste de presentación y composición (DWM vs Independent Flip), pero **no** incluye la latencia física del teclado, polling USB, procesamiento de entrada ni respuesta del panel.
3. **Latencia física input-to-photon:** tiempo total desde la pulsación física de una tecla hasta el cambio de píxel en el monitor. Medirla con rigor requiere instrumentación externa (p. ej., fotodiodo/cámara de alta velocidad o trazado completo de entrada hasta fotón) y no se deduce únicamente de los FPS ni de `DisplayLatency`.

---

## 3. Resultados medidos en Intel Iris Xe (gameplay real, Autoplay, FPS ilimitados)

Condiciones: Intel Iris Xe (memoria compartida), Windows 11, PresentMon 2.6.1 (`--v2_metrics`, `0 overflows`), gameplay real (calentamiento + captura en el mismo mapa y skin).

### 3.1 Exclusive Fullscreen — `1280×720` (matriz de factores)

| Configuración | FPS | FrameTime P95 | FrameTime P99 | DisplayLatency media | DisplayLatency P99 |
|---|---:|---:|---:|---:|---:|
| `Sequential · 2B · Lat=1` *(MonoGame original)* | `717,7` | — | `1,73 ms` | `2,670 ms` | — |
| `Sequential · 3B · Lat=1` | `720,0` | — | `1,76 ms` | `2,670 ms` | — |
| `FlipSequential · 2B · Lat=1` | `720,2` | — | `1,73 ms` | `2,662 ms` | — |
| `FlipDiscard · 2B · Lat=1` | `715,9` | — | `1,76 ms` | `2,677 ms` | — |
| `FlipDiscard · 3B · Lat=1` | `691,5` | — | `1,84 ms` | `2,777 ms` | — |
| **`FlipDiscard · 3B · Lat=2`** *(adoptado)* | **`1 413,0`** | **`0,94 ms`** | **`1,21 ms`** | **`1,999 ms`** | **`2,55 ms`** |
| `FlipDiscard · 3B · Lat=3` | `1 436,8` | — | `1,02 ms` | `2,658 ms` | — |

### 3.2 Comparativa `Windowed` vs `ExclusiveFullscreen` (`FlipDiscard · 3B · Lat=2`, `1280×720`, Iris Xe)

| Modo | FPS | FrameTime P95 | FrameTime P99 | DisplayLatency media | DisplayLatency P99 |
|---|---:|---:|---:|---:|---:|
| `Windowed 1280×720` | `1 665,5` | `2,07 ms` | `2,33 ms` | `1,689 ms` | `3,40 ms` |
| `ExclusiveFullscreen 1280×720` | `1 413,0` | `0,94 ms` | `1,21 ms` | `1,999 ms` | `2,55 ms` |

- En `Borderless 1920×1080` sobre Iris Xe, el paso de `Sequential` a `FlipDiscard` aumentó el rendimiento de `611 FPS` (`1,637 ms`) a `883 FPS` (`1,133 ms`, `+44,5 %`).
- Se eligió `MaximumFrameLatency = 2` (y `1` con VSync) porque `Lat = 3` solo aportó `+1,7 %` de FPS a costa de `+33 %` de `DisplayLatency`.

---

## 4. Resultados medidos en NVIDIA GeForce RTX 4060 (Menú principal, FPS ilimitados)

> **Alcance:** las siguientes mediciones corresponden exclusivamente al **Menú principal** con configuración limpia (`--data-dir` aislado, `VSync = false`, `FrameLimiter = Uncapped`, 5 s de calentamiento + 15 s de captura). **No deben generalizarse directamente a gameplay real.**

Equipo externo: Intel Core i5-12400F (6C/12T), NVIDIA GeForce RTX 4060 (driver `616.92`), Windows 11 Pro Build 26300, monitor `1920×1080 @ 280 Hz`, PresentMon 2.6.1 (`--v2_metrics`, buffer `32768`, `0 overflows`) + `nvidia-smi` (1 Hz).

| Caso | PresentMode (100 %) | FPS | Δ vs Legacy | FrameTime (Mean / P50 / P95 / P99) | DisplayLatency (Mean / P50 / P95 / P99) | CPUBusy / CPUWait | GPUBusy / GPULatency | Reloj GPU (MHz) | P-State / Util GPU | Frames mostrados |
|---|---|---:|---:|---|---|---|---|---:|---|---:|
| **Legacy DXGI** (Win 720p) | `Composed: Copy with GPU GDI` | `10 240,5` | BASE | `0,098 / 0,077 / 0,192 / 0,335 ms` | **`3,761 / 3,738 / 3,907 / 4,135 ms`** | `0,053 / 0,044 ms` | `0,083 / 0,070 ms` | `2769` | `P0` · `61,8 %` | `4 198` (`2,7 %`) |
| **Hybrid DXGI** (Win 720p) | `Hardware: Independent Flip` | `6 422,3` | `−37,3 %` | `0,156 / 0,139 / 0,389 / 0,563 ms` | **`0,313 / 0,270 / 0,666 / 0,945 ms`** | `0,064 / 0,091 ms` | `0,123 / 0,159 ms` | `1506` (`1290–1950`) | `P0/P3` · `36,2 %` | `95 896` (`99,5 %`) |
| **Flip Model** (Win 720p) | `Hardware: Independent Flip` | `6 403,2` | `−37,5 %` | `0,156 / 0,141 / 0,392 / 0,561 ms` | **`0,313 / 0,270 / 0,663 / 0,949 ms`** | `0,065 / 0,091 ms` | `0,123 / 0,158 ms` | `1491` (`1335–1875`) | `P0/P3` · `37,1 %` | `95 486` (`99,4 %`) |
| **Legacy DXGI** (Borderless 1080p) | `Composed: Copy with GPU GDI` | `9 035,5` | BASE | `0,111 / 0,085 / 0,216 / 0,372 ms` | **`3,806 / 3,783 / 3,954 / 4,173 ms`** | `0,055 / 0,056 ms` | `0,101 / 0,103 ms` | `2760` | `P0` · `77,0 %` | `4 198` (`3,1 %`) |
| **Hybrid / Flip** (Borderless 1080p) | `Hardware: Independent Flip` | `7 112,5` | `−21,3 %` | `0,141 / 0,121 / 0,253 / 0,340 ms` | **`0,332 / 0,310 / 0,484 / 0,671 ms`** | `0,072 / 0,069 ms` | `0,126 / 0,192 ms` | `2760` | `P0` · `68,4 %` | `106 663` (`100 %`) |

### Observaciones relevantes
- **Paridad `Hybrid DXGI` vs `Flip Model` en `Windowed`:** ambos ejecutan exactamente la misma ruta de código y arrojaron resultados equivalentes (`6 422,3` vs `6 403,2 FPS`, `0,313 ms` de `DisplayLatency`).
- **Reducción de `DisplayLatency`:** tanto en `Windowed 720p` como en `Borderless 1080p`, `FlipDiscard` logró `Hardware: Independent Flip` al 100 % con tearing permitido y redujo `DisplayLatency` media en más de un **91 %** (`3,76–3,81 ms → 0,31–0,33 ms`).
- **Comportamiento de `Legacy DXGI`:** alcanzó mayor throughput de frames (`9 035–10 240 FPS`) bajo `Composed: Copy with GPU GDI`, pero DWM solo presentó `4 198` frames en 15 s (`280 Hz`), con `DisplayLatency` media de `3,76–3,81 ms` (superior a un ciclo de 280 Hz).
- **Relojes y P-state en `Windowed 720p`:** en las muestras de `nvidia-smi`, `FlipDiscard` a 720p coincidió con menor utilización GPU (`36–37 %`), transiciones `P0/P3` y frecuencias medias de `1491–1506 MHz`, mientras que `Borderless 1080p` (`68,4 %` util) y `Legacy DXGI` (`61,8–77,0 %` util) permanecieron en `P0` a `2760–2769 MHz`. Esta correlación es notable, pero **no constituye por sí sola una demostración causal definitiva** de que el downclocking explique toda la diferencia (a reloj igualado en `Borderless 1080p`, aún persisten `+29,9 µs/frame` entre `Legacy` y `FlipDiscard`).

---

## 5. Optimización del bucle de presentación (`TryPresent`)

Se eliminó el boxing por frame de `FieldInfo.GetValue` sobre `GraphicsDevice._currentRenderTargetCount` mediante un delegado compilado una sola vez con `System.Linq.Expressions.Expression` (`GetterCurrentRenderTargetCount`), conservando fallback automático a `FieldInfo.GetValue` si la compilación no estuviera disponible.

Micro-medición aislada en Release (`5 000 000` llamadas, `Stopwatch.Frequency = 10 MHz`):

| Implementación | Tiempo por llamada | Asignación por llamada | Presión Gen0 @ 8500 FPS |
|---|---:|---:|---:|
| **Antes** (`FieldInfo.GetValue`) | `0,0495 µs` | `24,00 B` | `199,2 KB/s` |
| **Después** (`Expression.Compile`) | `0,0017 µs` (`29,0×`) | `0,00 B` (`−100 %`) | `0,0 KB/s` |

---

## 6. Limitaciones conocidas de Exclusive Fullscreen

- **Cambio de resolución en caliente en `ExclusiveFullscreen`:** MonoGame WindowsDX 3.8.4.1 invoca internamente `ResizeBuffers(2, ...)` durante `GraphicsDevice.Reset()`, lo cual entra en conflicto con el ciclo de vida de un SwapChain `FlipDiscard` de 3 buffers en modo exclusivo. Nullscent maneja esta transición mediante `DetachBeforeReset` y fallback seguro a `Sequential` si la recreación exclusiva falla; el modo se restaura limpiamente tras cambiar de modo de pantalla o reiniciar.
- **Resoluciones no nativas (p. ej. `800×600`):** en Intel Iris Xe se observó anteriormente un incremento de `DisplayLatency` y frames descartados al usar `800×600` en `ExclusiveFullscreen` frente a resoluciones nativas (`1280×720` / `1920×1080`), dependiente del escalado de salida del controlador/panel.
- **Pérdida de foco (`Alt+Tab`, `Win+D`) y rechazos `DXGI_ERROR_NOT_CURRENTLY_AVAILABLE`:** DXGI puede rechazar `SetFullscreenState(true)` si la ventana pierde foco; `DisplayModeController` y `DxgiFlipPresentation` mantienen un modo de ventana funcional sin lanzar excepciones no controladas ni entrar en bucles de reintento.

---

## 7. Pruebas pendientes en hardware externo

Quedan pendientes para validación futura (sin bloquear el cierre de esta etapa):
- Mediciones con PresentMon durante **gameplay real** en la NVIDIA RTX 4060 (no solo menú principal).
- Validación completa de **`ExclusiveFullscreen`** (720p y 1080p, `Alt+Tab`, cambios de resolución y `VSync ON/OFF`) en la RTX 4060.
- Validación en configuraciones **multi-monitor** y GPUs dedicadas adicionales (AMD Radeon / otras NVIDIA).
- Aislamiento controlado de relojes GPU (`P0` fijo) si en el futuro se quisiera cuantificar por separado el efecto exacto del gestor de energía del driver en `Windowed`.
