#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Nullscent.IO;
using Nullscent.Skin;
using Nullscent.UI;

namespace Nullscent.Core;

internal static class LibrarySelfTests
{
    public static void RunAll()
    {
        string root = Path.Combine(Path.GetTempPath(), "nullscent-library-" + Guid.NewGuid().ToString("N"));
        string songs = Path.Combine(root, "localSongs");
        string skins = Path.Combine(root, "localSkins");
        string stable = Path.Combine(root, "osu!");
        string stableSongs = Path.Combine(root, "customSongs");
        string stableSkins = Path.Combine(stable, "Skins");
        Directory.CreateDirectory(songs);
        Directory.CreateDirectory(skins);
        Directory.CreateDirectory(stableSongs);
        Directory.CreateDirectory(stableSkins);
        try
        {
            File.WriteAllText(Path.Combine(stable, $"osu!.{Environment.UserName}.cfg"), "OtherSetting = ignored\nBeatmapDirectory = ../customSongs\n");
            var library = StableLibrary.Open(stable);
            Check(library.Songs == stableSongs && library.Skins == stableSkins, "custom Songs location");
            Check(library.Overlaps(Path.Combine(stableSongs, "nested")) && !library.Overlaps(songs), "external write roots");
            string link = Path.Combine(root, "localAlias");
            try
            {
                Directory.CreateSymbolicLink(link, stableSongs);
                Check(library.Overlaps(link), "symbolic link is not a write bypass");
                Directory.Delete(link);
            }
            catch (IOException) { }

            string localSet = Directory.CreateDirectory(Path.Combine(songs, "Set")).FullName;
            string externalSet = Directory.CreateDirectory(Path.Combine(stableSongs, "Set")).FullName;
            string mania = Map(mode: 3, start: 300);
            File.WriteAllText(Path.Combine(localSet, "a.osu"), mania);
            File.WriteAllText(Path.Combine(externalSet, "duplicate.osu"), mania);
            File.WriteAllText(Path.Combine(externalSet, "b.osu"), Map(mode: 3, start: 600));
            File.WriteAllText(Path.Combine(externalSet, "std.osu"), Map(mode: 0, start: 600));
            File.WriteAllBytes(Path.Combine(localSet, "audio.wav"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(externalSet, "audio.wav"), [4, 5]);
            string externalSkin = Directory.CreateDirectory(Path.Combine(stableSkins, "External")).FullName;
            File.WriteAllText(Path.Combine(externalSkin, "skin.ini"), "[Mania]\nKeys: 4\n");
            File.WriteAllBytes(Path.Combine(externalSkin, "mania-note1.png"), [1, 2, 3]);

            string snapshot = Snapshot(stable) + Snapshot(stableSongs);
            var first = BeatmapScanner.ScanLibrariesAsync(songs, library.Songs).GetAwaiter().GetResult();
            Check(first.SelectMany(set => set.Difficulties).Count() == 2, "only mania, deduped by hash");
            string cachePath = Path.Combine(root, "beatmap-cache.json");
            var index = new BeatmapLibraryIndex(cachePath);
            Check(ReferenceEquals(index.Load(songs, library.Songs), index.Load(songs, library.Songs)), "shared in-flight index");
            var initialCached = index.Load(songs, library.Songs).GetAwaiter().GetResult();
            Check(File.Exists(cachePath) && initialCached.SelectMany(set => set.Difficulties).Count() == 2,
                "first scan persists beatmap cache on disk");

            // Simulate full app restart with a fresh BeatmapLibraryIndex instance pointing at the same cache file.
            var restartedIndex = new BeatmapLibraryIndex(cachePath);
            var warmLoaded = restartedIndex.Load(songs, library.Songs).GetAwaiter().GetResult();
            Check(warmLoaded.SelectMany(set => set.Difficulties).Count() == 2,
                "restart loads beatmaps directly from persistent disk cache");

            // Suspend disk work to inspect the visible library while F5 is in flight.
            File.WriteAllText(Path.Combine(localSet, "added.osu"), Map(mode: 3, start: 750));
            Check(restartedIndex.Summary == "2 mapas  ·  1 conjunto", "menu counts playable difficulties after deduplication");
            restartedIndex.Pause().GetAwaiter().GetResult();
            Check(restartedIndex.RequestRefresh() && !restartedIndex.RequestRefresh(), "coalesce queued F5 requests");
            var refreshing = restartedIndex.Load(songs, library.Songs);
            Check(ReferenceEquals(restartedIndex.Snapshot, warmLoaded) && !refreshing.IsCompleted,
                "F5 keeps the current carousel until discovery finishes");
            Check(!restartedIndex.ShowIndexingProgress && !restartedIndex.TakeBackgroundWarning(),
                "manual F5 does not display initial indexing or its performance warning");
            Check(!restartedIndex.RequestRefresh() && ReferenceEquals(refreshing, restartedIndex.Load(songs, library.Songs)),
                "repeated F5 keeps the active scan");
            restartedIndex.Resume();
            var refreshed = refreshing.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(refreshed.SelectMany(set => set.Difficulties).Count() == 3,
                "F5 incremental rescan detects newly added beatmap and updates cache");
            File.Delete(Path.Combine(localSet, "added.osu"));
            restartedIndex.RequestRefresh();
            var restored = restartedIndex.Load(songs, library.Songs).GetAwaiter().GetResult();
            Check(restored.SelectMany(set => set.Difficulties).Count() == 2,
                "F5 incremental rescan removes deleted beatmap from cache");
            var publications = new List<int>();
            var stamp = DateTime.UtcNow.AddDays(-2);
            File.SetLastWriteTimeUtc(cachePath, stamp);
            stamp = File.GetLastWriteTimeUtc(cachePath);
            using (var locked = File.Open(Path.Combine(localSet, "a.osu"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var unchanged = BeatmapScanner.ScanLibrariesAsync(songs, library.Songs, cachePath: cachePath,
                    forceRescan: true, publish: sets => publications.Add(sets.Sum(set => set.Difficulties.Count)))
                    .GetAwaiter().GetResult();
                Check(publications.SequenceEqual(new[] { 2 }) && File.GetLastWriteTimeUtc(cachePath) == stamp &&
                    unchanged.SelectMany(set => set.Difficulties).All(d => d.StarRatings.HasValue),
                    "warm F5 publishes only complete metadata and keeps ratings without rewriting cache");
            }
            string offline = songs + "-offline";
            Directory.Move(songs, offline);
            try
            {
                restartedIndex.RequestRefresh();
                try { restartedIndex.Load(songs, library.Songs).GetAwaiter().GetResult(); }
                catch (DirectoryNotFoundException) { }
                Check(ReferenceEquals(restartedIndex.Snapshot, restored) && File.GetLastWriteTimeUtc(cachePath) == stamp,
                    "unavailable root cannot erase visible maps or cache");
            }
            finally { Directory.Move(offline, songs); }
            restartedIndex.Invalidate();
            Check(restartedIndex.Summary == null, "disconnect removes old library count");
            index.Invalidate();
            CheckPersistentCacheSemantics(root);

            var catalog = new SkinCatalog(skins);
            catalog.SetExternalRoot(library.Skins);
            catalog.Refresh();
            Check(catalog.Entries.Any(entry => entry.Directory == externalSkin), "external skin discovered");
            Check(catalog.Root == skins, "external skins never change the write destination");

            var externalDirect = FileDropManager.ImportArchive(Path.Combine(externalSet, "b.osu"), songs, skins, library);
            Check(externalDirect.Notice != null, "direct external map is never copied");
            string externalCopy = Path.Combine(root, "DifferentName.osz");
            WriteArchive(externalCopy, "renamed.osu", mania);
            Check(FileDropManager.ImportArchive(externalCopy, songs, skins, library).Notice != null &&
                Directory.GetDirectories(songs).Length == 1, "repacked external map is not installed");

            string archive = Path.Combine(root, "Package.osz");
            WriteArchive(archive, "map.osu", Map(3, 900));
            var imported = FileDropManager.ImportArchive(archive, songs, skins, library);
            Check(imported.Beats != null && FileDropManager.ImportArchive(archive, songs, skins, library).Notice != null,
                "same package is not duplicated");
            string originalBytes = File.ReadAllText(Path.Combine(imported.Beats!, "map.osu"));

            string other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
            string sameName = Path.Combine(other, "Package.osz");
            WriteArchive(sameName, "map.osu", Map(3, 1300));
            var otherImport = FileDropManager.ImportArchive(sameName, songs, skins, library);
            Check(otherImport.Beats != imported.Beats &&
                File.ReadAllText(Path.Combine(imported.Beats!, "map.osu")) == originalBytes, "same name never overwrites");

            string invalid = Path.Combine(root, "Broken.osz");
            WriteArchive(invalid, "../escape.osu", Map(3, 1888));
            ExpectFailure(() => FileDropManager.ImportArchive(invalid, songs, skins, library));
            ExpectFailure(() => FileDropManager.ImportArchive(archive, stableSongs, skins, library));
            Check(!Directory.EnumerateDirectories(songs, ".import-*").Any(), "no partial publication");
            Check(Snapshot(stable) + Snapshot(stableSongs) == snapshot, "no external file added, removed or changed");
            string skinArchive = Path.Combine(root, "Fixture.osk");
            using (var package = ZipFile.Open(skinArchive, ZipArchiveMode.Create))
            {
                using var ini = new StreamWriter(package.CreateEntry("skin.ini").Open());
                ini.Write("[General]\nName: Fixture\n[Mania]\nKeys: 4\n");
            }
            var installed = FileDropManager.ImportArchive(skinArchive, songs, skins, library);
            Check(installed.Skin != null && Directory.Exists(installed.Skin) &&
                FileDropManager.ImportArchive(skinArchive, songs, skins, library).Notice != null,
                "skin publishes once, then the size and content fingerprint detects duplicates");
            CheckMixedPacksAndMedia(root);
            CheckColdIndex(root);
            Console.WriteLine("[LibraryTests] Read-only, custom path, indexing, duplicate and transaction checks passed.");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void CheckPersistentCacheSemantics(string root)
    {
        string local = Directory.CreateDirectory(Path.Combine(root, "cache-v1-local")).FullName;
        string chart = Path.Combine(local, "cached.osu");
        File.WriteAllText(chart, Map(3, 450));
        var info = new FileInfo(chart);
        string cachePath = Path.Combine(root, "cache-v1.json");
        var legacyEntry = new CachedBeatmapEntry
        {
            FilePath = chart,
            FileLength = info.Length,
            LastWriteTimeUtcTicks = info.LastWriteTimeUtc.Ticks,
            Mode = 3,
            Hash = "legacy-rating-hash",
            Directory = local,
            Title = "Synthetic fixture",
            Artist = "Nullscent test",
            Creator = "Test",
            DifficultyName = "fixture",
            KeyCount = 4,
            AudioFilename = "audio.wav",
            StarNormal = 999,
            StarHalfTime = 999,
            StarDoubleTime = 999,
            RatingChecked = true
        };
        File.WriteAllText(cachePath, JsonSerializer.Serialize(new
        {
            Version = PersistentBeatmapCache.CurrentVersion,
            LocalRoot = BeatmapLibraryCache.NormalizeRoot(local),
            ExternalRoot = (string?)null,
            Entries = new[] { legacyEntry }
        }));
        Check(!File.ReadAllText(cachePath).Contains("RatingAlgorithmVersion", StringComparison.Ordinal),
            "legacy v1 fixture has no rating algorithm marker");

        var loaded = BeatmapLibraryCache.TryLoad(cachePath);
        Check(loaded?.Version == 1 && loaded.RatingAlgorithmVersion ==
            PersistentBeatmapCache.LegacyV1RatingAlgorithmVersion && loaded.Entries.Single().Title == "Synthetic fixture",
            "v1 cache without rating version remains readable with its original algorithm identity");
        var refreshed = BeatmapScanner.ScanLibrariesAsync(local, null, cachePath: cachePath)
            .GetAwaiter().GetResult();
        var ratings = refreshed.Single().Difficulties.Single().StarRatings;
        Check(ratings.HasValue && ratings.Value.Normal == 999,
            "v1 cache without rating version reuses ratings from the same algorithm");
        Check(BeatmapLibraryCache.TryLoad(cachePath)?.RatingAlgorithmVersion ==
            PersistentBeatmapCache.CurrentRatingAlgorithmVersion, "updated rating version persists");

        string outdatedCachePath = Path.Combine(root, "cache-outdated-ratings.json");
        Check(BeatmapLibraryCache.TrySave(outdatedCachePath, new PersistentBeatmapCache
        {
            LocalRoot = BeatmapLibraryCache.NormalizeRoot(local),
            RatingAlgorithmVersion = PersistentBeatmapCache.CurrentRatingAlgorithmVersion - 1,
            Entries = [legacyEntry]
        }), "write outdated rating cache fixture");
        var recalculated = BeatmapScanner.ScanLibrariesAsync(local, null, cachePath: outdatedCachePath)
            .GetAwaiter().GetResult().Single().Difficulties.Single().StarRatings;
        Check(recalculated.HasValue && recalculated.Value.Normal != 999,
            "a different rating algorithm invalidates only cached ratings");

        string stableSongs = Directory.CreateDirectory(Path.Combine(root, "cache-stable-songs")).FullName;
        string stableChart = Path.Combine(stableSongs, "stable-hint.osu");
        File.WriteAllText(stableChart, Map(3, 550));
        var stableInfo = new FileInfo(stableChart);
        string database = Path.Combine(root, "cache-stable-hint.db");
        using (var writer = new BinaryWriter(File.Create(database), Encoding.UTF8))
        {
            writer.Write(20261118);
            writer.Write(0);
            writer.Write(false);
            writer.Write(0L);
            writer.Write((byte)0);
            writer.Write(1);
            string hash = Convert.ToHexString(MD5.HashData(File.ReadAllBytes(stableChart)));
            WriteDatabaseEntry(writer, Path.GetFileName(Path.GetDirectoryName(stableChart)!),
                Path.GetFileName(stableChart), hash, 3, 1, stableInfo.LastWriteTimeUtc.Ticks,
                includeStaleManiaStars: true);
            writer.Write(0);
        }
        string partialCache = Path.Combine(root, "cache-stable-hint.json");
        Check(BeatmapLibraryCache.TrySave(partialCache, new PersistentBeatmapCache
        {
            LocalRoot = BeatmapLibraryCache.NormalizeRoot(local),
            ExternalRoot = BeatmapLibraryCache.NormalizeRoot(stableSongs),
            Entries = loaded!.Entries
        }), "seed incomplete cache");
        var menuIndex = new BeatmapLibraryIndex(partialCache);
        menuIndex.SetRatingsPaused(true);
        menuIndex.RequestRefresh();
        var fromMenu = menuIndex.Load(local, stableSongs, database);
        Check(SpinWait.SpinUntil(() => menuIndex.Progress.Phase == BeatmapScanPhase.Finalizing, 5000) &&
            menuIndex.Snapshot!.SelectMany(set => set.Difficulties).Any(diff => diff.FilePath == stableChart) &&
            !fromMenu.IsCompleted, "menu publishes metadata before ratings");
        menuIndex.SetRatingsPaused(false);
        Check(ReferenceEquals(fromMenu, menuIndex.Load(local, stableSongs, database)), "selector reuses menu index");
        fromMenu.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        var stableHintRating = BeatmapScanner.ScanLibrariesAsync(local, stableSongs,
            cachePath: Path.Combine(root, "cache-stable-hint.json"), stableDatabase: database)
            .GetAwaiter().GetResult().SelectMany(set => set.Difficulties)
            .Single(difficulty => difficulty.FilePath == stableChart).StarRatings;
        Check(stableHintRating.HasValue && stableHintRating.Value.Normal != 999,
            "osu!.db star ratings are ignored even when metadata is reused");
        Check(BeatmapLibraryCache.DefaultPath.StartsWith(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), StringComparison.OrdinalIgnoreCase),
            "default cache is in stable per-user data, outside release output folders");

        string external = Directory.CreateDirectory(Path.Combine(root, "cache-shared-external")).FullName;
        Check(BeatmapLibraryCache.ForLibrary(external) != BeatmapLibraryCache.ForLibrary(null) &&
            BeatmapLibraryCache.ForLibrary(external) == BeatmapLibraryCache.ForLibrary(external + Path.DirectorySeparatorChar),
            "unlinked installs cannot evict the linked library cache");
        string localA = Directory.CreateDirectory(Path.Combine(root, "cache-shared-local-a")).FullName;
        string localB = Directory.CreateDirectory(Path.Combine(root, "cache-shared-local-b")).FullName;
        File.WriteAllText(Path.Combine(external, "external.osu"), Map(3, 650));
        string sharedCache = Path.Combine(root, "cache-shared.json");
        _ = BeatmapScanner.ScanLibrariesAsync(localA, external, cachePath: sharedCache).GetAwaiter().GetResult();
        File.WriteAllText(Path.Combine(external, "added-after-cache.osu"), Map(3, 850));
        var previousOutput = Console.Out;
        using var captured = new StringWriter();
        try
        {
            Console.SetOut(captured);
            var changedRoot = BeatmapScanner.ScanLibrariesAsync(localB, external, cachePath: sharedCache)
                .GetAwaiter().GetResult();
            Check(changedRoot.SelectMany(set => set.Difficulties).Count() == 1,
                "changing the local library keeps cached external entries without enumerating new charts");
        }
        finally { Console.SetOut(previousOutput); }
        Check(captured.ToString().Contains("0 chart reads", StringComparison.Ordinal),
            "changing local root does not reread unchanged external charts");
        var forced = BeatmapScanner.ScanLibrariesAsync(localB, external, cachePath: sharedCache, forceRescan: true)
            .GetAwaiter().GetResult();
        Check(forced.SelectMany(set => set.Difficulties).Count() == 2,
            "forced rescan enumerates the external library and finds new charts");
    }

    private static void CheckMixedPacksAndMedia(string root)
    {
        string external = Directory.CreateDirectory(Path.Combine(root, "mixed-external")).FullName;
        string local = Directory.CreateDirectory(Path.Combine(root, "mixed-local")).FullName;
        string pack = Directory.CreateDirectory(Path.Combine(external, "mixed-pack")).FullName;
        string duplicatePack = Directory.CreateDirectory(Path.Combine(external, "second-directory")).FullName;
        string first = Path.Combine(pack, "第一.osu");
        string second = Path.Combine(pack, "第二.osu");
        string distinct = Path.Combine(pack, "different-set.osu");
        File.WriteAllText(first, WithMedia(500, 10, "第一", "音声一.mp3", "景色,夜.png"));
        File.WriteAllText(second, WithMedia(600, 11, "第二", "音声二.mp3", "景色,昼.png"));
        File.WriteAllText(distinct, WithMedia(800, 12, "別", "audio.wav", "other.png")
            .Replace("Title:Synthetic fixture", "Title:Another song"));
        string newerRevision = Path.Combine(duplicatePack, "newer.osu");
        File.WriteAllText(newerRevision, WithMedia(900, 10, "第一", "音声一.mp3", "景色,夜.png"));
        File.SetLastWriteTimeUtc(newerRevision, DateTime.UtcNow.AddMinutes(1));
        File.WriteAllBytes(Path.Combine(duplicatePack, "音声一.mp3"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(pack, "音声一.mp3"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(pack, "音声二.mp3"), [4, 5, 6]);
        var media = Beatmap.BeatmapParser.ReadSongMedia(first);
        var parsed = Beatmap.BeatmapParser.Parse(first);
        Check(media.Metadata.BackgroundFilename == "景色,夜.png" && parsed.Metadata.BackgroundFilename == media.Metadata.BackgroundFilename &&
            media.Metadata.AudioFilename == "音声一.mp3" && media.Metadata.Tags == "SV tech", "per-chart Unicode media and quoted comma");
        Check(BeatmapMediaPath.Resolve(pack, "../outside.mp3") == "", "media stays under its chart directory");

        var sets = BeatmapScanner.ScanLibrariesAsync(local, external).GetAwaiter().GetResult();
        var charts = sets.SelectMany(set => set.Difficulties).ToList();
        Check(sets.Count == 2 && charts.Count == 3 && charts.Any(chart => chart.FilePath == newerRevision) &&
            charts.All(chart => chart.FilePath != first),
            "different songs in one directory stay separate; duplicate stable revision is only listed once");
        Check(charts.Single(chart => chart.FilePath == second).AudioFilename == "音声二.mp3" &&
            charts.Single(chart => chart.FilePath == second).BackgroundFilename == "景色,昼.png", "second difficulty keeps its own media");

        string package = Path.Combine(root, "partially-duplicate.osz");
        File.WriteAllText(Path.Combine(local, "existing.osu"), Map(3, 800));
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            using (var existing = new StreamWriter(archive.CreateEntry("existing.osu").Open())) existing.Write(Map(3, 800));
            using (var added = new StreamWriter(archive.CreateEntry("new.osu").Open())) added.Write(Map(3, 900));
            using var audio = archive.CreateEntry("audio.wav").Open();
            audio.WriteByte(1);
        }
        var imported = FileDropManager.ImportArchive(package, local, root, library: null);
        Check(imported.Beats != null && File.Exists(Path.Combine(imported.Beats, "new.osu")) &&
            !File.Exists(Path.Combine(imported.Beats, "existing.osu")), "partially duplicate archive preserves only the genuinely new chart");

        static string WithMedia(int start, int id, string difficulty, string audio, string background) =>
            Map(3, start).Replace("AudioFilename:audio.wav", $"AudioFilename:{audio}")
                .Replace("Version:fixture", $"Version:{difficulty}\nBeatmapID:{id}\nTags:SV tech")
                .Replace("[TimingPoints]", $"[Events]\n0,0,\"{background}\",0,0\n[TimingPoints]");
    }

    private static void CheckColdIndex(string root)
    {
        const int chartCount = 10_000;
        string songs = Directory.CreateDirectory(Path.Combine(root, "benchmarkSongs")).FullName;
        string local = Directory.CreateDirectory(Path.Combine(root, "benchmarkLocal")).FullName;
        string database = Path.Combine(root, "fixture.db");
        string cache = Path.Combine(root, "benchmark-cache.json");
        using (var writer = new BinaryWriter(File.Create(database), Encoding.UTF8))
        {
            writer.Write(20261118);
            writer.Write(chartCount);
            writer.Write(false);
            writer.Write(0L);
            writer.Write((byte)0);
            writer.Write(chartCount);
            for (int i = 0; i < chartCount; i++)
            {
                string folder = $"Set {i / 10}";
                string directory = Path.Combine(songs, folder);
                Directory.CreateDirectory(directory);
                string name = $"{i}.osu";
                string path = Path.Combine(directory, name);
                int mode = i % 2 == 0 ? 3 : 0;
                string map = Map(mode, 300 + i).Replace("BeatmapSetID:1", $"BeatmapSetID:{i / 10 + 1}");
                File.WriteAllText(path, map);
                string hash = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(map)));
                long stamp = File.GetLastWriteTimeUtc(path).Ticks;
                WriteDatabaseEntry(writer, folder, name, hash, mode, i / 10 + 1, stamp);
            }
            writer.Write(0);
        }

        string extraFolder = Directory.CreateDirectory(Path.Combine(songs, "Set extra")).FullName;
        File.WriteAllText(Path.Combine(extraFolder, "extra.osu"), Map(3, 99_000));
        File.Delete(Path.Combine(songs, "Set 0", "0.osu"));
        string changed = Path.Combine(songs, "Set 0", "1.osu");
        File.WriteAllText(changed, Map(3, 8));
        File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddMinutes(1));

        var clock = Stopwatch.StartNew();
        var activity = new BeatmapScanActivity();
        var first = new TaskCompletionSource<List<BeatmapSet>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var metadata = new TaskCompletionSource<List<BeatmapSet>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scan = BeatmapScanner.ScanLibrariesAsync(local, songs, stableDatabase: database,
            activity: activity, cachePath: cache, publish: sets =>
            {
                first.TrySetResult(sets);
                if (sets.Sum(set => set.Difficulties.Count) == chartCount / 2 + 1 && !metadata.Task.IsCompleted)
                {
                    activity.Pause();
                    metadata.TrySetResult(sets);
                }
            });
        var visible = first.Task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        Console.WriteLine($"[LibraryTests] 10,000-chart fixture: first snapshot in {clock.ElapsedMilliseconds}ms.");
        Check(visible.Count > 0 && visible.All(set => set.Difficulties.All(diff => diff.StarRatings == null)),
            "first snapshot usable before stars");
        var ready = metadata.Task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        Check(ready.SelectMany(set => set.Difficulties).Any(diff => diff.FilePath == changed) &&
            ready.SelectMany(set => set.Difficulties).Any(diff => diff.FilePath.EndsWith("extra.osu")),
            "stale database mode and unindexed map fall back to the chart");
        Check(!scan.IsCompleted && ready.All(set => set.Difficulties.All(diff => diff.StarRatings == null)),
            "no rating or completion while gameplay has paused the index");
        activity.Resume();
        var finished = scan.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        Check(finished.Sum(set => set.Difficulties.Count) == chartCount / 2 + 1 &&
            finished.All(set => set.Difficulties.All(diff => diff.StarRatings.HasValue)),
            "resume finishes ratings without missing or duplicate maps");

        int snapshots = 0;
        int ratingUpdates = 0;
        var warm = BeatmapScanner.ScanLibrariesAsync(local, songs, stableDatabase: database,
            cachePath: cache, forceRescan: true, progress: (_, _) => ratingUpdates++,
            publish: sets =>
            {
                snapshots++;
                Check(sets.Sum(set => set.Difficulties.Count) == chartCount / 2 + 1,
                    "F5 never publishes a truncated carousel on a large library");
            }).WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        Check(snapshots == 1 && ratingUpdates == 0 && warm.Count == finished.Count,
            "10k F5 publishes once without recalculating stars");

        using (var truncated = new BinaryWriter(File.Create(database)))
            truncated.Write(20261118);
        var fallback = BeatmapScanner.ScanLibrariesAsync(local, extraFolder, stableDatabase: database)
            .GetAwaiter().GetResult();
        Check(fallback.Sum(set => set.Difficulties.Count) == 1, "truncated database falls back to local files");

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var inFlight = Task.Run(() => activity.Run(() => { entered.Set(); release.Wait(); }, default));
        Check(entered.Wait(TimeSpan.FromSeconds(5)), "in-flight scan unit started");
        var drained = activity.Pause();
        bool mustWait = !drained.IsCompleted && activity.IsWorking;
        release.Set();
        drained.GetAwaiter().GetResult();
        inFlight.GetAwaiter().GetResult();
        Check(mustWait && !activity.IsWorking, "pause waits for only the in-flight unit");
        using var cancel = new CancellationTokenSource();
        using var waiting = new ManualResetEventSlim();
        var blocked = Task.Run(() =>
        {
            waiting.Set();
            activity.WaitUntilReady(cancel.Token);
        }, cancel.Token);
        Check(waiting.Wait(TimeSpan.FromSeconds(5)), "paused scan started");
        cancel.Cancel();
        try { blocked.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        Check(blocked.IsCanceled, "cancel paused scan without resume");
        activity.Resume();
    }

    private static void WriteDatabaseEntry(BinaryWriter writer, string folder, string name, string hash, int mode, int set,
        long stamp, bool includeStaleManiaStars = false)
    {
        void Text(string value)
        {
            writer.Write((byte)0x0b);
            writer.Write(value);
        }
        void Zero(int bytes) => writer.Write(new byte[bytes]);

        Text("Nullscent test");
        writer.Write((byte)0);
        Text("Synthetic fixture");
        writer.Write((byte)0);
        Text("Test");
        Text(name);
        Text("audio.wav");
        Text(hash);
        Text(name);
        writer.Write((byte)0);
        writer.Write((ushort)2);
        Zero(4);
        writer.Write(stamp);
        writer.Write(5f);
        writer.Write(4f);
        writer.Write(5f);
        writer.Write(5f);
        Zero(8);
        for (int starMode = 0; starMode < 4; starMode++)
        {
            bool staleManiaStar = includeStaleManiaStars && mode == 3 && starMode == 3;
            writer.Write(staleManiaStar ? 1 : 0);
            if (staleManiaStar)
            {
                writer.Write((byte)0x08);
                writer.Write(0);
                writer.Write((byte)0x0C);
                writer.Write(999f);
            }
        }
        Zero(12);
        writer.Write(1);
        writer.Write(500d);
        writer.Write(0d);
        writer.Write(true);
        writer.Write(0);
        writer.Write(set);
        Zero(14);
        writer.Write((byte)mode);
        Zero(2 + 2 + 1 + 10);
        Text(folder);
        Zero(18);
    }

    private static string Map(int mode, int start) => $"""
        osu file format v14

        [General]
        AudioFilename:audio.wav
        Mode:{mode}
        [Metadata]
        Title:Synthetic fixture
        Artist:Nullscent test
        Creator:Test
        Version:fixture
        BeatmapSetID:1
        [Difficulty]
        CircleSize:4
        OverallDifficulty:5
        [TimingPoints]
        0,500,4,1,0,100,1,0
        [HitObjects]
        64,192,{start},1,0
        192,192,{start + 250},1,0
        """;

    private static void WriteArchive(string path, string chartPath, string chart)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry(chartPath).Open())) writer.Write(chart);
        using var audio = archive.CreateEntry("audio.wav").Open();
        audio.WriteByte(7);
    }

    private static string Snapshot(string root) => string.Join(Environment.NewLine,
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order().Select(file =>
            Path.GetRelativePath(root, file) + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))));

    private static void ExpectFailure(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return; }
        throw new InvalidOperationException("An unsafe import did not fail.");
    }

    private static void Check(bool ok, string scenario)
    {
        if (!ok) throw new InvalidOperationException("Library regression: " + scenario);
    }
}
