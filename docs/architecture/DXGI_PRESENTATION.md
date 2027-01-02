# Arquitectura de presentación gráfica DXGI en Nullscent

Nullscent utiliza **Direct3D 11** a través de MonoGame WindowsDX (`3.8.4.1`). Sobre el `GraphicsDevice` de MonoGame, `Nullscent/Core/DxgiFlipPresentation.cs` y `Nullscent/Core/DisplayModeController.cs` gestionan tres backends de presentación seleccionables por el usuario.

Para consultar las mediciones experimentales con PresentMon en distintos equipos, véase [docs/benchmarks/DXGI.md](../benchmarks/DXGI.md).

---

## 1. Backends de presentación

Todos los backends renderizan con **Direct3D 11** y se seleccionan en **Ajustes → Pantalla → Backend de presentación**. El cambio se aplica mediante un reinicio controlado del cliente y está bloqueado durante gameplay o preparación de mapas.

| Orden en UI | Enum (`settings.json`) | Modos `Windowed` y `Borderless` | Modo `ExclusiveFullscreen` |
|---|---|---|---|
| **1. Flip Model (recomendado)** | `FlipModel = 1` *(predeterminado en nuevas instalaciones)* | `SwapEffect.FlipDiscard`, `3` buffers, `AllowTearing` (si el adaptador lo soporta), `MaxFrameLatency = 2` sin VSync / `1` con VSync. | `SwapEffect.FlipDiscard`, `3` buffers, `AllowModeSwitch` (sin `AllowTearing`), `MaxFrameLatency = 2` sin VSync / `1` con VSync. |
| **2. Hybrid DXGI** | `HybridDxgi = 0` *(conserva configuraciones previas `0`)* | Igual que `FlipModel`. | Backend nativo de MonoGame (`Sequential`, `2` buffers, `AllowModeSwitch`, `MaxFrameLatency = 1`). |
| **3. Legacy DXGI** | `LegacyDxgi = 2` | Backend nativo de MonoGame (`Sequential`, `2` buffers, `MaxFrameLatency = 1`). | Backend nativo de MonoGame (`Sequential`, `2` buffers, `MaxFrameLatency = 1`). |

### Compatibilidad de configuración y overrides CLI
- **Migración no destructiva:** los valores enteros serializados (`0 = HybridDxgi`, `1 = FlipModel`, `2 = LegacyDxgi`) se preservan intactos para no sobrescribir elecciones explícitas de versiones anteriores; las instalaciones nuevas o `settings.json` sin el campo arrancan en `FlipModel`.
- **Prioridad de argumentos CLI (overrides temporales de sesión que no modifican `settings.json`):**
  1. `--legacy-dxgi` → fuerza `LegacyDxgi`.
  2. `--experimental-exclusive-flip` → fuerza `FlipModel` (mantenido como alias compatible).
  3. Preferencia persistida en `settings.json`.
- **Diagnóstico detallado (`--dxgi-diag`):** desactivado por defecto para evitar sobrecarga de registro durante gameplay normal; al pasar `--dxgi-diag` registra identificador de transición, hilo propietario, generación del SwapChain (`Gen`), profundidad de reentrada y cambios de `DxgiLifecycleState`.
- **Nota sobre `Legacy DXGI`:** en algunos equipos y modos de ventana puede reportar un mayor número de FPS por operar mediante composición por copia (`Composed: Copy with GPU GDI`), sin traducirse necesariamente en menor latencia de presentación ni mayor fluidez visible.

---

## 2. Ciclo de vida, buffers y optimización por frame

