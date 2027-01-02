#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Nullscent.Rulesets.Mania.Replays
{
    public sealed record ReplayCatalogEntry(
        string FilePath,
        string FileName,
        string BeatmapHash,
        string BeatmapTitle,
        string DifficultyName,
        string PlayerName,
        int KeyCount,
        double Rate,
        long Score,
        double Accuracy,
        string Grade,
        int MissCount,
        int MarkerCount,
        int FormatVersion,
        DateTime PlayedAtUtc);

    /// <summary>
    /// Servicio de catálogo, importación (.osr en solo lectura) y exportación atómica de replays locales (.nsr).
    /// Protege contra path traversal y nunca modifica archivos .osr externos.
    /// </summary>
    internal sealed class ReplayLibraryService
    {
        private readonly string _replaysDirectory;

        public string ReplaysDirectory => _replaysDirectory;

        public ReplayLibraryService(string? replaysDirectory = null)
        {
            _replaysDirectory = string.IsNullOrWhiteSpace(replaysDirectory)
                ? NsrReplayCodec.GetReplaysDirectory()
                : Path.GetFullPath(replaysDirectory);
        }

        public List<ReplayCatalogEntry> ListReplays(string? beatmapHashFilter = null)
        {
            var entries = new List<ReplayCatalogEntry>();
            if (!Directory.Exists(_replaysDirectory))
                return entries;

            foreach (string file in Directory.EnumerateFiles(_replaysDirectory, "*.nsr", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var replay = NsrReplayCodec.Load(file);
                    if (!string.IsNullOrWhiteSpace(beatmapHashFilter) &&
                        !string.Equals(replay.BeatmapHash, beatmapHashFilter, StringComparison.OrdinalIgnoreCase))
                        continue;

                    entries.Add(new ReplayCatalogEntry(
                        file,
                        Path.GetFileName(file),
                        replay.BeatmapHash,
                        replay.BeatmapTitle,
                        replay.DifficultyName,
                        replay.PlayerName,
                        replay.KeyCount,
                        replay.Rate,
                        replay.Score,
                        replay.Accuracy,
                        replay.Grade,
                        replay.MissCount,
                        replay.Markers?.Count ?? 0,
                        replay.FormatVersion,
                        replay.PlayedAtUtc));
                }
                catch
                {
                    // Ignorar replays corruptos sin tumbar el catálogo
                }
            }

            entries.Sort((a, b) => b.PlayedAtUtc.CompareTo(a.PlayedAtUtc));
            return entries;
        }

        /// <summary>
        /// Guarda un replay dentro de la carpeta de replays protegiendo contra path traversal.
        /// </summary>
        public string SaveReplaySafe(ManiaReplay replay, string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                throw new ArgumentException("File name must not be empty.", nameof(fileName));

            string safeName = Path.GetFileName(fileName);
            foreach (char bad in Path.GetInvalidFileNameChars())
                safeName = safeName.Replace(bad, '_');
            if (!safeName.EndsWith(".nsr", StringComparison.OrdinalIgnoreCase))
                safeName += ".nsr";

            Directory.CreateDirectory(_replaysDirectory);
            string target = Path.GetFullPath(Path.Combine(_replaysDirectory, safeName));
            string rootPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_replaysDirectory)) + Path.DirectorySeparatorChar;
            if (!target.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Path traversal detected in replay target path.");

            NsrReplayCodec.Save(target, replay);
            return target;
        }

        /// <summary>
        /// Importa un archivo .osr externo en modo estrictamente solo lectura y devuelve el ManiaReplay decodificado.
        /// </summary>
        public static ManiaReplay ImportOsrReadOnly(string osrPath, int keyCount = 4)
        {
            if (string.IsNullOrWhiteSpace(osrPath) || !File.Exists(osrPath))
                throw new FileNotFoundException("Archivo .osr no encontrado.", osrPath);

            using var fs = new FileStream(osrPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var replay = OsrReplayDecoder.Decode(fs);
            if (replay.KeyCount <= 0) replay.KeyCount = keyCount;
            return replay;
        }
    }
}
