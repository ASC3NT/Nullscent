# Verificación y rendimiento — cómo reproducir

## Protocolo de fase (PowerShell, raíz del repo)

El juego del usuario se mantuvo abierto. El log de Program.cs se trunca al arrancar. Nunca ejecutar las pruebas sobre su bin activo; usar salidas nuevas. El banco crea su propia configuración y escribe PNG en su salida. La suite se invoca en Debug (no confundir con dotnet test). En una copia nueva restaurar dependencias con el build normal.

```powershell
$ErrorActionPreference = 'Stop'
$out = Join-Path $env:TEMP ("ns-ui-" + [guid]::NewGuid())
dotnet build Nullscent -c Debug -o "$out/debug"
if ($LASTEXITCODE) { throw "Debug" }
Push-Location "$out/debug"
try {
    dotnet Nullscent.dll --skin-tests
    if ($LASTEXITCODE) { throw "Suite" }
} finally { Pop-Location }
dotnet build Nullscent -c Release -o "$out/release"
if ($LASTEXITCODE) { throw "Release" }
dotnet build tools/UiBench -c Release -o "$out/bench"
if ($LASTEXITCODE) { throw "Banco" }
dotnet "$out/bench/UiBench.dll" 800 600
if ($LASTEXITCODE) { throw "800x600" }
dotnet "$out/bench/UiBench.dll" 1360 768
if ($LASTEXITCODE) { throw "1360x768" }
git diff --check
git status -sb
```

Verificar que salen DOS líneas BENCH por resolución y revisar las capturas. El banco abre ventana: evitar cambiar foco, mover el ratón o usar el teclado. No confundir ventana inactiva con una muestra válida. No repetir compilaciones sobre la misma carpeta de medición si se quiere conservar evidencia.

Referencia limpia sin cambiar la rama actual: crear una carpeta nueva en TEMP, `git archive --format=zip -o "$out/base.zip" 98043f3`, `Expand-Archive -LiteralPath "$out/base.zip" -DestinationPath "$out/base"`, compilar desde esa raíz el banco en otra carpeta nueva. Si se amplía el harness comparar **el mismo harness** entre referencia y candidato. Alternar A-B-B-A, registrar valores individuales, no elegir solo el mejor. Misma resolución, VSync, estado activo, alimentación, temperatura, programas y driver. Revisar CPU Update/Draw y Present, GC y picos por separado (Core/PerformanceMonitor.cs y Game1.cs). En el banco actual solo Draw y asignación del hilo: no mide GPU aislada, FPS completos, audio, input o tiempos de carga.

## Información recopilada antes de migrar

Hardware detectado entonces: i5-1135G7, Intel Iris Xe integrada, 4+8 GB a 3200, pantalla 1920×1080 a 120 Hz. Configuración observada: sin límite, VSync off, MyPcSucks activo. El usuario informó estas **medias aproximadas**, no capturas controladas, versión de compilación no confirmada:

|Resolución|Menú|Song Select|Gameplay skin nativa|Song Select + Ajustes|
|---|---:|---:|---:|---:|
|1360×768|1600|1000–1100|2100–2300|950|
|1920×1080|1100–1200|600|1000–1200|500|

La caída al duplicar píxeles justifica comprobar ancho de banda y GPU, no prueba que la GPU sea el límite. No usar estimaciones anteriores de FPS como objetivos. En menús investigar empeoramiento sostenido >5 %; en gameplay aspirar a ninguna regresión medible. Picos, latencia y rendimiento en equipos lentos importan más que máximos.

Microbenchmark anterior, Release, cinco rondas tras calentar, doce sets con seis dificultades. Medianas por doce: UiPalette.Row 0,441 µs / 0 B; MaxStarsAt 1,659 µs / 1536 B; máximo + formato 3,755 µs / 1920 B; lectura de etiqueta ya preparada 0,044 µs / 0 B. La última cifra no incluye invalidación o escritura de caché. No equivale a una ganancia medida en pantalla ni demuestra una causa de tirones.

