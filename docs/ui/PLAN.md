# Plan técnico y decisiones

## Por qué existe este sistema

Los fallos anteriores incluían zonas de clic desalineadas después de cambiar resolución, Escape que cerraba dos pantallas, sliders que guardaban demasiado a menudo, navegación que reiniciaba audio y diferencias de color entre hover, foco y selección. Las capturas del selector mostraban filas moradas mientras la selección era verde. Se pidió resolver las causas, no sustituir RGB sueltos. Biblioteca grande, skins externas y hardware con GPU integrada hacen especialmente costosos el trabajo por objeto, lecturas de disco y pasadas de pantalla completa.

## Arquitectura que ya existe

Rutas relativas a Nullscent/. Todos los tipos nuevos se declaran en namespace Nullscent; la carpeta física es Ui, no confundir con el namespace histórico Nullscent.UI.

| Ruta | Contrato y razón |
|---|---|
|Ui/DesignSystem/UiPalette.cs|BrandAccent conserva el RGB, Accent y AccentText son accesibles, OnAccent para botones sólidos. Exige opacidad, sanitiza NaN. Texto ≥4,5:1 y Outline ≥3:1 en las superficies definidas, no sobre cualquier composición. No hay cálculo de contraste por fila.|
|Ui/DesignSystem/UiTheme.cs|Record inmutable, Default/Current/Apply. UiPalette.Current consulta UiTheme.Current.Colors, no mantener dos estados ni llamar UiPalette.Apply desde UiTheme.Apply: produciría recursión. Validación central de nombre, densidad, escala 0,9–1,1 y colores.|
|Ui/DesignSystem/UiTypography.cs|UiType y Size. Usar ui.Use antes de medir/dibujar. TrueTypeFontRenderer sigue gestionando glifos, TTC, fallback Unicode, FitText y caché. No escalar globalmente su SetFontSize: también lo usa gameplay.|
|Ui/DesignSystem/UiMetrics.cs|Densidad Compact/Normal/Comfortable. Filas de Ajustes 40/44/48, tarjetas 56/60/64 (aún sin conectar al selector), separación del menú 84/88/92. No confundir densidad y tamaño de fuente.|
|Ui/DesignSystem/UiMotion.cs|Interpolación exponencial por segundos; reducido salta a destino. UiAnimation almacena progreso por elemento. No cambiar tiempo musical ni reloj de input.|
|Ui/Layout/UiLayout.cs|UiScale.Menu y Compact, UiLayout.Cell reparte por extremos sin errores acumulados; VisibleRows respeta encabezado y pie. Usar tamaño lógico del juego, no resolución del escritorio.|
|Ui/DesignSystem/UiContext.cs y Game1.cs|Game1.Ui devuelve un contexto por valor (tema, escala, fuente). Capturarlo una vez por Draw. UiInputRouter.Consumed conserva el frame que abre o cierra Ajustes; Pressed detecta flancos. No es un árbol completo de eventos. Game1 ya transforma puntero y controla modales.|
|Ui/Components/UiControls.cs|UiButton, UiToggle, UiSlider, UiDropdown, UiScrollbar y UiCard agrupados por ser pequeños. Controles inmediatos sin registrar eventos ni asignar objetos por frame. El propietario conserva valor, acciones, selección y arrastre. Dropdown comparte apertura y hit test; Scrollbar calcula thumb, no implementa por sí solo arrastre. UiCard está preparado, no conectado aún.|
|Screens/SettingsOverlay.cs y .Sections.cs|Panel 520, rueda, seis atajos, pestañas derivadas de encabezados, selectores, remapeo 4K–7K. ApplySlider actualiza y FinishDrag guarda. La resolución se reconoce por referencia, no por etiqueta. No reintroducir lógica que compare textos traducidos.|
|Screens/MainMenuScreen.cs|Botones izquierdos, ButtonBounds compartido entre hit test y dibujo, pista 4K puramente decorativa. Animación independiente de FPS. El mouse quieto no debe robar el foco al teclado.|

### Alternativas descartadas

- No añadir osu!framework, un motor de estilos, árbol visual retenido ni reflection en Draw. MonoGame + SpriteBatch ya resuelve el dibujo; el riesgo es insertar trabajo en rutas calientes. Usar composición por valores y helpers puros. Referencia local opcional de solo lectura: C:\Users\Alguien\source\repos\osu\osu.
- No crear 10 000 controles, fuentes o animaciones vivas. No invalidar toda la biblioteca al cambiar tema. Medir antes de cachear y conservar una invalidación explícita. No cachear paletas o fuentes en estáticos que queden obsoletos al aplicar un tema.
- No introducir blur, bloom, render targets por componente o pasadas completas para lograr contraste. El color y las formas pueden comunicar foco. No hacer todo verde: estrellas, advertencias, errores y telemetría tienen significado propio.
- No copiar imágenes ni recolorear skins. Mantener separados texturas/animaciones de notas, LN, juicios, combo, hitsounds, cursores personalizados, fondos del beatmap y temporización. Recursos nativos de reserva sí pueden consultar la paleta. Blanco al multiplicar una textura puede ser el tinte neutro, no texto sin tematizar.

