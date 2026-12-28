# Benchmarks de presentación DXGI

Este documento conserva las mediciones realizadas durante la evaluación de los backends DXGI en Nullscent. Para los detalles de arquitectura, ciclo de vida y recuperación ante fallos, véase [docs/architecture/DXGI_PRESENTATION.md](../architecture/DXGI_PRESENTATION.md).

---

## 1. Distinción entre métricas

No deben confundirse tres magnitudes distintas:

1. **Throughput de renderizado (FPS / `FrameTime`):** frecuencia con la que la aplicación completa ciclos `Update → Draw → Present`. Un mayor número de FPS no garantiza menor latencia visible si el compositor (DWM) retiene frames en cola o descarta la mayoría antes del escaneo del monitor.
2. **Latencia de presentación (`DisplayLatency` en PresentMon 2.6.1):** tiempo transcurrido desde el inicio de CPU del frame hasta que el frame comienza a mostrarse en pantalla. Captura diferencias de presentación (DWM vs Independent Flip), pero **no** mide la latencia física del teclado, polling USB, procesamiento de entrada ni respuesta del panel.
3. **Latencia física input-to-photon:** tiempo total desde la pulsación física de una tecla hasta el cambio de píxel en el monitor. Requiere instrumentación externa (fotodiodo o cámara de alta velocidad) y **no** ha sido medida en este proyecto.

> **Advertencia sobre `DisplayedTime` / frames registrados con tearing:** cuando `AllowsTearing` está activo (`FlipDiscard` con `Present(0, DXGI_PRESENT_ALLOW_TEARING)`), PresentMon puede registrar que casi el 100 % de los `Present()` alcanzan el scanout mediante flips inmediatos parciales (tearing). Eso **no** significa que un monitor muestre 6 000+ frames completos por segundo — la tasa física de refresco del panel sigue limitada a sus Hz nominales (p. ej. 280 Hz), y múltiples flips ocurren dentro del mismo ciclo de refresco.

---

## 2. Mediciones en Intel Iris Xe (gameplay real, Autoplay)

- **Hardware:** Intel Iris Xe (gráficos integrados con memoria compartida).
- **Sistema operativo y herramienta:** Windows 11, PresentMon `2.6.1` (`--v2_metrics`, `0 overflows`).
- **Escenario:** gameplay real en el mismo mapa y skin con Autoplay (`1,00×`), `VSync = OFF`, `FrameLimiter = Uncapped`, con calentamiento previo antes de la ventana de medición.
- **Disponibilidad de datos brutos:** los CSV brutos de estas pasadas se conservan únicamente en el entorno local del desarrollador y no forman parte del repositorio público.

### 2.1 Exclusive Fullscreen — `1280×720` (matriz de factores)

| Configuración | FPS | FrameTime P95 | FrameTime P99 | DisplayLatency media | DisplayLatency P99 |
|---|---:|---:|---:|---:|---:|
| `Sequential · 2B · Lat=1` *(MonoGame original)* | `717,7` | — | `1,73 ms` | `2,670 ms` | — |
| `Sequential · 3B · Lat=1` | `720,0` | — | `1,76 ms` | `2,670 ms` | — |
| `FlipSequential · 2B · Lat=1` | `720,2` | — | `1,73 ms` | `2,662 ms` | — |
| `FlipDiscard · 2B · Lat=1` | `715,9` | — | `1,76 ms` | `2,677 ms` | — |
| `FlipDiscard · 3B · Lat=1` | `691,5` | — | `1,84 ms` | `2,777 ms` | — |
| **`FlipDiscard · 3B · Lat=2`** *(configuración adoptada)* | **`1 413,0`** | **`0,94 ms`** | **`1,21 ms`** | **`1,999 ms`** | **`2,55 ms`** |
| `FlipDiscard · 3B · Lat=3` | `1 436,8` | — | `1,02 ms` | `2,658 ms` | — |

### 2.2 Comparativa `Windowed` vs `ExclusiveFullscreen` (`FlipDiscard · 3B · Lat=2`, `1280×720`)

| Modo | FPS | FrameTime P95 | FrameTime P99 | DisplayLatency media | DisplayLatency P99 |
|---|---:|---:|---:|---:|---:|
| `Windowed 1280×720` | `1 665,5` | `2,07 ms` | `2,33 ms` | `1,689 ms` | `3,40 ms` |
| `ExclusiveFullscreen 1280×720` | `1 413,0` | `0,94 ms` | `1,21 ms` | `1,999 ms` | `2,55 ms` |

- En `Borderless 1920×1080` sobre la misma Intel Iris Xe, el cambio de `Sequential` a `FlipDiscard` pasó de `611 FPS` (`1,637 ms`) a `883 FPS` (`1,133 ms`, `+44,5 %`).
- Se descartó `MaximumFrameLatency = 3` como valor por defecto porque solo añadió `+1,7 %` de FPS frente a `Lat = 2` a costa de aumentar `DisplayLatency` un `+33 %`.

---

## 3. Mediciones en NVIDIA GeForce RTX 4060 (Menú principal)

> **Limitación de alcance:** estas mediciones se capturaron únicamente en el **Menú principal** con perfil limpio (`--data-dir` aislado) y **no deben generalizarse al gameplay real**.

