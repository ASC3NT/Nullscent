# Nullscent — instrucciones de trabajo

Responde al usuario en español. Es un cliente de práctica de osu!mania, C# / MonoGame WindowsDX. Prima la estabilidad temporal del gameplay sobre los efectos de interfaz. El usuario quiere mejoras globales, pequeñas, medibles y reversibles, no una réplica de osu! ni una reescritura.

## Inicio de sesión
1. Lee [el relevo](docs/ui/RELEVO.md), [el plan](docs/ui/PLAN.md) y [las pruebas](docs/ui/VALIDACION.md). Si el estado real difiere, manda el código actual y explica la diferencia. No repitas fases ya hechas.
2. En PowerShell, desde la raíz, ejecuta `git status -sb`, `git log -12 --oneline`, `git diff --stat` y `git diff --cached --stat`. Antes de editar distingue tus cambios de los ajenos. Rama de este trabajo: `feature/ui-design-system`. Si el usuario cambió de rama no arrastres sus ediciones.
3. Continúa el primer punto pendiente, sin pedir confirmación para pasos rutinarios. Los borradores de documentación NO son código verificado. No introduzcas otro UiTheme.

## Reglas del usuario
- Un cambio funcional coherente por commit local, con Debug, Release, suite y comprobaciones dirigidas antes de confirmar. Añade rutas explícitas, revisa `git diff --cached --check` y el diff. Si falla un criterio, investiga y corrige antes de acumular fases. En cada hito registra evidencia, límites, decisiones y alternativas descartadas. Mantén compilable la historia al revertir fases en orden inverso.
- No publicar, fusionar, empaquetar una release ni cambiar versión sin nueva instrucción. Nada de reset duro, clean, staging global ni sobrescribir cambios de terceros.
- osu!stable es estrictamente de solo lectura: no copiar ni duplicar mapas o skins, no exportar temas allí. Preserva recursos del usuario, logs, capturas, configuración y puntuaciones. No subas datos privados. Sin condiciones por nombre de skin/paquete/mapa.
- El juego del usuario puede estar reproduciendo música. Prefiere salidas temporales, no su carpeta bin. Tiene autorizada la interrupción si realmente es necesaria; no mates procesos ajenos. El arranque de Program.cs trunca nullscent_log.txt en la carpeta de salida.
- Mantén la identidad verde oscura por defecto. En Ajustes usa español salvo nombres propios y términos técnicos. No tiñas imágenes de skins ni cambies timing, SV, Auto, puntuación o audio por una modificación visual.
- Distingue pruebas reales, estimaciones, pruebas sintéticas y aceptación manual. No afirmes que mejoraron los FPS por un microbenchmark.

Al cerrar, actualiza el relevo con último commit funcional, estado de trabajo, pruebas realizadas y siguiente acción concreta.