## Próximo bloque: Song Select (riesgo alto)

1. Leer Ui/SongSelectScreen.cs, Ui/SongList.cs, Ui/SongSelectMediaCache.cs, Core/MenuFlowSelfTests.cs y Game1.cs. Localizar RebuildCarouselItems, AnimateCarousel, CarouselBounds, CardAt o equivalente, FirstVisibleCard/EndVisibleCard, MaxCarouselScroll, UpdateInput, DrawBeatmapList, DrawCarouselRow, DrawSearchBar, DrawMetadataPanel y DrawModsOverlay. Verificar nombres actuales.
2. Extender tools/UiBench o crear fixture aislada con 10 000 sets sintéticos, nombres largos Unicode, sin ratings y con ratings a varios rates, múltiples dificultades y foco distinto de selección. Instanciar los datos fuera de la ventana medida. Sin biblioteca real ni audio del usuario. Separar reposo, navegación y reconstrucción. Si se usa reflexión, solo en preparación del harness, nunca por frame de producción. Registrar coste y capturas ANTES del cambio.
3. Sustituir DrawCarouselRow por UiCard.Draw compartido para sets y dificultades. Mantener el indicador de foco y el fondo de selección. Pasar contexto por dibujo y conservar construcción solo de filas visibles. No cambiar por accidente las opacidades entre SpriteBatch.Begin() y NonPremultiplied. Aplicar roles tipográficos, medir ancho restante de títulos/estrellas y comprobar encabezado, Mods y pie a 800×600.
4. Conectar Metrics.CardHeight en todos los usos de CarouselItemHeight (dibujo, hit test, arrastre, límites, foco, scroll absoluto, culling). Evitar usar const donde depende del tema. Al cambiar densidad/resolución recalcular límites y mantener ancla y selección. Unificar SmoothHighlight y scroll mediante Motion.Blend sin perder suavizado al cambiar de objetivo. ReducedMotion elimina movimiento decorativo, no el debounce de audio, la preparación del mapa o el tiempo de gracia.
5. Perfilado: BeatmapSet.MaxStarsAt usa Difficulties.Max con lambda por llamada; no recalcula el algoritmo de estrellas. Optimizar solo con evidencia. Posible bucle sin capturas que conserve nullable y conjuntos sin datos. Cachear solo etiqueta visible si se invalida por nuevo snapshot, rate/mod, dificultad o cambio de idioma; no guardar etiquetas indefinidamente por mapa. Probar cambios de rating mientras se navega.
6. Evitar que rueda o arriba/abajo activen una canción. Preservar confirmación explícita, foco, posición ante actualización del índice, búsqueda numérica/tags, archivos por dificultad, cancelación de previews y prioridad de gameplay. No reescribir indexador ni deduplicación para esta fase.
7. Comparar y confirmar antes de seguir. Si hay diferencia sostenida, aislar coste de texto, consultas de viewport, caché, GPU y asignaciones por separado.

## Bloque posterior: Themes y personalización

- Usar [BORRADOR_TEMAS.md](BORRADOR_TEMAS.md) como referencia no integrada. Ubicación prevista Ui/Themes/. Un ThemeManager por cliente, ruta local controlada independiente de settings.json y bibliotecas. Cargar antes del primer menú; si falta, usar Default; si está corrupto, preservar original, notificar y usar Default. No guardar automáticamente el fallback sobre un archivo dañado. Aplicar en hilo de juego entre frames. Evitar I/O por frame y durante juego activo.
- JSON versionado, semilla RGB opaca por rol, nombre, densidad, movimiento reducido y escala. No serializar colores derivados ni permitir ejecución, descarga o recursos externos. Importación debe validar antes de publicar. Exportación sin colisiones y escritura temporal segura. Verificar rutas, límites, UTF-8, campos ausentes/desconocidos, versión, duplicados, números no finitos y fallos de permisos. No escribir en osu!stable aunque se elija como destino.
- En Ajustes añadir Apariencia sin desplazar Biblioteca y Pantalla de los primeros puestos. Tema oscuro original, claro y personalizable, acento, densidad, escala, reducir movimiento. Previsualizar sin guardar, Aplicar persiste, Cancelar/Escape/clic fuera revierte, Restablecer y acciones de importar/exportar con feedback. Asegurar textos de accesos de sección, última fila y etiquetas al 110 %. La pestaña SKIN se abrevia hoy por cadena: preferir metadatos de sección si se extiende.
- Probar previsualización repetida, reinicio, cancelación de diálogos, error de escritura, skins sin cursor y con cursor, fuentes internacionales. Verificar que el cursor de reserva se actualice al cambiar paleta sin recrear texturas por fotograma.
- Auditoría final: completar migración de consumidores nativos restantes solo cuando aplique; no imponer tema claro al gameplay. No dar por finalizada la arquitectura por existir archivos con esos nombres. Ejemplos previos (grids, plugins, tooltips, paletas por fondo, animaciones spring) eran posibilidades, no obligaciones. Dejar guía de creación de pantalla y decisiones nuevas.