- **Hardware:** Intel Core i5-12400F (6C/12T), NVIDIA GeForce RTX 4060 (driver `616.92`), monitor `1920×1080 @ 280 Hz`.
- **Sistema operativo y herramientas:** Windows 11 Pro Build `26300`, PresentMon `2.6.1` (`--v2_metrics`, buffer circular `32768`, `0 overflows`), `nvidia-smi` (muestreo a `1 Hz`), compilación `v0.1.3-tester.6` (`eb39ed29`).
- **Condiciones:** `VSync = OFF`, `FrameLimiter = Uncapped`, `5 s` de calentamiento + `15 s` de captura por caso (`96 023` a `153 525` muestras por caso).
- **Disponibilidad de datos brutos:** los CSV y logs brutos de esta sesión se conservan localmente fuera del repositorio para evitar incluir datos identificables de equipos.

| Caso | PresentMode (100 %) | AllowsTearing | FPS | Δ vs Legacy | FrameTime (Mean / P50 / P95 / P99) | DisplayLatency (Mean / P50 / P95 / P99) | CPUBusy / CPUWait | GPUBusy / GPULatency | Reloj GPU (MHz) | P-State / Util GPU |
|---|---|---:|---:|---:|---|---|---|---|---:|---|
| **Legacy DXGI** (`Windowed 1280×720`) | `Composed: Copy with GPU GDI` | `0 %` | `10 240,5` | BASE | `0,098 / 0,077 / 0,192 / 0,335 ms` | `3,761 / 3,738 / 3,907 / 4,135 ms` | `0,053 / 0,044 ms` | `0,083 / 0,070 ms` | `2769` | `P0` · `61,8 %` |
| **Hybrid DXGI** (`Windowed 1280×720`) | `Hardware: Independent Flip` | `100 %` | `6 422,3` | `−37,3 %` | `0,156 / 0,139 / 0,389 / 0,563 ms` | `0,313 / 0,270 / 0,666 / 0,945 ms` | `0,064 / 0,091 ms` | `0,123 / 0,159 ms` | `1506` (`1290–1950`) | `P0/P3` · `36,2 %` |
| **Flip Model** (`Windowed 1280×720`) | `Hardware: Independent Flip` | `100 %` | `6 403,2` | `−37,5 %` | `0,156 / 0,141 / 0,392 / 0,561 ms` | `0,313 / 0,270 / 0,663 / 0,949 ms` | `0,065 / 0,091 ms` | `0,123 / 0,158 ms` | `1491` (`1335–1875`) | `P0/P3` · `37,1 %` |
| **Legacy DXGI** (`Borderless 1920×1080`) | `Composed: Copy with GPU GDI` | `0 %` | `9 035,5` | BASE | `0,111 / 0,085 / 0,216 / 0,372 ms` | `3,806 / 3,783 / 3,954 / 4,173 ms` | `0,055 / 0,056 ms` | `0,101 / 0,103 ms` | `2760` | `P0` · `77,0 %` |
| **Hybrid / Flip** (`Borderless 1920×1080`) | `Hardware: Independent Flip` | `100 %` | `7 112,5` | `−21,3 %` | `0,141 / 0,121 / 0,253 / 0,340 ms` | `0,332 / 0,310 / 0,484 / 0,671 ms` | `0,072 / 0,069 ms` | `0,126 / 0,192 ms` | `2760` | `P0` · `68,4 %` |

### Lectura y límites metodológicos
- **Equivalencia en `Windowed`:** `Hybrid DXGI` y `Flip Model` ejecutan la misma ruta en `Windowed` y obtuvieron resultados equivalentes (`6 422,3` vs `6 403,2 FPS`, `0,313 ms` de `DisplayLatency`).
- **Latencia de presentación:** en ambos modos (`Windowed 720p` y `Borderless 1080p`), `FlipDiscard` activó `Hardware: Independent Flip` y redujo `DisplayLatency` media en más de un `91 %` (`3,76–3,81 ms → 0,31–0,33 ms`).
- **Correlación con frecuencias GPU:** en `Windowed 720p` con `FlipDiscard`, `nvidia-smi` registró menor utilización GPU (`36–37 %`), transiciones `P0/P3` y frecuencias de `1491–1506 MHz`, mientras `Borderless 1080p` y `Legacy DXGI` mantuvieron `P0` a `2760–2769 MHz`. Esta observación es una correlación relevante, **no una demostración causal definitiva** del descenso de throughput (a frecuencia igualada de `2760 MHz` en `Borderless 1080p`, persiste una diferencia de `+29,9 µs/frame` entre `Legacy DXGI` y `FlipDiscard`).

---

## 4. Micro-benchmark: eliminación de boxing en `TryPresent`

Medición aislada en Release (`5 000 000` llamadas, `Stopwatch.Frequency = 10 MHz`) para el acceso a `GraphicsDevice._currentRenderTargetCount`:

| Implementación | Tiempo por llamada | Asignación por llamada | Presión Gen0 @ 8500 FPS |
|---|---:|---:|---:|
| **Antes** (`FieldInfo.GetValue`) | `0,0495 µs` | `24,00 B` | `199,2 KB/s` |
| **Después** (`Expression.Compile`) | `0,0017 µs` (`29,0×`) | `0,00 B` (`−100 %`) | `0,0 KB/s` |

*(Este microbenchmark mide únicamente el coste del acceso al campo gestionado; no implica ni demuestra un aumento proporcional de FPS globales.)*

---

## 5. Pruebas pendientes en hardware externo

- Mediciones con PresentMon durante **gameplay real** en la NVIDIA RTX 4060.
- Validación completa de **`ExclusiveFullscreen`** (`720p` y `1080p`, `Alt+Tab`, cambios de resolución y `VSync ON/OFF`) en la RTX 4060.
- Validación en configuraciones **multi-monitor** y GPUs dedicadas adicionales (AMD Radeon / otras NVIDIA).
- Aislamiento con relojes GPU fijados (`P0`) si en el futuro se desea cuantificar por separado el efecto del gestor de energía del controlador en `Windowed`.
