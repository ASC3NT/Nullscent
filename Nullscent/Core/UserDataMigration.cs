#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Nullscent.Core
{
    public enum MigrationStatus
    {
        Skipped,
        InProgress,
        Completed,
        CompletedWithWarnings
    }

    public sealed class MigrationManifest
    {
        public int SchemaVersion { get; set; } = 1;
        public MigrationStatus Status { get; set; } = MigrationStatus.Completed;
        public DateTimeOffset LastRunUtc { get; set; } = DateTimeOffset.UtcNow;
        public List<string> InspectedSources { get; set; } = new();
        public int CopiedFiles { get; set; }
        public int SkippedExistingFiles { get; set; }
        public int FailedFiles { get; set; }
        public List<string> Warnings { get; set; } = new();
    }

    /// <summary>
    /// Migración idempotente, reanudable, verificable (SHA-256 + tamaño + rename atómico)
    /// y estrictamente no destructiva de datos heredados hacia NullscentPaths.DataDirectory.
    /// Opera archivo por archivo, incluso dentro de carpetas parcialmente migradas.
    /// </summary>
    public static class UserDataMigration
    {
        public const string ManifestFileName = "migration-state.json";
        private const int CurrentSchemaVersion = 1;

        private static readonly string[] RootFilesToMigrate =
        {
            "settings.json",
            "scores.json",
            "practice-collections.json",
            "theme.json"
        };

        private static readonly string[] DirectoriesToMigrate =
        {
            "Songs",
            "Skins",
            "Replays",
            "Screenshots"
        };

        private static readonly HashSet<string> BuiltInSkinFolderNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Bars",
            "Circles"
        };

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        /// <summary>
        /// Ejecuta la migración automática al arrancar en entornos Production/Development.
        /// Nunca se ejecuta en modo Portable ni en ejecuciones diagnósticas.
        /// </summary>
        public static MigrationManifest RunStartupMigration(NullscentPaths paths)
        {
            if (paths.Mode is NullscentRuntimeMode.Portable or NullscentRuntimeMode.Custom)
                return new MigrationManifest { Status = MigrationStatus.Skipped };

            var sources = BuildDefaultLegacySources(paths);
            return Run(paths, sources);
        }

        internal static List<string> BuildDefaultLegacySources(NullscentPaths paths)
        {
            var sources = new List<string>(3);

            // 1. Directorio de instalación actual si contenía datos de usuario previos (ej. actualización desde build suelta)
            if (!PathsEqual(paths.InstallDirectory, paths.DataDirectory))
                sources.Add(paths.InstallDirectory);

            // 2. Fallback histórico en Roaming (%AppData%\Nullscent) de versiones <= 0.1.3-alpha
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(roaming))
            {
                string legacyRoaming = Path.Combine(roaming, "Nullscent");
                if (!PathsEqual(legacyRoaming, paths.DataDirectory))
                    sources.Add(legacyRoaming);
            }

            return sources;
        }

        /// <summary>
        /// Ejecuta (o reanuda) la migración desde las fuentes indicadas hacia paths.DataDirectory.
        /// - Nunca modifica ni borra archivos de origen.
        /// - Nunca sobrescribe archivos existentes en destino.
        /// - Reanuda automáticamente si el manifiesto previo quedó InProgress o CompletedWithWarnings.
        /// </summary>
        public static MigrationManifest Run(NullscentPaths paths, IReadOnlyList<string> legacySources,
            Func<string, bool>? simulateReadFailure = null)
        {
            paths.EnsureBaseDirectories();
            string manifestPath = Path.Combine(paths.DataDirectory, ManifestFileName);

            var existing = TryLoadManifest(manifestPath);
            if (existing != null &&
                existing.SchemaVersion == CurrentSchemaVersion &&
                existing.Status == MigrationStatus.Completed &&
                AllSourcesAlreadyInspected(existing, legacySources))
            {
                return existing;
            }

            var manifest = new MigrationManifest
            {
                SchemaVersion = CurrentSchemaVersion,
                Status = MigrationStatus.InProgress,
                LastRunUtc = DateTimeOffset.UtcNow,
                InspectedSources = existing?.InspectedSources != null
                    ? new List<string>(existing.InspectedSources)
                    : new List<string>(),
                CopiedFiles = existing?.CopiedFiles ?? 0,
                SkippedExistingFiles = existing?.SkippedExistingFiles ?? 0
            };

            // Guardar estado InProgress antes de copiar para que cualquier interrupción sea reanudable
            TrySaveManifest(manifestPath, manifest);

            foreach (string rawSource in legacySources)
            {
                if (string.IsNullOrWhiteSpace(rawSource))
                    continue;

                string sourceDir = NormalizeDirectory(rawSource);
                if (PathsEqual(sourceDir, paths.DataDirectory) || !Directory.Exists(sourceDir))
                    continue;

                if (!ContainsPath(manifest.InspectedSources, sourceDir))
                    manifest.InspectedSources.Add(sourceDir);

                bool isInstallSource = PathsEqual(sourceDir, paths.InstallDirectory);
                if (!HasMigratablePayload(sourceDir, isInstallSource))
                    continue;

                // 1. Archivos persistentes en raíz
                foreach (string fileName in RootFilesToMigrate)
                {
                    string srcFile = Path.Combine(sourceDir, fileName);
                    if (!File.Exists(srcFile)) continue;

                    string dstFile = Path.Combine(paths.DataDirectory, fileName);
                    MigrateSingleFile(srcFile, dstFile, manifest, simulateReadFailure);
                }

                // 2. Caché heredada beatmap-cache.json -> CacheDirectory
                string legacyCache = Path.Combine(sourceDir, "beatmap-cache.json");
                if (File.Exists(legacyCache))
                {
                    MigrateSingleFile(legacyCache, paths.DefaultBeatmapCachePath, manifest, simulateReadFailure);
                }

                // 3. Carpetas persistentes archivo por archivo (soporta carpetas parcialmente migradas)
                foreach (string folderName in DirectoriesToMigrate)
                {
                    string srcSubDir = Path.Combine(sourceDir, folderName);
                    if (!Directory.Exists(srcSubDir)) continue;

                    string dstSubDir = Path.Combine(paths.DataDirectory, folderName);
                    MigrateDirectoryFileByFile(srcSubDir, dstSubDir,
                        skipBuiltInSkins: isInstallSource && folderName.Equals("Skins", StringComparison.OrdinalIgnoreCase),
                        manifest, simulateReadFailure);
                }
            }

            manifest.LastRunUtc = DateTimeOffset.UtcNow;
            manifest.Status = manifest.FailedFiles > 0
                ? MigrationStatus.CompletedWithWarnings
                : MigrationStatus.Completed;
            TrySaveManifest(manifestPath, manifest);
            return manifest;
        }

        private static bool HasMigratablePayload(string sourceDir, bool isInstallSource)
        {
            foreach (string fileName in RootFilesToMigrate)
            {
                if (File.Exists(Path.Combine(sourceDir, fileName)))
                    return true;
            }

            if (File.Exists(Path.Combine(sourceDir, "beatmap-cache.json")))
                return true;

            foreach (string folderName in DirectoriesToMigrate)
            {
                string sub = Path.Combine(sourceDir, folderName);
                if (!Directory.Exists(sub)) continue;
                if (isInstallSource && folderName.Equals("Skins", StringComparison.OrdinalIgnoreCase))
                {
                    // Solo migrar Skins desde InstallDirectory si hay skins de usuario aparte de Bars/Circles
                    try
                    {
                        foreach (string entry in Directory.EnumerateFileSystemEntries(sub))
                        {
                            string name = Path.GetFileName(entry);
                            if (!BuiltInSkinFolderNames.Contains(name))
                                return true;
                        }
                    }
                    catch { }
                    continue;
                }
                return true;
            }

            return false;
        }

        private static void MigrateDirectoryFileByFile(
            string sourceDir,
            string destinationDir,
            bool skipBuiltInSkins,
            MigrationManifest manifest,
            Func<string, bool>? simulateReadFailure)
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories);
            }
            catch (Exception ex)
            {
                manifest.FailedFiles++;
                manifest.Warnings.Add($"No se pudo enumerar '{sourceDir}': {ex.Message}");
                return;
            }

            foreach (string srcFile in files)
            {
                string relative = Path.GetRelativePath(sourceDir, srcFile);
                if (string.IsNullOrWhiteSpace(relative) || relative.StartsWith("..", StringComparison.Ordinal))
                    continue;

                // Ignorar temporales huérfanos
                if (relative.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (skipBuiltInSkins)
                {
                    int sep = relative.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
                    string topSegment = sep >= 0 ? relative[..sep] : relative;
                    if (BuiltInSkinFolderNames.Contains(topSegment))
                        continue;
                }

                string dstFile = Path.Combine(destinationDir, relative);
                MigrateSingleFile(srcFile, dstFile, manifest, simulateReadFailure);
            }
        }

        private static void MigrateSingleFile(
            string srcFile,
            string dstFile,
            MigrationManifest manifest,
            Func<string, bool>? simulateReadFailure)
        {
            // Regla estricta: nunca sobrescribir un archivo que ya existe en destino
            if (File.Exists(dstFile))
            {
                manifest.SkippedExistingFiles++;
                return;
            }

            string? dstParent = Path.GetDirectoryName(dstFile);
            string tempFile = dstFile + $".migrating.{Guid.NewGuid():N}.tmp";

            try
            {
                if (simulateReadFailure?.Invoke(srcFile) == true)
                    throw new IOException($"Simulated read failure for '{srcFile}'.");

                if (!string.IsNullOrEmpty(dstParent))
                    Directory.CreateDirectory(dstParent);

                // Copiar calculando SHA-256 y longitud del origen en un solo paso
                byte[] sourceHash;
                long sourceLength;
                using (var srcStream = new FileStream(srcFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var dstStream = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    byte[] buffer = new byte[64 * 1024];
                    sourceLength = 0;
                    int read;
                    while ((read = srcStream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        sha.AppendData(buffer, 0, read);
                        dstStream.Write(buffer, 0, read);
                        sourceLength += read;
                    }
                    dstStream.Flush(flushToDisk: true);
                    sourceHash = sha.GetHashAndReset();
                }

                // Verificación de integridad sobre el archivo temporal escrito en disco
                byte[] writtenHash;
                long writtenLength;
                using (var verifyStream = new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    writtenLength = verifyStream.Length;
                    writtenHash = SHA256.HashData(verifyStream);
                }

                if (writtenLength != sourceLength || !CryptographicOperations.FixedTimeEquals(sourceHash, writtenHash))
                    throw new IOException($"Integrity mismatch verifying migrated file '{Path.GetFileName(srcFile)}'.");

                // Publicación atómica sin sobrescribir
                File.Move(tempFile, dstFile, overwrite: false);
                manifest.CopiedFiles++;
            }
            catch (IOException) when (File.Exists(dstFile))
            {
                // Carrera benigna: el destino apareció mientras copiábamos; nunca sobrescribir
                TryDeleteFile(tempFile);
                manifest.SkippedExistingFiles++;
            }
            catch (Exception ex)
            {
                TryDeleteFile(tempFile);
                manifest.FailedFiles++;
                manifest.Warnings.Add($"Error migrando '{srcFile}': {ex.Message}");
            }
        }

        private static bool AllSourcesAlreadyInspected(MigrationManifest manifest, IReadOnlyList<string> sources)
        {
            foreach (string raw in sources)
            {
                if (string.IsNullOrWhiteSpace(raw) || !Directory.Exists(raw))
                    continue;
                string norm = NormalizeDirectory(raw);
                if (!ContainsPath(manifest.InspectedSources, norm))
                    return false;
            }
            return true;
        }

        internal static MigrationManifest? TryLoadManifest(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return JsonSerializer.Deserialize<MigrationManifest>(File.ReadAllText(path));
            }
            catch
            {
                return null;
            }
        }

        private static void TrySaveManifest(string path, MigrationManifest manifest)
        {
            string temp = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(temp, JsonSerializer.Serialize(manifest, JsonOptions));
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
                TryDeleteFile(temp);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static bool ContainsPath(List<string> list, string target)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (PathsEqual(list[i], target)) return true;
            }
            return false;
        }

        private static bool PathsEqual(string a, string b) =>
            string.Equals(NormalizeDirectory(a), NormalizeDirectory(b), StringComparison.OrdinalIgnoreCase);

        private static string NormalizeDirectory(string path) =>
            Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
