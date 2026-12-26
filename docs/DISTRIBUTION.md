# Distribución y Actualizaciones de Nullscent (Velopack + GitHub Releases)

## 1. Requisitos de herramientas (desarrollo y publicación local)

- **.NET 8 SDK** (`8.0.x`)
- **Velopack CLI (`vpk`) fijado a `1.2.0`** (emparejado con `Velopack 1.2.0` en `Nullscent/Nullscent.csproj`):
  ```powershell
  dotnet tool install -g vpk --version 1.2.0
  ```
- **GitHub CLI (`gh`)** (fuente oficial `winget`):
  ```powershell
  winget install --id GitHub.cli --exact --source winget
  gh auth login
  ```

---

## 2. Arquitectura de directorios y aislamiento de entornos

Todas las rutas persistentes se centralizan en `Nullscent/Core/NullscentPaths.cs`:

| Modo | Activación explícita | Instalación (solo lectura) | Datos persistentes | Caché | Logs |
|---|---|---|---|---|---|
| **Production** | Release sin marcador portable | `%LocalAppData%\Nullscent\current` | `%LocalAppData%\Nullscent.Data` | `Nullscent.Data\Cache` | `Nullscent.Data\Logs` |
| **Development** | `#if DEBUG` o `NULLSCENT_ENV=Development` | Salida de compilación | `%LocalAppData%\Nullscent.Dev` | `Nullscent.Dev\Cache` | `Nullscent.Dev\Logs` (`nullscent-tests.log` en salida) |
| **Portable** | `portable.txt` / `.portable` o `--portable` | Carpeta portable | Carpeta portable | `<Portable>\Cache` | Carpeta portable |
| **Custom** | `--data-dir <ruta>` o `NULLSCENT_DATA_DIR` | Carpeta de ejecución | `<ruta>` | `<ruta>\Cache` | `<ruta>\Logs` |

- Las instalaciones externas de **osu!stable** son estrictamente de **solo lectura**.
- El modo **Portable** desactiva por diseño las actualizaciones automáticas de Velopack.
- Al iniciar en `Production`/`Development`, `UserDataMigration` ejecuta una migración **idempotente, reanudable, verificada con SHA-256 y no destructiva** archivo por archivo desde rutas heredadas sin sobrescribir archivos existentes ni tocar el origen.

---

## 3. Canales independientes en GitHub Releases

| Canal en Ajustes | `ExplicitChannel` | Manifiesto | Prerelease | Patrón de tag |
|---|---|---|---|---|
| **Estable** (`Stable`) | `win-stable` | `releases.win-stable.json` | No | `vX.Y.Z` |
| **Alpha** (`Alpha`, default) | `win-alpha` | `releases.win-alpha.json` | Sí | `vX.Y.Z-alpha*` |
| **Tester** (`Tester`) | `win-tester` | `releases.win-tester.json` | Sí | `vX.Y.Z-tester.N` |

- Los tres canales coexisten en `https://github.com/ASC3NT/Nullscent` sin interferirse.
- La ausencia de feed en `Tester` **no** migra automáticamente el canal a `Alpha`; cualquier retiro futuro del canal `Tester` será explícito y controlado.
- Los downgrades están bloqueados si la versión destino no es compatible con `DataSchemaVersion`.
- El actualizador no realiza comprobaciones, descargas ni escrituras durante gameplay ni durante la preparación de mapas; entrar en gameplay cancela de inmediato cualquier comprobación o descarga en curso.

---

## 4. Procedimiento definitivo para publicar compilaciones Tester

1. **Asegurar árbol limpio** (recomendado hacer commit primero; si necesitas una build con cambios sin commit, añade `-AllowDirty`, lo que marcará el binario como `<commit>-dirty`).
2. **Simular primero con `-DryRun`** (compila, ejecuta `--skin-tests`, empaqueta Velopack + Portable, calcula `SHA256SUMS.txt` y muestra el plan de publicación y retención sin tocar GitHub):
   ```powershell
   .\scripts\publish-tester.ps1 -DryRun
   ```
3. **Publicar compilación Tester real** (numeración automática `v<base>-tester.<N>`, deltas sobre la última build Tester, publicación atómica en draft → manifiesto → publicar, verificación SHA-256/tamaño y retención de las últimas `5` builds Tester sin tocar `Alpha` ni `Stable`):
   ```powershell
   .\scripts\publish-tester.ps1
   ```
   Opciones útiles:
   - `-KeepLast <N>`: cambia el número de builds Tester conservadas (por defecto `5`).
   - `-BaseVersion 0.1.4`: fuerza el prefijo SemVer base.
   - `-AllowDirty`: permite empaquetar cambios locales sin commit (etiquetados `<sha>-dirty`).

4. **Ejecutar pruebas de la lógica de retención**:
   ```powershell
   .\scripts\test-retention.ps1
   ```

---

## 5. Empaquetado manual y GitHub Actions + SignPath

- **Fuente única de empaquetado**: `scripts/pack-release.ps1` (usado tanto por `publish-tester.ps1` en local como por `.github/workflows/release.yml` en CI).
  ```powershell
  .\scripts\pack-release.ps1 -Version 0.1.4-alpha -Channel Alpha
  ```
- **Integración futura con SignPath Foundation**:
  - `scripts/sign-signpath.ps1` actúa como etapa modular (`PrePack` sobre binarios y `PostPack` sobre `Setup.exe`).
  - Cuando SignPath esté aprobado y GitHub Actions activo, basta con configurar los secretos de SignPath y activar la variable de repositorio `SIGNPATH_ENABLED=true` sin modificar la estructura del pipeline.
