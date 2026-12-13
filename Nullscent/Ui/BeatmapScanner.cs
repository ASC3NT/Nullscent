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
    /// Escanea directorios de beatmaps de forma asíncrona con caché persistente en disco.
    /// Tras la primera carga, los inicios posteriores cargan directamente desde el índice en caché;
    /// F5 o cambios en la biblioteca realizan un escaneo incremental en paralelo.
    /// </summary>
    public static class BeatmapScanner
    {
        private static readonly SemaphoreSlim ScanGate = new(1);

        // Scans can overlap when returning from gameplay or importing songs.
        private static readonly ConcurrentDictionary<string, CachedBeatmapEntry> ChartCache
            = new(StringComparer.OrdinalIgnoreCase);

        public static Task<List<BeatmapSet>> ScanDirectoryAsync(string songsDirectory, Action<int, int>? progressCallback = null) =>
            ScanLibrariesAsync(songsDirectory, null, progressCallback);

        internal static async Task<List<BeatmapSet>> ScanLibrariesAsync(string local, string? external,
            Action<int, int>? progress = null, CancellationToken cancellation = default,
            Action<BeatmapScanProgress>? detailedProgress = null,
            bool forceRescan = false,
            string? cachePath = null)
        {
            await ScanGate.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                return await Task.Run(() => ScanDirectories(local, external, progress, cancellation, detailedProgress, forceRescan, cachePath), cancellation)
                    .ConfigureAwait(false);
            }
            finally { ScanGate.Release(); }
        }

        private static List<BeatmapSet> ScanDirectories(string local, string? external,
            Action<int, int>? progressCallback, CancellationToken cancellation,
            Action<BeatmapScanProgress>? detailedProgress,
            bool forceRescan,
            string? cachePath)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            void Report(BeatmapScanPhase phase, int current, int total, TimeSpan? eta = null) =>
                detailedProgress?.Invoke(new BeatmapScanProgress(phase, current, total, clock.Elapsed, eta));

            PersistentBeatmapCache? diskCache = null;
            if (!string.IsNullOrWhiteSpace(cachePath))
            {
                diskCache = BeatmapLibraryCache.TryLoad(cachePath);
                if (diskCache != null)
                {
                    foreach (var entry in diskCache.Entries)
                    {
                        if (!string.IsNullOrEmpty(entry.FilePath))
                            ChartCache[entry.FilePath] = entry;
                    }

                    if (!forceRescan && diskCache.Entries.Count > 0 && BeatmapLibraryCache.MatchesRoots(diskCache, local, external))
                    {
                        Report(BeatmapScanPhase.Finalizing, diskCache.Entries.Count, diskCache.Entries.Count, TimeSpan.Zero);
                        var cachedSets = BuildSetsFromEntries(diskCache.Entries);
                        Console.WriteLine($"[BeatmapScanner] Loaded {cachedSets.Count} sets instantly from disk cache ({diskCache.Entries.Count} entries) in {clock.ElapsedMilliseconds}ms");
                        return cachedSets;
                    }
                }
            }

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
            var parsedEntries = new CachedBeatmapEntry?[osuFiles.Count];
            int processed = 0;
            int skipped = 0;
            long lastReportTicks = 0;
            long reportIntervalTicks = System.Diagnostics.Stopwatch.Frequency / 15; // ~15 UI updates/sec max

            var parallelOptions = new ParallelOptions
            {
                CancellationToken = cancellation,
                MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1)
            };

            Parallel.For(0, osuFiles.Count, parallelOptions, index =>
            {
                string filePath = osuFiles[index];
                try
                {
                    var info = new FileInfo(filePath);
                    long ticks = info.LastWriteTimeUtc.Ticks;
                    if (!ChartCache.TryGetValue(filePath, out var cached) ||
                        cached.FileLength != info.Length || cached.LastWriteTimeUtcTicks != ticks)
                    {
                        var (map, stars) = BeatmapParser.ReadForSongSelect(filePath, hash =>
                            cached != null && cached.Mode == 3 && cached.Hash == hash
                                ? (true, cached.ToStarRatings())
                                : (false, null));
                        cached = CachedBeatmapEntry.FromBeatmap(filePath, info.Length, info.LastWriteTimeUtc, map, stars);
                        ChartCache[filePath] = cached;
                    }
                    parsedEntries[index] = cached;
                }
                catch (Exception ex)
                {
                    if (Interlocked.Increment(ref skipped) <= 5)
                        Console.WriteLine($"[BeatmapScanner] {Path.GetFileName(filePath)}: {ex.Message}");
                }
                finally
                {
                    int done = Interlocked.Increment(ref processed);
                    progressCallback?.Invoke(done, osuFiles.Count);
                    long nowTicks = parseClock.ElapsedTicks;
                    long prevTicks = Volatile.Read(ref lastReportTicks);
                    if (done == osuFiles.Count || nowTicks - prevTicks >= reportIntervalTicks)
                    {
                        if (done == osuFiles.Count || Interlocked.CompareExchange(ref lastReportTicks, nowTicks, prevTicks) == prevTicks)
                        {
                            double rate = done / Math.Max(parseClock.Elapsed.TotalSeconds, 0.001);
                            TimeSpan? eta = rate > 0 && osuFiles.Count > done
                                ? TimeSpan.FromSeconds((osuFiles.Count - done) / rate)
                                : TimeSpan.Zero;
                            Report(BeatmapScanPhase.Parsing, done, osuFiles.Count, eta);
                        }
                    }
                }
            });

            if (skipped > 0) Console.WriteLine($"[BeatmapScanner] No se pudieron leer {skipped} archivos.");
            Report(BeatmapScanPhase.Finalizing, osuFiles.Count, osuFiles.Count);

            var validEntries = new List<CachedBeatmapEntry>(osuFiles.Count);
            for (int i = 0; i < parsedEntries.Length; i++)
            {
                if (parsedEntries[i] is { } entry)
                    validEntries.Add(entry);
            }

            if (!string.IsNullOrWhiteSpace(cachePath))
            {
                var updatedCache = new PersistentBeatmapCache
                {
                    Version = PersistentBeatmapCache.CurrentVersion,
                    LocalRoot = BeatmapLibraryCache.NormalizeRoot(local),
                    ExternalRoot = string.IsNullOrWhiteSpace(external) ? null : BeatmapLibraryCache.NormalizeRoot(external),
                    Entries = validEntries
                };
                BeatmapLibraryCache.TrySave(cachePath, updatedCache);
            }

            var beatmapSets = BuildSetsFromEntries(validEntries);
            Console.WriteLine($"[BeatmapScanner] Scan complete: {beatmapSets.Count} sets ready in {clock.ElapsedMilliseconds}ms");
            return beatmapSets;
        }

        private static List<BeatmapSet> BuildSetsFromEntries(List<CachedBeatmapEntry> entries)
        {
            var contents = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var maniaEntries = new List<CachedBeatmapEntry>();

            foreach (var entry in entries)
            {
                if (entry.Mode != 3) continue;
                if (contents.TryAdd(entry.Hash, maniaEntries.Count))
                    maniaEntries.Add(entry);
                else if (!HasAudio(maniaEntries[contents[entry.Hash]]) && HasAudio(entry))
                    maniaEntries[contents[entry.Hash]] = entry;
            }

            var groupedBeatmaps = maniaEntries
                .GroupBy(b => b.BeatmapSetID > 0
                    ? $"set:{b.BeatmapSetID}"
                    : b.Directory, StringComparer.OrdinalIgnoreCase)
                .ToList();

            Console.WriteLine($"[BeatmapScanner] Found {groupedBeatmaps.Count} beatmap sets");

            var beatmapSets = new List<BeatmapSet>(groupedBeatmaps.Count);
            foreach (var group in groupedBeatmaps)
            {
                var first = group.First();
                var set = new BeatmapSet
                {
                    BeatmapSetID = first.BeatmapSetID,
                    Directory = first.Directory,
                    Title = first.Title,
                    TitleUnicode = first.TitleUnicode,
                    Artist = first.Artist,
                    ArtistUnicode = first.ArtistUnicode,
                    Creator = first.Creator
                };

                foreach (var entry in group)
                {
                    set.Difficulties.Add(new BeatmapDifficulty
                    {
                        Hash = entry.Hash,
                        FilePath = entry.FilePath,
                        DifficultyName = entry.DifficultyName,
                        KeyCount = entry.KeyCount,
                        OverallDifficulty = entry.OverallDifficulty,
                        HPDrainRate = entry.HPDrainRate,
                        BPM = entry.BPM,
                        Length = entry.Length,
                        ObjectCount = entry.ObjectCount,
                        BeatmapID = entry.BeatmapID,
                        AudioFilename = entry.AudioFilename,
                        PreviewTime = entry.PreviewTime,
                        StarRatings = entry.ToStarRatings()
                    });
                }

                set.Difficulties = set.Difficulties
                    .OrderBy(difficulty => difficulty.StarRatings?.Normal ?? double.PositiveInfinity)
                    .ThenBy(difficulty => difficulty.OverallDifficulty)
                    .ToList();

                beatmapSets.Add(set);
            }

            beatmapSets.Sort((a, b) =>
            {
                int artistCompare = string.Compare(a.DisplayArtist, b.DisplayArtist, StringComparison.OrdinalIgnoreCase);
                return artistCompare != 0 ? artistCompare : string.Compare(a.DisplayTitle, b.DisplayTitle, StringComparison.OrdinalIgnoreCase);
            });

            return beatmapSets;
        }

        private static bool HasAudio(CachedBeatmapEntry entry) =>
            !string.IsNullOrWhiteSpace(entry.AudioFilename) &&
            File.Exists(Path.Combine(entry.Directory, entry.AudioFilename));
    }
}
