# Paleta de la interfaz de Nullscent

Para cambiar la identidad visual, edita `UiPalette.Default` en [UiPalette.cs](Nullscent/Ui/DesignSystem/UiPalette.cs) y recompila. No hace falta editar ninguna pantalla ni la configuración del jugador.

| Base | Uso |
| --- | --- |
| `accent` | Color principal. Por defecto, verde #3CBE82. |
| `canvas` | Fondo principal, con `CanvasText` y `CanvasAccent` propios. |
| `panel` | Base de tarjetas y controles. Determina la polaridad del texto. |

Para probar azul cambia solo `accent: new Color(85, 168, 255)`. Para sustituir la instancia sin reiniciar, llama desde el hilo del juego entre fotogramas:

```csharp
UiPalette.Apply(new UiPalette(new Color(60, 190, 130), new Color(240, 244, 250), Color.White));
```

La sustitución no guarda preferencias ni añade un selector en Ajustes. Consulta `Current` al dibujar en lugar de almacenar colores de la instancia anterior.

## Contrato de contraste

Las tres entradas deben ser opacas. `BrandAccent` conserva el RGB original para decoración. Usa `AccentText` para etiquetas, no `BrandAccent`. Sobre `Panel`, `Bar`, `Dialog`, `Control`, `Track` y las filas se exige 4,5:1 para los textos de panel y 3:1 para `Outline`. El par `OnAccent` / `Accent` se verifica aparte.

Los contrastes de negro y blanco contra el mismo fondo multiplican 21. El mayor alcanza al menos √21 ≈ 4,58. El constructor conserva un extremo válido y solo lo sustituye por colores RGB cuantizados que pasan la prueba. Para cubrir las interpolaciones se limita el extremo de cada canal de las superficies según la polaridad elegida. Como la luminancia aumenta con cada canal, el extremo conjunto acota el peor caso. En grises medios pueden coincidir varios tonos: no uses solo el color para marcar el foco.

No se garantiza el resultado tras aplicar alfa, imágenes, efectos o tintes de skins. El tema claro de los menús no implica que el HUD y las pantallas con fondos propios cambien de tema.

## Cómo elegir un color

- Botón activo: fondo `Accent` y texto `OnAccent`. No supongas que el blanco contrasta sobre el acento.
- Contenido: `Text`, `Secondary` y `Muted`. Evita reducir el alfa para atenuar etiquetas sobre imágenes.
- Filas interactivas: `var row = UiPalette.Current.Row(selected, hover, focus);`. Usa `Fill`, `Title` y `Border`. Los progresos van de 0 a 1. El foco indica navegación y no cambia la selección. Añade una marca lateral para no depender solo del color.
- Avisos y datos: `Warning`, `Error` y `Rating` mantienen su significado aunque cambie el acento. No tiñas texturas de skins, notas, juicios, rangos o indicadores de rendimiento con la marca.
- Si necesitas otro rol, derívalo en el constructor, no en el bucle de dibujo. El blanco que multiplica una textura sin teñirla no es un color de tema.

## Comprobación

Ejecuta `dotnet run --project Nullscent -- --skin-tests` en Debug (el proceso reinicia su registro). Las pruebas de menú verifican contraste de texto y estados combinados. Inspecciona también el selector sobre imágenes claras y oscuras, Ajustes, Mods y pausa sin skin en 800×600 y pantalla ancha. El contraste de colores planos no garantiza el de las transparencias o animaciones.
