# Discord Rich Presence en Nullscent

Nullscent incluye integración **opcional** con Discord Rich Presence mediante un cliente IPC nativo de 0 dependencias sobre Named Pipes locales (`discord-ipc-0..9`).

- **Desactivado por defecto:** en instalaciones nuevas `DiscordRpcMode` inicia en **`Desactivado`**.
- **Sin impacto si Discord no está instalado o cerrado:** Discord es completamente opcional; su ausencia, cierre o desconexión nunca bloquea gameplay ni impide usar Nullscent (reconexión en segundo plano con backoff exponencial de `2s` a `30s`).
- **Aplicación en caliente:** el nivel de privacidad se cambia en **Ajustes → Controles → Discord Rich Presence** sin reiniciar el cliente. Al cambiar a `Desactivado` o cerrar Nullscent, el servicio limpia explícitamente la actividad (`activity: null`) y cierra la sesión IPC.

---

## Niveles de privacidad y datos compartidos

| Nivel | Qué se muestra en Discord | Qué **nunca** se comparte |
|---|---|---|
| **Desactivado** *(predeterminado)* | Nada (sin conexión IPC activa). | Todo. |
| **Básico** | Solo estado general (p. ej. *En el menú principal*, *Seleccionando mapa*, *En partida*, *En pausa*, *Revisando replay*, *En ajustes*). | Título/artista/dificultad del beatmap, rutas locales, nombres de usuario del SO, puntuaciones, archivos locales. |
| **Detallado** | Estado contextual (11 estados), título/artista/dificultad del beatmap, keycount, star rating, ruleset (`Classic`/`Lazer`), rate/mods activos y tiempo restante únicamente en reproducción lineal `1.00×`. | Rutas locales (`C:\...`, `\\...` son sanitizadas), nombres de usuario del SO, credenciales, contenido de replays o configuraciones privadas. |

---

## Identificador de aplicación e imágenes

- **Application ID público (`1588772215770325126`):** es un identificador público de aplicación de Discord (equivalente a un Client ID público para el protocolo IPC local). **No es un secreto, token ni Client Secret**, y no concede acceso a cuentas ni servidores.
- **Override opcional:** puede sobrescribirse mediante `DiscordApplicationId` en `settings.json` o la variable de entorno `NULLSCENT_DISCORD_APP_ID`.
- **Icono predeterminado e imágenes opcionales:** por defecto Nullscent omite el bloque `assets` en `SET_ACTIVITY` para que Discord muestre limpiamente el icono oficial configurado en el Developer Portal. El servicio soporta de forma opcional URLs `https://` externas validadas (máx. 256 caracteres, sin credenciales embebidas; rechaza `http://`, `file://` y rutas locales).
