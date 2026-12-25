#nullable enable

using Nullscent.Beatmap;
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
            TimeSpan lastPublish = TimeSpan.Zero;

            void Report(BeatmapScanPhase phase, int current, int total, TimeSpan? eta = null) =>
                detailedProgress?.Invoke(new BeatmapScanProgress(phase, current, total, clock.Elapsed, eta));

            void Publish(bool force)
            {
                if (!force && (publish == null ||
                    (published && clock.Elapsed - lastPublish < TimeSpan.FromSeconds(2))))
                    return;

                worker.Run(() => latest = BuildSetsFromEntries(entries, availableAudio, external), cancellation);
                if (!force && latest!.Count == 0)
                    return;
                if (!published)
                    Console.WriteLine($"[BeatmapScanner] First list: {latest!.Count} sets in {clock.ElapsedMilliseconds}ms");
                published = true;
                lastPublish = clock.Elapsed;
                publish?.Invoke(latest!);
            }

            void Save()
            {
                if (string.IsNullOrWhiteSpace(cachePath))
                    return;
                worker.Run(() => BeatmapLibraryCache.TrySave(cachePath, new PersistentBeatmapCache
                {
                    RatingAlgorithmVersion = PersistentBeatmapCache.CurrentRatingAlgorithmVersion,
                    LocalRoot = BeatmapLibraryCache.NormalizeRoot(local),
                    ExternalRoot = external == null ? null : BeatmapLibraryCache.NormalizeRoot(external),
                    Entries = entries
                }), cancellation);
            }

            PersistentBeatmapCache? disk = null;
            if (!string.IsNullOrWhiteSpace(cachePath))
                worker.Run(() => disk = BeatmapLibraryCache.TryLoad(cachePath, external), cancellation);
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
                        // A partial directory walk must never replace a working carousel.
                        if (!forceRescan && (published || entries.Count > 0 && entries[^1].Mode == 3))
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
            return latest!;
        }

        private static bool NeedsRating(CachedBeatmapEntry entry) =>
            entry.Mode == 3 && (entry.Tags == null || entry.KeyCount is >= 1 and <= 18 &&
            !entry.RatingChecked && !entry.ToStarRatings().HasValue);

        private static List<BeatmapSet> BuildSetsFromEntries(List<CachedBeatmapEntry> entries,
            Dictionary<string, bool> availableAudio, string? external)
        {
            var contents = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var maniaEntries = new List<CachedBeatmapEntry>();
            var stableIds = new Dictionary<(int, int, string, string, string), int>();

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
            }

            var groupedBeatmaps = maniaEntries
                .GroupBy(b => (
                    b.BeatmapSetID,
                    Folder: b.BeatmapSetID > 0 ? "" : b.Directory.ToUpperInvariant(),
                    Artist: b.Artist.Trim().ToUpperInvariant(),
                    Title: b.Title.Trim().ToUpperInvariant(),
                    MissingTitle: string.IsNullOrWhiteSpace(b.Title) ? b.FilePath : ""))
                .ToList();

            Console.WriteLine($"[BeatmapScanner] Found {groupedBeatmaps.Count} beatmap sets");

            var beatmapSets = new List<BeatmapSet>(groupedBeatmaps.Count);
            foreach (var group in groupedBeatmaps)
            {
                var first = group.First();
                var set = new BeatmapSet
                {
                    BeatmapSetID = first.BeatmapSetID,
                    GroupKey = $"{group.Key.Folder}\0{group.Key.BeatmapSetID}\0{group.Key.Artist}\0{group.Key.Title}\0{group.Key.MissingTitle}",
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
                        BackgroundFilename = entry.BackgroundFilename,
                        Tags = entry.Tags ?? string.Empty,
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
    }
}
