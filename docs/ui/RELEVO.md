# Relevo — 22 de diciembre de 2026

**Bloques del Design System completados en `feature/ui-design-system`.** Último código funcional verificado: `854b8b8`, rama local `feature/ui-design-system`. No hay push, merge ni nueva distribución. Proyecto en `C:\Users\Alguien\source\repos\Nullscent`. Este relevo no requiere acceso a conversaciones, temporales ni servicios externos.

## Qué quiere conseguir el usuario

Nullscent es un Practice Client de osu!mania. El verde no es el objetivo final: se busca que construir pantallas sea componer piezas ya probadas, poder cambiar estilo sin reescribir comportamiento y mantener el juego ligero en equipos modestos. Se aprobó el plan de sistema nativo con personalización, no un rediseño arbitrario del gameplay. El usuario pidió pausar por cuota para pasar a Gemini. Condiciones: preservar pendientes, medir antes, commits funcionales, no tolerar regresiones silenciosas y explicar el porqué de cada decisión.

## Historia que importa (antiguo → nuevo)

| Commit | Qué dejó |
|---|---|
|d9bc884|Versión 0.1.2-alpha. No tocar la entrega de escritorio.|
|08c600d|Indexación rápida, búsqueda, medios por dificultad, Unicode y SV. No reabrir estos cambios por el diseño.|
|4fedd82|Compatibilidad 800×600 y 4:3. Evitar volver a imponer un lienzo 16:9.|
|95f98fd, 3946f61, a397558|Skydive: Ajustes por categorías, guía, Biblioteca y Pantalla primero.|
|c92c7d4|Último commit previo en main: jerarquía del menú. main estaba seis commits por delante de origin/main.|
|2ead644|Mudanza previa de 16 fuentes Skin → SkinSystem, mismos blobs, sin cambios de contenido. Se probó la instantánea del índice aparte.|
|f832fbd|Captura separada del trabajo visual preexistente: menú izquierdo y pista decorativa, ajustes en español y accesos de sección, paleta accesible, consumidoras, pruebas. Es la referencia funcional antes de la nueva arquitectura.|
|98043f3|Añade banco y línea base sin cambiar juego. Usar como referencia ejecutable.|
|c627a34|Composición inmutable, tipos de valor, métricas, escala, movimiento, layout, contexto, consumo de modal y tests.|
|0783122|Controles inmediatos y primera migración de Ajustes.|
|7b3a457|Menú principal, números de botones precalculados, un contexto por dibujo de Ajustes, revisión de costes.|
|f3e3ed6|Documentación de relevo inicial de Codex.|
|c66f5d1|Banco sintético aislado de Song Select (10 000 sets Unicode, ratings mixtos, foco distinto de selección) y línea base en `tools/UiBench`.|
|896e447|Migración de Song Select al Design System (`UiContext`, `UiCard`, `UiButton`, `Metrics.CardHeight`, `Motion.Blend`, `UiType`), `BeatmapSet.MaxStarsAt` sin asignaciones, pruebas y comparación A-B-B-A.|
|668b331|Registro de validación A-B-B-A de Song Select y relevo intermedio.|
|4dde500|Serializador y gestor de temas (`ThemeSerializer`, `ThemeManager`) con esquema v1, validación única en `UiTheme.Validate`, bloqueo de escritura en `osu!stable`, preservación de archivos corruptos y `ThemeSelfTests`.|
|854b8b8|Carga de tema activo en arranque (`Game1`), metadatos de pestaña en `SettingsOverlay` y sección `Apariencia` (presets oscuro/claro/pizarra, acentos, densidad, escala 90–110 %, movimiento reducido, vista previa con cancelación al cerrar, persistencia e importar/exportar).|

**No versionados intencionadamente:** archivo raíz llamado `.png`, zip personal en `Nullscent/Skin/` y `Nullscent_Architecture_Dossier_2026-10-14.md`. No borrar ni añadir. La carpeta Skin restante no significa que falten las fuentes. Revisar de nuevo si aparecen otros archivos. El proceso Debug ya abierto era el del usuario y no se cerró. No está ejecutando automáticamente los cambios compilados en TEMP.

## Lectura dirigida

1. [PLAN.md](PLAN.md): contratos de componentes, fases, riesgos, propuesta de implementación.
2. [VALIDACION.md](VALIDACION.md): comandos, cifras, limitaciones y matriz de aceptación. [UI_DESIGN.md](../../UI_DESIGN.md) contiene el registro inicial.
3. [UI_PALETTE.md](../../UI_PALETTE.md) y [SETTINGS_GUIDE.md](../../SETTINGS_GUIDE.md). Consultar código actual si una explicación histórica quedó corta.
4. [Borrador de temas](BORRADOR_TEMAS.md) solo al llegar a persistencia. No compila como parte del proyecto.

## Estado y alcance exacto

- **Completado y verificado con pruebas deterministas y banco sintético**:
  - Primitivas inmutables (`UiPalette`, `UiTheme`, `UiTypography`, `UiMetrics`, `UiMotion`, `UiLayout`, `UiContext`, `UiControls`).
  - Migración de `MainMenuScreen`, `SettingsOverlay` y `SongSelectScreen` al Design System (con reducción medida del 33–70 % de asignaciones por frame en `SongSelectScreen.Draw`).
  - Sistema de temas (`ThemeSerializer`, `ThemeManager`, `ThemeSelfTests`), carga en arranque con preservación de archivos corruptos, actualización automática del cursor de reserva (`MenuCursor`) y sección `Apariencia` en Ajustes con vista previa reversible, persistencia atómica e importación/exportación segura.
- **Pendiente de aceptación manual**:
  - Revisar manualmente la matriz de [VALIDACION.md](VALIDACION.md): resoluciones 800×600–2560×1440, modos de ventana, `Ctrl+O` desde gameplay/selector, tema claro/oscuro/escala 110 % en uso real, diálogos de importar/exportar y estabilidad prolongada con biblioteca real.
  - Decidir cuándo fusionar `feature/ui-design-system` en `main` y cuándo empaquetar una nueva release (no hacerlo sin nueva instrucción explícita).

## Siguiente sesión sugerida

Ejecutar la verificación manual de la matriz de [VALIDACION.md](VALIDACION.md) (tema claro/oscuro, escala 90–110 %, densidades, importar/exportar, Song Select real y gameplay con skin externa). Si todo queda conforme, preparar la integración en `main` cuando el usuario lo indique.