- **Configuración de buffers y latencia de cola:** cuando `FlipDiscard` está activo, Nullscent usa `BufferCount = 3` y configura `IDXGIDevice1.MaximumFrameLatency = 2` sin VSync (`1` con VSync activo, en modo nativo `Sequential` o en `LegacyDxgi`).
- **Revinculación tras `Present()`:** en DXGI Flip Model, `Present()` desvincula los render targets del `OutputMerger`. `DxgiFlipPresentation.RebindBackBuffer()` llama a `_context.OutputMerger.SetTargets(_depthStencilView, _renderTargetView)` (sobrecarga directa sin `params[]`, cero asignaciones gestionadas) antes de dibujar al backbuffer.
- **Sin boxing por frame en `TryPresent()`:** la comprobación de `GraphicsDevice._currentRenderTargetCount` usa un delegado compilado una sola vez con `Expression.Lambda<Func<GraphicsDevice, int>>` (`0 B/call`, con fallback automático a `FieldInfo.GetValue` si la compilación no estuviera disponible).
- **Métricas públicas de MonoGame:** `TryPresent()` reinicia métricas mediante `graphicsDevice.Metrics = default` sin reflejar campos internos de métricas.

---

## 3. Recuperación ante fallos y seguridad en transiciones

- **Transiciones serializadas (`DisplayModeController`):** evita resets redundantes o transiciones simultáneas mientras Windows procesa eventos de redimensionamiento, revalida foco y minimización justo al finalizar el fundido (`FadeOut`) antes de invocar DXGI (preservando siempre la solicitud más reciente del usuario), exige lectura y validación real del `SwapChain` DXGI distinguiendo `Windowed`, `Borderless` y `ExclusiveFullscreen` antes de persistir cambios, y conserva un modo de ventana funcional cuando DXGI rechaza una operación.
- **Guardia anti crash-loop (`PresentationBackendPolicy`):** si un arranque con `FlipModel` se interrumpe antes de presentar el primer frame (marcador `presentation_exclusive_flip_boot.pending` en `Cache`, limpiado únicamente tras un `EndDraw()` exitoso sin `DeviceLost`), la siguiente sesión degrada automáticamente a `HybridDxgi` y notifica al usuario mediante `ClientNotifications`.
- **Rollback atómico en creación/transición:** si `CreateSwapChain` o `SetFullscreenState` fallan (p. ej. `DXGI_ERROR_NOT_CURRENTLY_AVAILABLE` / `0x887A0022` por pérdida de foco o `E_ACCESSDENIED` / `0x80070005`), `DxgiFlipPresentation` limpia recursos parciales, restaura un `SwapChain` `Sequential` válido con `Flush()` antes de devolver el control a MonoGame y promueve a `DeviceLost` si incluso la restauración falla.
- **Clasificación de errores de `Present()`:**
  - `DXGI_STATUS_OCCLUDED` (`0x087A0001`): tratado como benigno.
  - Pérdida de dispositivo D3D11 (`DXGI_ERROR_DEVICE_REMOVED`, `DXGI_ERROR_DEVICE_RESET`, `DXGI_ERROR_DEVICE_HUNG`, etc.): desactiva `FlipDiscard` para la sesión, registra `DeviceRemovedReason`, omite `base.EndDraw()` y notifica al usuario una sola vez.
  - Errores recuperables del SwapChain: reemplazan atómicamente el `SwapChain` `FlipDiscard` por un `Sequential` limpio (`FallbackToSequentialAfterPresentError`) antes de delegar la presentación a MonoGame, evitando dejar `FlipDiscard` huérfano sin `RebindBackBuffer()` ni `DetachBeforeReset()`.
- **Recuperación in-place de `ExclusiveFullscreen` tras oclusión/eyección DWM:** si Windows expulsa temporalmente el SwapChain exclusivo (p. ej. al pulsar `Alt+Tab` o invocar overlays del sistema), `DisplayModeController` y `DxgiFlipPresentation` restauran el modo exclusivo en su sitio al recuperar el foco, **sin cambiar automáticamente** el modo de pantalla elegido por el usuario a `Borderless` ni `Windowed`.
- **Recuperación de `_switchingFullScreen` en WinForms:** protege los eventos de redimensionamiento, maximización y restauración tras un intento fallido de entrar en `ExclusiveFullscreen`.

