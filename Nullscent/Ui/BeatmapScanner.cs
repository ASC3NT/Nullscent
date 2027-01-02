#nullable enable

using Nullscent.Beatmap;
using Nullscent.Core.Library;
using Nullscent.IO;
using System.Threading;
using Nullscent.Rulesets.Mania.Difficulty;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Nullscent.UI
{
    internal enum BeatmapScanPhase { Discovering, Rating, Finalizing, Complete }

    internal sealed record BeatmapScanProgress(
        BeatmapScanPhase Phase,
        int Current,
        int Total,
        TimeSpan Elapsed,
        TimeSpan? EstimatedRemaining);


    public static class BeatmapScanner
    {
        private static LibraryMetricsSnapshot? _lastMetrics;
        public static LibraryMetricsSnapshot? LastMetrics => Volatile.Read(ref _lastMetrics);

        public static Task<List<BeatmapSet>> ScanDirectoryAsync(string songsDirectory, Action<int, int>? progressCallback = null) =>
            ScanLibrariesAsync(songsDirectory, null, progressCallback);

        internal static Task<List<BeatmapSet>> ScanLibrariesAsync(string local, string? external,
            Action<int, int>? progress = null, CancellationToken cancellation = default,
            Action<BeatmapScanProgress>? detailedProgress = null, bool forceRescan = false, string? cachePath = null,
            string? stableDatabase = null, BeatmapScanActivity? activity = null,
            Action<List<BeatmapSet>>? publish = null) =>
            Task.Factory.StartNew(() =>
            {
                // One low-priority worker; don't tie drive concurrency to CPU count.
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                return ScanDirectories(local, external, progress, cancellation, detailedProgress,
                    forceRescan, cachePath, stableDatabase, activity, publish);
            }, cancellation, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        private static List<BeatmapSet> ScanDirectories(string local, string? external,
            Action<int, int>? progress, CancellationToken cancellation,
            Action<BeatmapScanProgress>? detailedProgress, bool forceRescan, string? cachePath,
            string? stableDatabase, BeatmapScanActivity? activity, Action<List<BeatmapSet>>? publish)
        {
            var clock = Stopwatch.StartNew();
            var entries = new List<CachedBeatmapEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var availableAudio = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (external != null) external = BeatmapLibraryCache.NormalizeRoot(external);
            var worker = activity ?? new BeatmapScanActivity();
            List<BeatmapSet>? latest = null;
            bool published = false;
            int skipped = 0;
            int dbHits = 0;
            int chartReads = 0;
            int cacheHits = 0;
            long bytesRead = 0;
            double timeToUsableMs = 0;
            TimeSpan lastPublish = TimeSpan.Zero;
            IReadOnlyDictionary<string, List<string>>? stableCollections = null;
            if (!string.IsNullOrWhiteSpace(stableDatabase))
            {
                string? stableDir = Path.GetDirectoryName(stableDatabase);
                if (!string.IsNullOrWhiteSpace(stableDir))
                {
                    var colRes = StableCollectionDatabase.Read(Path.Combine(stableDir, "collection.db"), cancellation);
                    if (colRes.CollectionsByHash.Count > 0)
                        stableCollections = colRes.CollectionsByHash;
                    bytesRead += colRes.BytesRead;
                }
            }

            void Report(BeatmapScanPhase phase, int current, int total, TimeSpan? eta = null) =>
                detailedProgress?.Invoke(new BeatmapScanProgress(phase, current, total, clock.Elapsed, eta));

            void Publish(bool force)
            {
                if (!force && (publish == null ||
                    (published && clock.Elapsed - lastPublish < TimeSpan.FromSeconds(2))))
                    return;

                worker.Run(() => latest = BuildSetsFromEntries(entries, availableAudio, local, external, stableCollections), cancellation);
                if (!force && latest!.Count == 0)
                    return;
                if (!published)
                {
                    timeToUsableMs = clock.Elapsed.TotalMilliseconds;
                    Console.WriteLine($"[BeatmapScanner] First list: {latest!.Count} sets in {clock.ElapsedMilliseconds}ms");
                }
                published = true;
                lastPublish = clock.Elapsed;
                publish?.Invoke(latest!);
            }

            void Save()
            {
                if (string.IsNullOrWhiteSpace(cachePath))
                    return;
                var cachePayload = new PersistentBeatmapCache
                {
                    RatingAlgorithmVersion = PersistentBeatmapCache.CurrentRatingAlgorithmVersion,
                    LocalRoot = BeatmapLibraryCache.NormalizeRoot(local),
                    ExternalRoot = external == null ? null : BeatmapLibraryCache.NormalizeRoot(external),
                    Entries = entries
                };
                worker.Run(() => LibraryCacheV2.TrySave(cachePath, cachePayload), cancellation);
            }

            PersistentBeatmapCache? disk = null;
            if (!string.IsNullOrWhiteSpace(cachePath))
                worker.Run(() =>
                {
                    disk = LibraryCacheV2.TryLoad(cachePath, external, out long cacheBytes, out _);
                    bytesRead += cacheBytes;
                }, cancellation);
            bool matchingCache = disk != null && BeatmapLibraryCache.MatchesRoots(disk, local, external);
            bool ratingsCompatible = disk?.RatingAlgorithmVersion == PersistentBeatmapCache.CurrentRatingAlgorithmVersion;
            string? normalizedExternal = string.IsNullOrWhiteSpace(external) ? null : BeatmapLibraryCache.NormalizeRoot(external);
            bool sameExternalRoot = disk != null && string.Equals(disk.ExternalRoot, normalizedExternal, StringComparison.OrdinalIgnoreCase);
            bool skipExternalDiscovery = !matchingCache && !forceRescan && sameExternalRoot && normalizedExternal != null
                && disk!.Entries.Any(e => !string.IsNullOrEmpty(e.FilePath) && StableLibrary.Contains(normalizedExternal, e.FilePath));
            var previous = new Dictionary<string, CachedBeatmapEntry>(StringComparer.OrdinalIgnoreCase);
            if (disk != null)
            {
                foreach (var entry in disk.Entries)
                    if (!string.IsNullOrEmpty(entry.FilePath))
                    {
                        if (!ratingsCompatible && entry.Mode == 3)
                        {
                            entry.StarNormal = null;
                            entry.StarHalfTime = null;
                            entry.StarDoubleTime = null;
                            entry.RatingChecked = false;
                        }
                        previous[entry.FilePath] = entry;
                    }
            }

            bool needsDiscovery = !matchingCache || forceRescan || previous.Count == 0;
            if (!needsDiscovery)
            {
                entries.AddRange(previous.Values);
                Publish(force: true);
            }
            else
            {
                Report(BeatmapScanPhase.Discovering, 0, 0);
                Dictionary<string, CachedBeatmapEntry>? hints = null;
                bool hintsAttempted = false;
                // A warm refresh opens osu!.db only upon finding an uncached or changed chart.
                // Large new packs can then skip parsing unchanged non-mania files entirely.
                bool warmRefresh = forceRescan && matchingCache && previous.Count > 0;
                if (skipExternalDiscovery)
                {
                    foreach (var entry in previous.Values)
                        if (StableLibrary.Contains(normalizedExternal!, entry.FilePath))
                        {
                            entries.Add(entry);
                            seen.Add(entry.FilePath);
                        }
                }
                // Arranque rápido desde osu!.db: leer un único archivo secuencial y publicar toda la biblioteca
                // Mania en Song Select inmediatamente (~100-250 ms) antes de recorrer carpetas en disco.
                bool instantDbPublished = false;
                if (!skipExternalDiscovery && !warmRefresh && external != null && stableDatabase != null &&
                    Directory.Exists(external) && File.Exists(stableDatabase))
                {
                    hintsAttempted = true;
                    worker.Run(() =>
                    {
                        hints = StableBeatmapDatabase.Read(stableDatabase, external, cancellation);
                        if (hints.Count > 0)
                        {
                            var previousByHash = new Dictionary<string, CachedBeatmapEntry>(StringComparer.OrdinalIgnoreCase);
                            foreach (var p in previous.Values)
                                if (p.Mode == 3 && !string.IsNullOrEmpty(p.Hash))
                                    previousByHash.TryAdd(p.Hash, p);

                            var dbPreview = new List<CachedBeatmapEntry>(hints.Count);
                            foreach (var h in hints.Values)
                            {
                                if (h.Mode != 3) continue;
                                if (!string.IsNullOrEmpty(h.Hash) && previousByHash.TryGetValue(h.Hash, out var cachedByHash))
                                {
                                    h.StarNormal ??= cachedByHash.StarNormal;
                                    h.StarHalfTime ??= cachedByHash.StarHalfTime;
                                    h.StarDoubleTime ??= cachedByHash.StarDoubleTime;
                                    h.RatingChecked = h.RatingChecked || cachedByHash.RatingChecked;
                                    h.BackgroundFilename ??= cachedByHash.BackgroundFilename;
                                }
                                dbPreview.Add(h);
                            }

                            if (dbPreview.Count > 0)
                            {
                                latest = BuildSetsFromEntries(dbPreview, availableAudio, local, external, stableCollections);
                                if (latest.Count > 0)
                                {
                                    timeToUsableMs = clock.Elapsed.TotalMilliseconds;
                                    published = true;
                                    instantDbPublished = true;
                                    lastPublish = clock.Elapsed;
                                    Console.WriteLine($"[BeatmapScanner] Instant osu!.db list: {latest.Count} sets ({dbPreview.Count} mania charts) in {clock.ElapsedMilliseconds}ms");
                                    publish?.Invoke(latest);
                                }
                            }
                        }
                    }, cancellation);
                }

                IEnumerable<string> roots = skipExternalDiscovery
                    ? new[] { local }
                    : new[] { external, local }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (string root in roots)
                {
                    if (forceRescan)
                        worker.Run(() =>
                        {
                            if (!Directory.Exists(root))
                                throw new DirectoryNotFoundException($"Biblioteca no disponible: {root}");
                        }, cancellation);
                    using var files = StableLibrary.EnumerateMapFiles(root).GetEnumerator();
                    bool hasFile = false;
                    while (true)
                    {
                        worker.Run(() => hasFile = files.MoveNext(), cancellation);
                        if (!hasFile)
                            break;
                        var file = files.Current;
                        worker.Run(() =>
                        {
                            try
                            {
                                if (!seen.Add(file.FullName))
                                    return;

                                long ticks = file.LastWriteTimeUtc.Ticks;
                                long length = file.Length;
                                previous.TryGetValue(file.FullName, out var old);
                                CachedBeatmapEntry entry;
                                if (old != null && old.FileLength == length && old.LastWriteTimeUtcTicks == ticks)
                                {
                                    entry = old;
                                    cacheHits++;
                                }
                                else
                                {
                                    if (root == external && stableDatabase != null && !hintsAttempted)
                                    {
                                        hintsAttempted = true;
                                        hints = StableBeatmapDatabase.Read(stableDatabase, root, cancellation);
                                    }
                                    if (root == external && hints != null && hints.TryGetValue(file.FullName, out var hint) &&
                                        hint.LastWriteTimeUtcTicks == ticks && ticks > 0)
                                    {
                                        hint.FileLength = length;
                                        entries.Add(hint);
                                        dbHits++;
                                        return;
                                    }
                                    chartReads++;
                                    var (map, stars) = BeatmapParser.ReadForSongSelect(file.FullName,
                                        hash => (true, old?.Hash.Equals(hash, StringComparison.OrdinalIgnoreCase) == true
                                            ? old.ToStarRatings() : null), skipNonMania: true);
                                    entry = CachedBeatmapEntry.FromBeatmap(file.FullName, length, file.LastWriteTimeUtc, map, stars,
                                        ratingChecked: stars.HasValue);
                                }
                                entries.Add(entry);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                            {
                                // A transient lock on a changed file is not a deletion.
                                if (warmRefresh && previous.TryGetValue(file.FullName, out var cached))
                                    entries.Add(cached);
                                if (++skipped <= 5)
                                    Console.WriteLine($"[BeatmapScanner] {file.Name}: {ex.Message}");
                            }
                        }, cancellation);

                        int processed = entries.Count + skipped;
                        if ((processed & 63) == 0)
                            Report(BeatmapScanPhase.Discovering, processed, 0);
                        // A partial directory walk must never replace a working carousel or an instant osu!.db snapshot.
                        if (!forceRescan && !instantDbPublished && (published || entries.Count > 0 && entries[^1].Mode == 3))
                            Publish(force: false);
                    }
                }
                Publish(force: true);
                Report(BeatmapScanPhase.Finalizing, entries.Count, entries.Count);
                Console.WriteLine($"[BeatmapScanner] Metadata ready in {clock.ElapsedMilliseconds}ms: " +
                    $"{entries.Count} indexed, {dbHits} reused from osu!.db, {chartReads} chart reads, {skipped} errors.");
                if (!matchingCache || !ratingsCompatible || chartReads != 0 || dbHits != 0 || entries.Count != previous.Count)
                    Save();
            }

            var queued = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            worker.Run(() =>
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    if (NeedsRating(entry))
                        queued.TryAdd(entry.FilePath, i);
                }
            }, cancellation);
            int pending = queued.Count;

            if (pending > 0)
            {
                worker.WaitUntilReady(cancellation);
                var ratedByHash = new Dictionary<string, ManiaStarRatings?>(StringComparer.OrdinalIgnoreCase);
                worker.Run(() =>
                {
                    foreach (var entry in entries)
                        if (entry.Mode == 3 && entry.Hash.Length > 0 && entry.ToStarRatings() is { } stars)
                            ratedByHash.TryAdd(entry.Hash, stars);
                }, cancellation);

                int cursor = 0;
                int processed = 0;
                int ratingReads = 0;
                var ratingClock = new Stopwatch();
                TimeSpan lastSave = clock.Elapsed;
                while (processed < pending)
                {
                    worker.WaitUntilReady(cancellation);
                    int index;
                    string? priority = Volatile.Read(ref worker.PriorityPath);
                    if (priority != null && queued.Remove(priority, out int selected))
                    {
                        index = selected;
                    }
                    else
                    {
                        while (!queued.Remove(entries[cursor].FilePath, out _))
                            cursor++;
                        index = cursor++;
                    }

                    worker.Run(() =>
                    {
                        ratingClock.Start();
                        var entry = entries[index];
                        try
                        {
                            var info = new FileInfo(entry.FilePath);
                            long fileLength = info.Length;
                            long fileStamp = info.LastWriteTimeUtc.Ticks;
                            ratingReads++;
                            if (entry.Tags == null && (entry.RatingChecked || entry.ToStarRatings().HasValue) &&
                                fileLength == entry.FileLength && fileStamp == entry.LastWriteTimeUtcTicks)
                            {
                                var metadata = BeatmapParser.ReadSongMedia(entry.FilePath).Metadata;
                                entry.Tags = metadata.Tags;
                                entry.BackgroundFilename = metadata.BackgroundFilename;
                                return;
                            }
                            var (map, stars) = BeatmapParser.ReadForSongSelect(
                                entry.FilePath, hash => ratedByHash.TryGetValue(hash, out var cached)
                                    ? (true, cached) : (false, null), skipNonMania: true);
                            info.Refresh();
                            if (!info.Exists || info.Length != fileLength || info.LastWriteTimeUtc.Ticks != fileStamp)
                                return;
                            var updated = CachedBeatmapEntry.FromBeatmap(entry.FilePath, info.Length, info.LastWriteTimeUtc, map, stars);
                            entries[index] = updated;
                            if (updated.Mode == 3 && updated.Hash.Length > 0)
                                ratedByHash[updated.Hash] = stars;
                            if (updated.AudioFilename != entry.AudioFilename)
                                availableAudio.Remove(entry.FilePath);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                        {
                            if (++skipped <= 5)
                                Console.WriteLine($"[BeatmapScanner] {Path.GetFileName(entry.FilePath)}: {ex.Message}");
                            if (ex is FileNotFoundException or DirectoryNotFoundException)
                                entries[index] = new CachedBeatmapEntry { FilePath = entry.FilePath };
                        }
                        finally { ratingClock.Stop(); }
                    }, cancellation);

                    processed++;
                    progress?.Invoke(processed, pending);
                    if (processed == 1 || (processed & 15) == 0 || processed == pending)
                    {
                        double remaining = ratingClock.Elapsed.TotalSeconds * (pending - processed) / processed;
                        Report(BeatmapScanPhase.Rating, processed, pending, TimeSpan.FromSeconds(remaining));
                    }
                    Publish(force: false);
                    if (clock.Elapsed - lastSave >= TimeSpan.FromSeconds(30))
                    {
                        Save();
                        lastSave = clock.Elapsed;
                    }
                }
                Publish(force: true);
                Save();
                Console.WriteLine($"[BeatmapScanner] Ratings complete: {processed} checked, {ratingReads} reads, {ratingClock.ElapsedMilliseconds}ms.");
            }

            Report(BeatmapScanPhase.Complete, entries.Count, entries.Count, TimeSpan.Zero);
            Volatile.Write(ref _lastMetrics, new LibraryMetricsSnapshot
            {
                TimeToUsableMs = timeToUsableMs > 0 ? timeToUsableMs : clock.Elapsed.TotalMilliseconds,
                FullIndexMs = clock.Elapsed.TotalMilliseconds,
                ColdStart = disk == null,
                OsuFilesOpened = chartReads,
                BytesRead = bytesRead,
                ExternalDbReused = dbHits,
                CacheHits = !needsDiscovery ? entries.Count : cacheHits,
                CacheMisses = chartReads + dbHits,
                OfflineProviders = external != null && !Directory.Exists(external) ? 1 : 0
            });
            return latest!;
        }

        private static bool NeedsRating(CachedBeatmapEntry entry) =>
            entry.Mode == 3 && (entry.Tags == null || entry.KeyCount is >= 1 and <= 18 &&
            !entry.RatingChecked && !entry.ToStarRatings().HasValue);

        internal static List<BeatmapSet> BuildSetsFromEntries(List<CachedBeatmapEntry> entries,
            Dictionary<string, bool> availableAudio, string? local, string? external,
            IReadOnlyDictionary<string, List<string>>? stableCollections = null)
        {
            var contents = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var maniaEntries = new List<CachedBeatmapEntry>();
            var locationsByIndex = new List<List<BeatmapLocation>>();
            var stableIds = new Dictionary<(int, int, string, string, string), int>();

            BeatmapLocation MakeLocation(CachedBeatmapEntry e)
            {
                bool isStable = external != null && StableLibrary.Contains(external, e.FilePath);
                return new BeatmapLocation(
                    e.FilePath,
                    e.Directory,
                    isStable ? LibraryProviderKind.OsuStable : LibraryProviderKind.NullscentLocal,
                    isStable ? "osu:stable" : "nullscent:local",
                    e.FileLength,
                    e.LastWriteTimeUtcTicks,
                    true);
            }

            bool HasAudio(CachedBeatmapEntry entry)
            {
                if (!availableAudio.TryGetValue(entry.FilePath, out bool exists))
                {
                    exists = File.Exists(BeatmapMediaPath.Resolve(entry.Directory, entry.AudioFilename));
                    availableAudio[entry.FilePath] = exists;
                }
                return exists;
            }

            foreach (var entry in entries)
            {
                if (entry.Mode != 3) continue;
                bool stableEntry = external != null && entry.BeatmapID > 0 && entry.BeatmapSetID > 0 &&
                    StableLibrary.Contains(external, entry.FilePath);
                var identity = (entry.BeatmapSetID, entry.BeatmapID, entry.Artist.Trim().ToUpperInvariant(),
                    entry.Title.Trim().ToUpperInvariant(), entry.DifficultyName.Trim().ToUpperInvariant());
                if (contents.TryGetValue(entry.Hash, out int duplicate) ||
                    stableEntry && stableIds.TryGetValue(identity, out duplicate))
                {
                    // Conservar la ubicación física alternativa tras deduplicación (Fase 6)
                    locationsByIndex[duplicate].Add(MakeLocation(entry));
                    var previous = maniaEntries[duplicate];
                    bool hasAudio = HasAudio(entry);
                    bool previousAudio = HasAudio(previous);
                    if (hasAudio && (!previousAudio ||
                        stableEntry && StableLibrary.Contains(external!, previous.FilePath) &&
                        entry.LastWriteTimeUtcTicks > previous.LastWriteTimeUtcTicks))
                        maniaEntries[duplicate] = entry;
                    contents.TryAdd(entry.Hash, duplicate);
                    if (stableEntry) stableIds.TryAdd(identity, duplicate);
                    continue;
                }
                if (stableEntry) stableIds.Add(identity, maniaEntries.Count);
                contents.Add(entry.Hash, maniaEntries.Count);
                maniaEntries.Add(entry);
                locationsByIndex.Add(new List<BeatmapLocation>(1) { MakeLocation(entry) });
            }

            var indexed = new List<(CachedBeatmapEntry Entry, List<BeatmapLocation> Locations)>(maniaEntries.Count);
            for (int i = 0; i < maniaEntries.Count; i++)
                indexed.Add((maniaEntries[i], locationsByIndex[i]));

            string normLocal = BeatmapSetGroupingPolicy.NormalizeDirectory(local);
            string normExternal = BeatmapSetGroupingPolicy.NormalizeDirectory(external);

            var groupedBeatmaps = indexed
                .GroupBy(item => BeatmapSetGroupingPolicy.ComputeGroupKey(item.Entry, normLocal, normExternal), StringComparer.OrdinalIgnoreCase)
                .ToList();

            Console.WriteLine($"[BeatmapScanner] Found {groupedBeatmaps.Count} beatmap sets");

            var beatmapSets = new List<BeatmapSet>(groupedBeatmaps.Count);
            foreach (var group in groupedBeatmaps)
            {
                var canonical = BeatmapSetGroupingPolicy.SelectCanonicalEntry(group.Select(g => g.Entry));
                int resolvedSetId = BeatmapSetGroupingPolicy.ResolveSetId(group.Select(g => g.Entry));
                var set = new BeatmapSet
                {
                    BeatmapSetID = resolvedSetId > 0 ? resolvedSetId : canonical.BeatmapSetID,
                    GroupKey = group.Key,
                    Directory = canonical.Directory,
                    Title = canonical.Title,
                    TitleUnicode = canonical.TitleUnicode,
                    Artist = canonical.Artist,
                    ArtistUnicode = canonical.ArtistUnicode,
                    Creator = canonical.Creator
                };

                foreach (var (entry, locs) in group)
                {
                    bool isStable = external != null && StableLibrary.Contains(external, entry.FilePath);
                    IReadOnlyList<string> cols = stableCollections != null && !string.IsNullOrEmpty(entry.Hash) &&
                        stableCollections.TryGetValue(entry.Hash, out var foundCols)
                            ? foundCols
                            : Array.Empty<string>();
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
                        TapNoteCount = entry.TapNoteCount,
                        LongNoteCount = entry.LongNoteCount,
                        BeatmapID = entry.BeatmapID,
                        AudioFilename = entry.AudioFilename,
                        BackgroundFilename = entry.BackgroundFilename,
                        Tags = entry.Tags ?? string.Empty,
                        PreviewTime = entry.PreviewTime,
                        StarRatings = entry.ToStarRatings(),
                        PrimarySource = isStable ? LibraryProviderKind.OsuStable : LibraryProviderKind.NullscentLocal,
                        AlternateLocations = locs,
                        Collections = cols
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
    }
}
