#nullable enable

using Nullscent.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Nullscent.Core.Library
{
    /// <summary>
    /// Política modular y determinista de agrupación de dificultades en BeatmapSets (Fase 9N).
    ///
    /// Reglas estructurales (sin heurísticas por nombre de mapa ni agrupación por similitud textual):
    /// 1. Si las dificultades residen en una subcarpeta dedicada de mapset (directorio distinto a la raíz
    ///    de la biblioteca local o externa), la carpeta física del mapset define el conjunto. Esto evita
    ///    que variantes de velocidad (1.05x, 1.1x, etc.), ediciones locales o metadatos parcialmente
    ///    modificados (Title o BeatmapSetID=-1) fragmenten un mismo mapset en conjuntos separados.
    /// 2. Si existen archivos .osu sueltos directamente en la raíz de una biblioteca, se agrupan solo por
    ///    (biblioteca, BeatmapSetID &gt; 0) o quedan aislados por archivo si no tienen BeatmapSetID.
    /// 3. Mapsets en carpetas distintas o procedentes de bibliotecas distintas nunca se fusionan por
    ///    coincidencia de título/artista.
    /// </summary>
    internal static class BeatmapSetGroupingPolicy
    {
        public static string NormalizeDirectory(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try
            {
                return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
            }
            catch
            {
                return path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
            }
        }

        public static string ComputeGroupKey(
            CachedBeatmapEntry entry,
            string? normalizedLocalRoot,
            string? normalizedExternalRoot)
        {
            string normDir = NormalizeDirectory(entry.Directory);
            bool isLibraryRoot = string.IsNullOrEmpty(normDir)
                || (!string.IsNullOrEmpty(normalizedLocalRoot) && string.Equals(normDir, normalizedLocalRoot, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrEmpty(normalizedExternalRoot) && string.Equals(normDir, normalizedExternalRoot, StringComparison.OrdinalIgnoreCase));

            if (!isLibraryRoot)
            {
                // Subcarpeta dedicada de mapset: identidad física estable por directorio.
                return $"dir\0{normDir}";
            }

            // Archivo suelto en la raíz de la biblioteca
            string scope = !string.IsNullOrEmpty(normalizedExternalRoot) && string.Equals(normDir, normalizedExternalRoot, StringComparison.OrdinalIgnoreCase)
                ? "ext"
                : "loc";
            if (entry.BeatmapSetID > 0)
                return $"root-set\0{scope}\0{entry.BeatmapSetID}";

            string normFile = NormalizeDirectory(entry.FilePath);
            return $"root-file\0{scope}\0{normFile}";
        }

        /// <summary>
        /// Elige determinísticamente la entrada canónica cuyos metadatos representan al BeatmapSet:
        /// prioriza entradas con BeatmapSetID &gt; 0, luego el título no vacío más corto (evita que una
        /// variante "Song 1.15x" sobrescriba el título base "Song"), y finalmente ruta alfabética estable.
        /// </summary>
        public static CachedBeatmapEntry SelectCanonicalEntry(IEnumerable<CachedBeatmapEntry> entries)
        {
            CachedBeatmapEntry? best = null;
            foreach (var e in entries)
            {
                if (best == null)
                {
                    best = e;
                    continue;
                }

                if (CompareCanonical(e, best) < 0)
                    best = e;
            }
            return best ?? throw new InvalidOperationException("El grupo de beatmaps no puede estar vacío.");
        }

        public static int ResolveSetId(IEnumerable<CachedBeatmapEntry> entries)
        {
            int positive = 0;
            foreach (var e in entries)
            {
                if (e.BeatmapSetID > 0)
                {
                    if (positive == 0 || e.BeatmapSetID < positive)
                        positive = e.BeatmapSetID;
                }
            }
            return positive;
        }

        private static int CompareCanonical(CachedBeatmapEntry a, CachedBeatmapEntry b)
        {
            bool aHasId = a.BeatmapSetID > 0;
            bool bHasId = b.BeatmapSetID > 0;
            if (aHasId != bHasId) return aHasId ? -1 : 1;

            bool aHasTitle = !string.IsNullOrWhiteSpace(a.Title);
            bool bHasTitle = !string.IsNullOrWhiteSpace(b.Title);
            if (aHasTitle != bHasTitle) return aHasTitle ? -1 : 1;

            if (aHasTitle && bHasTitle)
            {
                int lenCmp = a.Title.Trim().Length.CompareTo(b.Title.Trim().Length);
                if (lenCmp != 0) return lenCmp;
            }

            return string.Compare(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase);
        }
    }
}