---

## 4. Limitaciones conocidas y compatibilidad entre equipos

- **Cambio de resolución en caliente en `ExclusiveFullscreen`:** MonoGame WindowsDX 3.8.4.1 ejecuta internamente `_swapChain.ResizeBuffers(2, ...)` durante `GraphicsDevice.Reset()`, lo cual entra en conflicto con un SwapChain `FlipDiscard` de `3` buffers en modo exclusivo. Nullscent intercepta el reset en `DetachBeforeReset()` y, si la recreación exclusiva falla, cae de forma segura a `Sequential` hasta cambiar de modo o reiniciar.
- **Resoluciones no nativas (p. ej. `800×600`):** el comportamiento de `DisplayLatency` y frames descartados en `ExclusiveFullscreen` con resoluciones no nativas depende del escalado de salida del controlador/panel; en pruebas sobre Intel Iris Xe se observó mayor latencia en `800×600` que en `1280×720` o `1920×1080`.
- **Retención conocida de handles `Event` durante transiciones repetidas a `ExclusiveFullscreen`:** en pruebas controladas de 20 ciclos `Windowed <-> ExclusiveFullscreen` sobre Intel Iris Xe, se observó crecimiento lineal únicamente en objetos kernel de tipo `Event`, mientras `Section`, `Thread`, `ALPC Port` y memoria privada permanecieron estables y `IDXGIDebug.ReportLiveObjects(DETAIL | IGNORE_INTERNAL)` vía `IDXGIInfoQueue` confirmó **0** `IDXGISwapChain`, `ID3D11RenderTargetView`, `ID3D11Texture2D` o `ID3D11DepthStencilView` vivos tras `Dispose()`:
  - **Comportamiento base de MonoGame (`Legacy DXGI`, sin reemplazo de SwapChain por Nullscent):** ~`+3,0` handles `Event`/ciclo (`+74` en 20 ciclos).
  - **Coste adicional de Nullscent (`Flip Model`):** ~`+7,5` handles `Event`/ciclo (`+166` en 20 ciclos, es decir, `+4,5` handles `Event`/ciclo adicionales) debido a que MonoGame y `DxgiFlipPresentation.TryAttach()` ejecutan sendas transiciones `SetFullscreenState(true)` en cada entrada a fullscreen exclusivo.
  - En transiciones `Windowed`/`Borderless` y durante gameplay continuo no se observa crecimiento lineal de handles. Eliminar la llamada `SetFullscreenState(true)` de MonoGame requeriría desincronizar `HardwareModeSwitch`/`_depthStencilView` o modificar MonoGame, por lo que se mantiene documentado como compromiso conocido previo a la modularización del Display System.
- **Captura del sistema (`Win+Shift+S`) en `ExclusiveFullscreen`:** la herramienta de recortes de Windows no puede capturar directamente una superficie Direct3D 11 en pantalla completa exclusiva real; al volver al juego, Nullscent recupera el renderizado in-place manteniendo el modo exclusivo. Se acepta como limitación conocida de DXGI/Windows (un sistema nativo de capturas con `F12` queda planificado para una fase futura).
- **Validación pendiente en hardware externo:** las correcciones de endurecimiento y diagnóstico de `v0.1.3-tester.11` en adelante constituyen mejoras verificadas en entorno local; el fallo nativo reportado originalmente en el equipo del tester externo no se considera cerrado definitivamente hasta confirmar reproducción/ausencia de error con `--dxgi-diag` en dicho hardware.
- **Diferencias entre iGPU y GPU dedicada:** las ganancias en throughput y latencia varían según la arquitectura de memoria, el gestor de energía del controlador y la presencia de overlays externos que puedan sacar a la ventana de `Hardware: Independent Flip`. Véase [docs/benchmarks/DXGI.md](../benchmarks/DXGI.md) para los datos medidos y pruebas pendientes.
