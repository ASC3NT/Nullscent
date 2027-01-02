# Distribución, rutas y actualizaciones de Nullscent

Nullscent se distribuye para Windows x64 a través de [GitHub Releases](https://github.com/ASC3NT/Nullscent/releases) en dos formatos: **instalador Velopack** (con actualizaciones diferenciales) y **archivo portable (`.zip`)**.

---

## 1. Arquitectura de directorios y prioridad de resolución

Todas las rutas persistentes se centralizan en `Nullscent/Core/NullscentPaths.cs`. La selección del modo de ejecución es determinista y sigue esta **prioridad exacta** (de mayor a menor):

1. **`Custom`:** argumento `--data-dir <ruta>` (o `--data-dir=<ruta>`) o variable de entorno `NULLSCENT_DATA_DIR`.
2. **`Portable`:** argumento `--portable` o presencia de `portable.txt` o `.portable` junto al ejecutable.
3. **`Development`:** compilación `#if DEBUG` (salvo que `NULLSCENT_ENV=Production`) o variable `NULLSCENT_ENV=Development`.
4. **`Production`:** valor por defecto en compilaciones Release sin marcador portable.

| Modo | Instalación (solo lectura) | Datos persistentes | Caché | Logs |
|---|---|---|---|---|
| **Production** | `%LocalAppData%\Nullscent\current` | `%LocalAppData%\Nullscent.Data` | `Nullscent.Data\Cache` | `Nullscent.Data\Logs` |
| **Development** | Carpeta de compilación | `%LocalAppData%\Nullscent.Dev` | `Nullscent.Dev\Cache` | `Nullscent.Dev\Logs` (`nullscent-tests.log` en salida para tests) |
| **Portable** | Carpeta portable | Carpeta portable | `<Portable>\Cache` | Carpeta portable |
| **Custom** | Carpeta de ejecución | `<ruta>` | `<ruta>\Cache` | `<ruta>\Logs` |

- Las instalaciones externas de **osu!stable** (y detecciones de **osu!lazer**) vinculadas en Ajustes son estrictamente de **solo lectura**.
- Los datos persistentes del usuario (`settings.json`, `scores.json`, `play_history.jsonl`, `hud-layout.json`, `practice-collections.json`, `theme.json`, `Profiles`, `HudPresets`, `Songs`, `Skins`, `Replays`, `Screenshots`, `Cache`, `Logs`) permanecen completamente separados de los binarios de instalación y nunca se empaquetan ni se suben a repositorios públicos.

---

## 2. Migración y conservación de datos

Al iniciar en `Production` o `Development`, `UserDataMigration` ejecuta una migración **idempotente, reanudable, verificada con SHA-256 y no destructiva** archivo por archivo desde rutas heredadas:
- Nunca sobrescribe archivos ya existentes en el destino ni elimina el origen.
- Si ocurre un error temporal en un archivo, el estado permite reintentar los archivos pendientes en el siguiente arranque.

---

## 3. Actualizador Velopack y canales en GitHub Releases

| Canal en Ajustes | `ExplicitChannel` | Manifiesto | Tipo de release en GitHub | Patrón de tag |
|---|---|---|---|---|
| **Estable** (`Stable`) | `win-stable` | `releases.win-stable.json` | Release estándar | `vX.Y.Z` |
| **Alpha** (`Alpha`, predeterminado) | `win-alpha` | `releases.win-alpha.json` | Prerelease pública | `vX.Y.Z-alpha*` |
| **Tester** (`Tester`) | `win-tester` | `releases.win-tester.json` | Prerelease pública | `vX.Y.Z-tester.N` |

### Comportamiento del actualizador (`UpdateService.cs`)
- **Cuándo está deshabilitado:** las comprobaciones y descargas automáticas se desactivan en modo **`Portable`**, en modo **`Custom`** (`--data-dir` / `NULLSCENT_DATA_DIR`) y siempre que la aplicación no esté instalada mediante Velopack (`!IsInstalled` o `IsPortable`).
- **Aislamiento durante gameplay:** el actualizador no realiza comprobaciones, descargas ni escrituras durante gameplay ni durante la preparación de mapas. Al entrar en gameplay se cancela cualquier comprobación o descarga en curso.
- **Canales independientes:** el canal `Tester` separa el feed de actualizaciones tempranas mediante prereleases públicas en GitHub Releases; el nombre del canal no restringe el acceso ni equivale a un programa de pruebas privado. La ausencia de feed en `Tester` no migra automáticamente el canal a `Alpha`.
- **Compatibilidad entre versiones y downgrades:** el actualizador bloquea downgrades hacia versiones incompatibles con el esquema actual de datos persistentes (`AppBuildInfo.CurrentDataSchemaVersion` / `MinDowngradeCompatibleVersion`).
- **Integridad de paquetes:** el empaquetado genera `SHA256SUMS.txt` con los hashes de todos los artefactos; la verificación SHA-256 remota en scripts depende de que la API de GitHub exponga el campo `digest` para cada asset (cuando no está disponible, se valida la presencia y tamaño positivo del artefacto).

---

## 4. Empaquetado reproducible local

El empaquetado local y de CI comparte una única fuente de verdad: `scripts/pack-release.ps1` (invocado también desde `.github/workflows/release.yml`).

### Requisitos para empaquetar localmente
- **.NET 8 SDK** (`8.0.x`)
- **Velopack CLI (`vpk`) `1.2.0`** (emparejado con `Velopack 1.2.0` en `Nullscent/Nullscent.csproj`):
  ```powershell
  dotnet tool install -g vpk --version 1.2.0
  ```

### Comandos reproducibles
```powershell
# Empaquetado completo (Velopack + Portable + SHA256SUMS.txt)
.\scripts\pack-release.ps1 -Version 0.1.4-alpha -Channel Alpha

# Empaquetado únicamente portable (sin requerir vpk)
.\scripts\pack-release.ps1 -Version 0.1.4-alpha -Channel Alpha -SkipVelopack

# Pruebas automatizadas de la lógica de retención y de limpieza del empaquetado
.\scripts\test-retention.ps1
.\scripts\test-packaging.ps1
```

### Validaciones de seguridad e integridad del empaquetado
`scripts/pack-release.ps1` aplica controles deterministas antes y después de generar los paquetes:
- **Aislamiento de salida:** rechaza directorios `-OutputDir` reutilizados que contengan archivos de compilaciones anteriores y crea un staging único por ejecución.
- **Validación de staging (`Assert-CleanDistributionTree`):** verifica archivos requeridos, rechaza symlinks/junctions, bloquea carpetas y archivos de usuario (`settings.json`, `scores.json`, `play_history.jsonl`, `hud-layout.json`, `Profiles`, `HudPresets`, `Logs`, `Cache`, `Replays`, `osu!.db`, `*.pdb`, `*.log`, `*.pfx`, `.env*`, etc.) y permite únicamente las familias de skins integradas `Bars` y `Circles`.
- **Inspección de artefactos finales (`Assert-CleanArchive`):** revisa las entradas reales de los archivos `.zip`, `*-full.nupkg` y `*-delta.nupkg` (bloqueando path traversal y archivos prohibidos), valida la cabecera PE (`MZ`) de `Setup.exe` y comprueba la coherencia SHA-256 contra `releases.<channel>.json` y `SHA256SUMS.txt`.
- **Coordinación de CI/Release:** `.github/workflows/release.yml` verifica si una release publicada con manifiesto ya existe antes de compilar y excluye la propia versión objetivo al buscar la release previa para deltas.

### Notas sobre scripts auxiliares y firma de código
- **`scripts/publish-tester.ps1 -DryRun`:** no realiza mutaciones remotas (no crea drafts, no sube paquetes ni elimina releases/tags), pero **no es completamente offline** — si `gh` está autenticado, consulta releases existentes, verifica permisos en el repositorio, consulta tags y puede descargar la última compilación Tester para calcular deltas locales.
- **Firma de código Authenticode (`scripts/sign-signpath.ps1`):** es actualmente una **integración preliminar (stub)** preparada para SignPath Foundation. Por defecto (`SIGNPATH_ENABLED != "true"`) se omite limpiamente sin introducir certificados autofirmados ni claves privadas. Para habilitar firma real en el futuro se requiere aprobación de proyecto en SignPath Foundation, configurar los secretos/variables de GitHub Actions (`SIGNPATH_API_TOKEN`, `SIGNPATH_ORG_ID`, `SIGNPATH_PROJECT_SLUG`, `SIGNPATH_SIGNING_POLICY`, `SIGNPATH_ENABLED=true`) y conectar la invocación oficial de `Submit-SigningRequest`.
