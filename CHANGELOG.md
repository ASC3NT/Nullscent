# Cambios de Nullscent

## [0.1.2-Alpha]

### Añadido
- Perfiles Classic y Lazer. Classic usa ScoreV1, con juicio combinado y ticks de combo en las notas largas; sus récords se guardan aparte de los puntajes normalizados.
- Salto de intros y descansos, transición animada a resultados y pantalla de fallo renovada.
- Modo de pantalla completa exclusivo, resoluciones 4:3 y panel de rendimiento (F11).

### Mejorado
- Índice persistente de mapas y escaneo incremental, sin copiar la biblioteca de osu!stable.
- Navegación de canciones con selección conservada, carga de fondos en segundo plano y previews más ligeras.
- Captura Win32 de teclado en un hilo dedicado, reloj de gameplay interpolado y menor trabajo al cargar skins y fondos.

### Corregido
- El contador animado de combo refleja los ticks de las notas largas sin esperar al juicio de la cola.
- El mapa termina después del último objeto, sin esperar al audio sobrante.
- Se ajustaron el scroll con DT/HT, los receptores legacy y la recuperación ante fallos al cambiar el modo de pantalla.

## [0.1.1-Alpha]

### Añadido
- Progreso visible, tiempo transcurrido y estimación del tiempo restante al cargar bibliotecas grandes de mapas.
- Acceso de solo lectura a mapas y skins de osu!stable desde sus carpetas originales, sin copiarlos a Nullscent.
- Notificaciones de la aplicación y registro local de errores graves.

### Mejorado
- Preparación asíncrona de bibliotecas y mapas para reducir trabajo durante el gameplay.
- Navegación, respuesta de controles, escalado de ventana y límites de FPS.
- Volumen inicial más bajo y flujo de entrada a gameplay con tiempo de preparación.

### Corregido
- Guardado de récords manuales y exclusión de resultados Auto de los récords.
- Comportamiento de menús y selección al cambiar resolución o volver de configuración.
