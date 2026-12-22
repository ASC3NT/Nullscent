# Relevo para Gemini Neon Medium — 22 de diciembre de 2026

**Primer paso pendiente: medir Song Select antes de migrarlo.** No comenzar por el editor de temas. Último código verificado: `7b3a457`, rama local `feature/ui-design-system`. El commit de documentación posterior no cambia el ejecutable. No hay push, merge ni nueva distribución. Proyecto en `C:\Users\Alguien\source\repos\Nullscent`. Este relevo no requiere acceso a conversaciones, temporales ni servicios externos.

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

**No versionados intencionadamente:** archivo raíz llamado `.png`, zip personal en `Nullscent/Skin/` y `Nullscent_Architecture_Dossier_2026-10-14.md`. No borrar ni añadir. La carpeta Skin restante no significa que falten las fuentes. Revisar de nuevo si aparecen otros archivos. El proceso Debug ya abierto era el del usuario y no se cerró. No está ejecutando automáticamente los cambios compilados en TEMP.

## Lectura dirigida

1. [PLAN.md](PLAN.md): contratos de componentes, fases, riesgos, propuesta de implementación.
2. [VALIDACION.md](VALIDACION.md): comandos, cifras, limitaciones y matriz de aceptación. [UI_DESIGN.md](../../UI_DESIGN.md) contiene el registro inicial.
3. [UI_PALETTE.md](../../UI_PALETTE.md) y [SETTINGS_GUIDE.md](../../SETTINGS_GUIDE.md). Consultar código actual si una explicación histórica quedó corta.
4. [Borrador de temas](BORRADOR_TEMAS.md) solo al llegar a persistencia. No compila como parte del proyecto.

## Estado y alcance exacto

- Ya hay primitivas y uso real, no un toolkit acabado. No prometas que todos los botones, textos, overlays o layouts están migrados. Menú y Ajustes conservan algunas geometrías y operaciones propias. El orden de fases original se agrupó por cambios que se pueden probar juntos.
- No hay todavía selector de temas, importación/exportación operativa ni persistencia de tema. Cambiar UiTheme en memoria no guarda preferencias. No hay medición controlada del gameplay o Song Select completo en esta sesión.
- Han pasado compilaciones y pruebas indicadas en VALIDACION. No se ha validado manualmente todo el flujo, ni 1080p, 7K, cambios de modo o uso prolongado. La comparación final alternada no confirmó un empeoramiento sostenido en Ajustes, pero hubo variación real. No esconderla.
- No se pidió mejorar gameplay ni rehacer la identidad visual. Si una fase introduce regresión, detener la siguiente, aislar causa, corregir, volver a medir. No trabajar directamente en main.

## Siguiente sesión sugerida

Primero verificar rama y conservar cambios nuevos. Hacer un commit de banco sintético para Song Select con equivalencia antes/después; después un commit de migración y tests, solo si pasa la comparación. Continuar con temas y personalización según PLAN. Si hay poco contexto, terminar un único bloque bien verificado y actualizar esta página en vez de dejar un cambio masivo a medias.
