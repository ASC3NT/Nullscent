# Sistema de interfaz de Nullscent

## Línea base f832fbd

Windows, .NET SDK 10.0.404, net8.0-windows, Release sin límite, ventana, MyPcSucks. Proceso Debug del usuario abierto. Desde la raíz, compilar en una salida nueva:

```powershell
$out = Join-Path $env:TEMP ("ui-" + [guid]::NewGuid())
dotnet build tools/UiBench -c Release -o $out
dotnet "$out/UiBench.dll" 1360 768
dotnet "$out/UiBench.dll" 800 600
dotnet build Nullscent -c Debug -o "$out/test"
dotnet "$out/test/Nullscent.dll" --skin-tests
```

Para repetir la referencia usar el commit del banco previo a la migración. No interactuar con la ventana. El banco guarda capturas en su salida y mide 1200 llamadas a Game1.Draw por pantalla tras 1 s de preparación. Tiempo de pared del hilo (puede incluir espera del driver), sin Update, Present ni lectura de capturas. Los bytes corresponden al hilo actual. No equivale a FPS ni a latencia. Repetir ante ruido, no aceptar una subida sostenida >5 % de mediana sin investigar ni ignorar picos o asignaciones nuevas.

|Referencia|ms p50 / p99|bytes p50 / p99|
|---|---|---|
|1360 menú|0,0968 / 0,2920|144 / 144|
|1360 ajustes|0,2041 / 0,4740|248 / 248|
|800 menú|0,0607 / 0,1115|144 / 144|
|800 ajustes|0,1338 / 0,2342|248 / 248|

Antes: suite determinista completa correcta, incluidas 5768 paletas y biblioteca sintética de 10 000 mapas. En 800×600 se ven nueve filas y seis accesos, Biblioteca y Pantalla primero. Preservar Escape modal, arrastre con guardado al soltar, navegación sin seleccionar y render de filas visibles. Las medias comunicadas por el jugador no son mediciones de este banco. Comprobar por separado el juego real, cambio de modo de pantalla y bibliotecas del usuario.

## Decisión: composición mínima
Un único tema inmutable evita valores parciales al cambiar de paleta. Contexto y métricas son tipos de valor, sin árbol retenido ni reflexión por fotograma. No se duplica la conversión del puntero de Game1. Se conserva el consumo de entrada durante el cierre modal. El escalado usa el viewport interno, no vuelve a aplicar DPI. Banco 800: 0,0631 / 0,1328 ms p50, sin aumento de bytes.

## Controles y Ajustes
Se comparten operaciones de dibujo y geometría en vez de crear un objeto por elemento. El dueño de cada pantalla conserva las acciones, el arrastre y el guardado al finalizar. Los desplegables abren arriba si falta espacio. Sin búsquedas con clausura por Draw. Banco 800: Ajustes 0,1380 ms p50, 160 B. Pruebas: extremos de slider, última fila, apertura inversa y límites de clic.

## Menú principal y seguimiento de rendimiento
Se conserva ButtonBounds para ratón y dibujo. UiAnimation guarda progreso; el número se forma al inicializar, no por fotograma. El movimiento reducido detiene partículas y notas decorativas. Ajustes toma un contexto por dibujo y no vuelve a medir etiquetas fijas del interruptor. Se prefirió esto a cachear una fuente global obsoleta. Revisar etiquetas al 110 % antes de exponer esa opción. La comparación alternada y sus límites están en docs/ui/RELEVO.md.
