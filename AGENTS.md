# Nullscent — instrucciones de trabajo

Responde al usuario en español. Es un cliente de práctica de osu!mania, C# / MonoGame WindowsDX. Prima la estabilidad temporal del gameplay sobre los efectos de interfaz. El usuario quiere mejoras globales, pequeñas, medibles y reversibles, no una réplica de osu! ni una reescritura.

## Inicio de sesión
1. Consulta [README](README.md) y, si trabajas en skins, [Skinning](Nullscent/Skinning.md). Verifica el estado actual en el código.
2. En PowerShell, desde la raíz, ejecuta `git status -sb`, `git log -12 --oneline`, `git diff --stat` y `git diff --cached --stat`. Separa tus cambios de los ajenos y respeta la rama activa.

## Reglas del usuario
- Un cambio funcional coherente por commit local, con Debug, Release, suite y comprobaciones dirigidas antes de confirmar. Añade rutas explícitas, revisa `git diff --cached --check` y el diff. Si falla un criterio, investiga y corrige antes de acumular fases. En cada hito registra evidencia, límites, decisiones y alternativas descartadas. Mantén compilable la historia al revertir fases en orden inverso.
- No publicar, fusionar, empaquetar una release ni cambiar versión sin nueva instrucción. Nada de reset duro, clean, staging global ni sobrescribir cambios de terceros.
- osu!stable es estrictamente de solo lectura: no copiar ni duplicar mapas o skins, no exportar temas allí. Preserva recursos del usuario, logs, capturas, configuración y puntuaciones. No subas datos privados. Sin condiciones por nombre de skin/paquete/mapa.
- El juego del usuario puede estar reproduciendo música. Prefiere salidas temporales, no su carpeta bin. Tiene autorizada la interrupción si realmente es necesaria; no mates procesos ajenos. El arranque de Program.cs trunca nullscent_log.txt en la carpeta de salida.
- Mantén la identidad verde oscura por defecto. En Ajustes usa español salvo nombres propios y términos técnicos. No tiñas imágenes de skins ni cambies timing, SV, Auto, puntuación o audio por una modificación visual.
- Distingue pruebas reales, estimaciones, pruebas sintéticas y aceptación manual. No afirmes que mejoraron los FPS por un microbenchmark.

## Interfaz y pruebas
- Menú, Ajustes y selector comparten `UiTheme.Current`. Captura `Game1.Ui` una vez por dibujo. Usa los roles de contraste de UiPalette y la misma geometría para dibujo y clic. Separa foco, selección y reproducción.
- Añade filas en `Screens/SettingsOverlay.Sections.cs`. Conserva Biblioteca y Pantalla primero. Evita E/S en lectura, formato y arrastre. Guarda al terminar. Usa ThemeManager para Apariencia y respeta la cancelación de la vista previa.
- Desde la raíz, compila con `dotnet build Nullscent -c Debug -o "$out/debug"` y repite con Release en otra salida. Usa una carpeta nueva en TEMP para `$out`. Desde la salida Debug ejecuta `dotnet Nullscent.dll --skin-tests`.
- Para medir la interfaz, compila `tools/UiBench` en Release y ejecuta `dotnet UiBench.dll 1360 768` desde su salida, también con `--song-select` y a 800×600. Compara versiones alternadas en el mismo equipo.

## Relevo
En `feature/ui-design-system` ya se integraron temas y Apariencia (`854b8b8`). El último cambio funcional (`3e4d70c`) conserva la altura lógica de las texturas repetidas de LN. Falta validar visualmente el extremo final de LN con skins externas, ambos sentidos y SV, y comprobar temas, escala 90–110 %, Ctrl+O, Escape y puntero al alternar ventana y pantalla completa en 4:3 y 16:9. Actualiza esta sección cuando cambie el estado funcional.
