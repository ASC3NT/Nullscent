# Agregar opciones a Settings

Los colores de la interfaz se definen en [la guía de paleta](UI_PALETTE.md). Usa los roles existentes para los controles nuevos.

Las filas están en `Nullscent/Screens/SettingsOverlay.Sections.cs`, agrupadas en métodos por categoría. Añade cada fila al método correspondiente.
El orden de las categorías se define en `Initialize()` de `SettingsOverlay.cs`. Para una categoría nueva, crea un método con `AddSection("NOMBRE")` y sus filas, y llámalo allí antes de inicializar el estado de entrada.
La biblioteca de osu!stable debe permanecer siempre como primera categoría; Display va después.

## Opción existente
El ejemplo real de Show FPS usa un interruptor:
```csharp
AddToggle("Mostrar FPS", () => _settings.ShowFPS, value => { _settings.ShowFPS = value; _settings.Save(); });
```

`read` consulta el valor actual y `write` recibe el nuevo valor; ahí se aplica y se guarda. La fila no crea la función por sí sola.

## Tipos de fila
- `AddSection(title, tabLabel?)`: encabezado de categoría; `tabLabel` opcional define la etiqueta corta de la pestaña inferior.
- `AddToggle(name, read, write)`: interruptor booleano ON/OFF.
- `AddSlider(name, min, max, read, write, format, persistsInSettings = true)`: número float; `format` convierte el valor a texto. Usa `persistsInSettings: false` para sliders que no guardan en `settings.json` (como la escala tipográfica del tema).
- `AddSelector(name, options, read, write)`: lista de textos; `read` devuelve el índice y `write` recibe el índice elegido.

Para un ajuste nuevo, define el valor y su valor inicial en el modelo de ajustes; implementa dónde se aplica y asegúrate de persistirlo. Luego conecta la fila.

Mantén `read` y `format` ligeros: se consultan al dibujar. Evita lecturas de disco o trabajo pesado en ellos. Los helpers construyen las filas al inicializar el panel.

Compila y prueba la interacción y su efecto. Cierra y vuelve a abrir el juego para comprobar la persistencia; prueba extremos de sliders e índices de selectores.
