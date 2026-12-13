#nullable enable

using Nullscent.Beatmap;
using Nullscent.IO;
using System.Threading;
using Nullscent.Rulesets.Mania.Difficulty;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Nullscent.UI
{
    internal enum BeatmapScanPhase { Discovering, Parsing, Finalizing, Complete }

    internal sealed record BeatmapScanProgress(
        BeatmapScanPhase Phase,
        int Current,
        int Total,
        TimeSpan Elapsed,
        TimeSpan? EstimatedRemaining);

    /// <summary>
    /// Escanea directorios de beatmaps de forma asíncrona.
    /// Agrupa beatmaps por BeatmapSetID y carga metadatos rápidamente.
    /// </summary>
    public static class BeatmapScanner
    {
        private static readonly System.Threading.SemaphoreSlim ScanGate = new(1);
        private sealed record CachedChart(long Length, DateTime WriteTime, Beatmap.Beatmap Metadata, ManiaStarRatings? Stars);

        // Scans can overlap when returning from gameplay or importing songs.
        private static readonly ConcurrentDictionary<string, CachedChart> ChartCache
            = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Escanea un directorio de forma asíncrona y retorna lista de beatmap sets.
        /// </summary>
        /// <param name="songsDirectory">Directorio raíz donde buscar beatmaps</param>
        /// <param name="progressCallback">Callback opcional para reportar progreso (current, total)</param>
        /// <returns>Lista de beatmap sets encontrados</returns>
        public static Task<List<BeatmapSet>> ScanDirectoryAsync(string songsDirectory, Action<int, int>? progressCallback = null) =>
            ScanLibrariesAsync(songsDirectory, null, progressCallback);

        internal static async Task<List<BeatmapSet>> ScanLibrariesAsync(string local, string? external,
            Action<int, int>? progress = null, CancellationToken cancellation = default,
            Action<BeatmapScanProgress>? detailedProgress = null)
        {
            await ScanGate.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                return await Task.Run(() => ScanDirectories(local, external, progress, cancellation, detailedProgress), cancellation)
                    .ConfigureAwait(false);
            }
            finally { ScanGate.Release(); }
        }

        private static List<BeatmapSet> ScanDirectories(string local, string? external,
            Action<int, int>? progressCallback, CancellationToken cancellation,
            Action<BeatmapScanProgress>? detailedProgress)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            void Report(BeatmapScanPhase phase, int current, int total, TimeSpan? eta = null) =>
                detailedProgress?.Invoke(new BeatmapScanProgress(phase, current, total, clock.Elapsed, eta));

            Report(BeatmapScanPhase.Discovering, 0, 0);
            // Prefer the original stable source to an identical local copy when both are playable.
            var roots = new[] { external, local }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
            var osuFiles = new List<string>();
            int discoveryUpdates = 0;
            TimeSpan lastDiscoveryUpdate = TimeSpan.Zero;
            foreach (string root in roots)
            {
                foreach (string file in StableLibrary.EnumerateMaps(root))
                {
                    cancellation.ThrowIfCancellationRequested();
                    osuFiles.Add(file);
                    // Avoid flooding the UI thread's shared progress snapshot during huge library walks.
                    discoveryUpdates++;
                    if (discoveryUpdates >= 64 || clock.Elapsed - lastDiscoveryUpdate >= TimeSpan.FromMilliseconds(200))
                    {
                        Report(BeatmapScanPhase.Discovering, osuFiles.Count, 0);
                        discoveryUpdates = 0;
                        lastDiscoveryUpdate = clock.Elapsed;
                    }
                }
            }
            Report(BeatmapScanPhase.Parsing, 0, osuFiles.Count);
            var parseClock = System.Diagnostics.Stopwatch.StartNew();
            var contents = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int skipped = 0;

            // Parsear metadatos de cada archivo
            var beatmaps = new List<(string FilePath, Beatmap.Beatmap Metadata, ManiaStarRatings? Stars)>();
            int processed = 0;

            foreach (var filePath in osuFiles)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(filePath);
                    if (!ChartCache.TryGetValue(filePath, out var cached) ||
                        cached.Length != info.Length || cached.WriteTime != info.LastWriteTimeUtc)
                    {
                        var (map, stars) = BeatmapParser.ReadForSongSelect(filePath, hash =>
                            cached?.Metadata.Hash == hash ? (true, cached.Stars) : (false, null));
                        cached = new CachedChart(info.Length, info.LastWriteTimeUtc, map, stars);
                        ChartCache[filePath] = cached;
                    }

                    var beatmap = cached.Metadata;
                    if (beatmap.Metadata.Mode != 3) continue;
                    var entry = (filePath, beatmap, cached.Stars);
                    if (contents.TryAdd(beatmap.Hash, beatmaps.Count))
                        beatmaps.Add(entry);
                    else if (!HasAudio(beatmaps[contents[beatmap.Hash]].Metadata) && HasAudio(beatmap))
                        beatmaps[contents[beatmap.Hash]] = entry;
                }
                catch (Exception ex)
                {
                    if (skipped++ < 5)
                        Console.WriteLine($"[BeatmapScanner] {Path.GetFileName(filePath)}: {ex.Message}");
                }
                finally
                {
                    processed++;
                    progressCallback?.Invoke(processed, osuFiles.Count);
                    double rate = processed / Math.Max(parseClock.Elapsed.TotalSeconds, 0.001);
                    TimeSpan? eta = rate > 0 && osuFiles.Count > processed
                        ? TimeSpan.FromSeconds((osuFiles.Count - processed) / rate)
                        : TimeSpan.Zero;
                    Report(BeatmapScanPhase.Parsing, processed, osuFiles.Count, eta);
                }
            }

            if (skipped > 0) Console.WriteLine($"[BeatmapScanner] No se pudieron leer {skipped} archivos.");
            Report(BeatmapScanPhase.Finalizing, osuFiles.Count, osuFiles.Count);
            // Agrupar por BeatmapSetID
            var groupedBeatmaps = beatmaps
                .GroupBy(b => b.Metadata.Metadata.BeatmapSetID > 0
                    ? $"set:{b.Metadata.Metadata.BeatmapSetID}"
                    : b.Metadata.Directory, StringComparer.OrdinalIgnoreCase)
                .ToList();

            Console.WriteLine($"[BeatmapScanner] Found {groupedBeatmaps.Count} beatmap sets");

            // Crear BeatmapSet objects
            var beatmapSets = new List<BeatmapSet>();

            foreach (var group in groupedBeatmaps)
            {
                var firstBeatmap = group.First().Metadata;

                var set = new BeatmapSet
                {
                    BeatmapSetID = firstBeatmap.Metadata.BeatmapSetID,
                    Directory = firstBeatmap.Directory,
                    Title = firstBeatmap.Metadata.Title,
                    TitleUnicode = firstBeatmap.Metadata.TitleUnicode,
                    Artist = firstBeatmap.Metadata.Artist,
                    ArtistUnicode = firstBeatmap.Metadata.ArtistUnicode,
                    Creator = firstBeatmap.Metadata.Creator
                };

                // Crear difficulties
                foreach (var (filePath, beatmap, stars) in group)
                {
                    var difficulty = new BeatmapDifficulty
                    {
                        Hash = beatmap.Hash,
                        FilePath = filePath,
                        DifficultyName = beatmap.Metadata.Version,
                        KeyCount = beatmap.KeyCount,
                        OverallDifficulty = beatmap.OverallDifficulty,
                        HPDrainRate = beatmap.HPDrainRate,
                        BPM = beatmap.MostCommonBPM,
                        Length = beatmap.TotalLength,
                        ObjectCount = beatmap.QuickObjectCount ?? beatmap.HitObjects.Count,
                        BeatmapID = beatmap.Metadata.BeatmapID,
                        AudioFilename = beatmap.Metadata.AudioFilename,
                        PreviewTime = beatmap.Metadata.PreviewTime,
                        StarRatings = stars
                    };

                    set.Difficulties.Add(difficulty);
                }

                set.Difficulties = set.Difficulties
                    .OrderBy(difficulty => difficulty.StarRatings?.Normal ?? double.PositiveInfinity)
                    .ThenBy(difficulty => difficulty.OverallDifficulty)
                    .ToList();

                beatmapSets.Add(set);
            }

            // Ordenar sets por artista + título
            beatmapSets.Sort((a, b) =>
            {
                int artistCompare = string.Compare(a.DisplayArtist, b.DisplayArtist, StringComparison.OrdinalIgnoreCase);
                return artistCompare != 0 ? artistCompare : string.Compare(a.DisplayTitle, b.DisplayTitle, StringComparison.OrdinalIgnoreCase);
            });

            Console.WriteLine($"[BeatmapScanner] Scan complete: {beatmapSets.Count} sets ready");
            return beatmapSets;
        }

        private static bool HasAudio(Beatmap.Beatmap map) =>
            !string.IsNullOrWhiteSpace(map.Metadata.AudioFilename) &&
            File.Exists(Path.Combine(map.Directory, map.Metadata.AudioFilename));
    }
}
