# Agregar opciones a Settings

El panel se construye en `Screens/SettingsOverlay.cs`, dentro de `Initialize()`. Añade cada fila después del encabezado de su categoría.

## Opción existente
El ejemplo real de Show FPS usa un interruptor:
```csharp
AddToggle("Show FPS", () => _settings.ShowFPS, value => { _settings.ShowFPS = value; _settings.Save(); });
```

`read` consulta el valor actual y `write` recibe el nuevo valor; ahí se aplica y se guarda. La fila no crea la función por sí sola.

## Tipos de fila
- `AddSection(title)`: encabezado de categoría.
- `AddToggle(name, read, write)`: interruptor booleano ON/OFF.
- `AddSlider(name, min, max, read, write, format)`: número float; `format` convierte el valor a texto.
- `AddSelector(name, options, read, write)`: lista de textos; `read` devuelve el índice y `write` recibe el índice elegido.

Para un ajuste nuevo, define el valor y su valor inicial en el modelo de ajustes; implementa dónde se aplica y asegúrate de persistirlo. Luego conecta la fila.

Mantén `read` y `format` ligeros: se consultan al dibujar. Evita lecturas de disco o trabajo pesado en ellos. Los helpers construyen las filas al inicializar el panel.

Compila y prueba la interacción y su efecto. Cierra y vuelve a abrir el juego para comprobar la persistencia; prueba extremos de sliders e índices de selectores.