## Qué se ejecutó en este checkpoint

- 2ead644: comparación de los 16 blobs, checkout separado del índice, Debug y suite. f832fbd: Debug, suite y Release. 98043f3: build Release del banco y ejecuciones a 1360×768 y 800×600. Línea base detallada en [UI_DESIGN.md](../../UI_DESIGN.md).
- c627a34, 0783122 y 7b3a457: Debug, --skin-tests, Release, banco Release. Sin errores ni advertencias de compilación en las ejecuciones finales. Incluye regresiones de skin, barra de precisión, estrellas, SV, 5768 paletas, flujo de menú y biblioteca sintética de 10 000 charts. No sustituye pruebas reales de HDD. Se añadieron aserciones de animación por dt, escala, densidad, captura del frame modal, slider, dropdown y scrollbar.
- Inspección visual a 800×600: Ajustes antes y después de migrar controles y menú tras migración. No dar por comprobada cada combinación de resolución y tema. El banco alterna Main Menu y Main Menu con Ajustes, **no Song Select con Ajustes**.
- Una pasada a 800 dio 0,1962 ms p50 de Ajustes frente a 0,1338 inicial. Se frenó el avance, repitió A-B-B-A: Ajustes 0,1341 / 0,1341 / 0,1367 / 0,1394. Otra pasada 0,1804. A 1360 se observaron también 0,2983 y 0,3111 frente a 0,2830 y 0,2855. Se reutilizó UiContext una vez por Draw y se retiró FitText para valores cortos del toggle; verificar al exponer escala. No atribuir toda la variación a ese cambio.

Última comparación 1360×768 A-B-B-A con el juego del usuario abierto. Cada celda: ms p50 / p99; bytes p50 (p99 igual). A = banco previo, B = 7b3a457.

|Ejecución|Menú|Ajustes|
|---|---|---|
|A1|0,0911 / 0,2769; 144|0,2720 / 0,5150; 248|
|B1|0,0863 / 0,3564; 24|0,2684 / 0,4981; 64|
|B2|0,0626 / 0,2208; 80|0,1943 / 0,4968; 120|
|A2|0,0913 / 0,2777; 144|0,2891 / 0,5331; 248|

Menos bytes observados y sin subida sostenida de mediana en esta serie; el p99 del menú B1 fue peor. Pocas pasadas y variaciones de estado: no declarar mejora universal. Repetir con foco y energía controlados si preocupa. No se recompiló la distribución del escritorio.

## Matriz manual pendiente

- Ventana 800×600 y 1024×768, 1360/1366×768, 1440×1080, 1920×1080, 2560×1440 y ultrawide cuando sea posible. Cambiar ventana/sin bordes/exclusivo, Alt+Tab, DPI. Comprobar cursor y rectángulos antes y después del cambio.
- Ajustes con Ctrl+O desde menú, selector y gameplay. Probar clic fuera, Escape una vez, cierre, rueda, pestañas, lista de skins larga, primer/último elemento, arrastre fuera, pérdida de foco, reinicio y teclas 4K–7K. Sin doble acción ni escrituras por muestra.
- Selector con y sin ratings, filtros combinados, navegación rápida, medios distintos por dificultad, teclado con ratón quieto, rueda sin activar, scroll durante actualizaciones y Mods. Probar preview cancelada y transiciones.
- Gameplay nativo y skin externa, 4K/7K, LN densas, SV, ambos sentidos, Auto, pausa, retry y resultados. Comprobar que no reanuda importaciones durante partida ni modifica récords de Auto. Medir estabilidad prolongada en lo posible. Si no hay equipo o sesión manual, indicarlo sin inventar resultados.
- Tema claro, oscuro, grises y acento extremo, cada densidad, fuentes 90/100/110 %, movimiento reducido. Comprobar contraste real sobre fondos, lectura de etiquetas, foco distinguible sin color, cancelación, persistencia, JSON inválido y archivos existentes.
