#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Nullscent.Core.PlayerData;
using Nullscent.Rulesets.Mania.Difficulty;
using Nullscent.UI;

namespace Nullscent.Core.Library
{
    internal static class Phase6LibrarySelfTests
    {
        public static void RunAll()
        {
            TestStableCollectionDatabaseReadOnly();
            TestStableBeatmapDatabaseStructuralValidation();
            TestLibraryCacheV2RoundtripAndMigration();
            TestDeduplicationPreservesMultipleLocationsAndCollections();
            TestOfflineExternalDriveRecovery();
            TestOsuLazerProviderReadOnlyDetection();
            TestAsyncQueryEngineFiltersSortAndCancellation();
            Console.WriteLine("[Phase6LibrarySelfTests] All assertions passed.");
        }

        private static void TestStableCollectionDatabaseReadOnly()
        {
            string dir = CreateTempDir("col");
            try
            {
                string colPath = Path.Combine(dir, "collection.db");
                WriteSyntheticCollectionDb(colPath, new (string Name, string[] Hashes)[]
                {
                    ("4K Dan", new[] { "0123456789abcdef0123456789abcdef", "fedcba9876543210fedcba9876543210" }),
                    ("LN Practice", new[] { "0123456789abcdef0123456789abcdef" })
                });

                var beforeInfo = new FileInfo(colPath);
                var result = StableCollectionDatabase.Read(colPath);
                var afterInfo = new FileInfo(colPath);

                Check(result.CollectionCount == 2 && result.TotalMappings == 3, "collection counts");
                Check(result.CollectionsByHash["0123456789abcdef0123456789abcdef"].Count == 2, "hash in 2 collections");
                Check(beforeInfo.Length == afterInfo.Length && beforeInfo.LastWriteTimeUtc == afterInfo.LastWriteTimeUtc,
                    "collection.db strictly read-only");

                // Archivo truncado no lanza excepción
                string badPath = Path.Combine(dir, "bad_collection.db");
                File.WriteAllBytes(badPath, new byte[] { 1, 2, 3, 4, 5, 0, 0, 0, 0x0B, 50, 65 });
                var bad = StableCollectionDatabase.Read(badPath);
                Check(bad.CollectionsByHash.Count == 0, "corrupt collection.db handled safely");
            }
            finally { TryDeleteDir(dir); }
        }

        private static void TestStableBeatmapDatabaseStructuralValidation()
        {
            string dir = CreateTempDir("osudb-struct");
            try
            {
                string songs = Path.Combine(dir, "Songs");
                Directory.CreateDirectory(songs);

                // 1. Versión legacy (< 20191107) rechazada limpiamente
                string legacyDb = Path.Combine(dir, "legacy.db");
                WriteSyntheticOsuDb(legacyDb, 20180101, starValTag: 0x0D);
                Check(Nullscent.IO.StableBeatmapDatabase.Read(legacyDb, songs, CancellationToken.None).Count == 0,
                    "osu!.db < 20191107 rejected safely");

                // 2. Versión futura compatible (20290101) con pares Int-Float (0x08/0x0C) aceptada
                string futureOkDb = Path.Combine(dir, "future_ok.db");
                WriteSyntheticOsuDb(futureOkDb, 20290101, starValTag: 0x0C);
                Check(Nullscent.IO.StableBeatmapDatabase.Read(futureOkDb, songs, CancellationToken.None).Count == 1,
                    "future structurally compatible osu!.db accepted");

                // 3. Formato futuro incompatible (tag de star-pair desconocido 0x0E) rechazado limpiamente
                string badTagDb = Path.Combine(dir, "future_bad_tag.db");
                WriteSyntheticOsuDb(badTagDb, 20290101, starValTag: 0x0E);
                Check(Nullscent.IO.StableBeatmapDatabase.Read(badTagDb, songs, CancellationToken.None).Count == 0,
                    "unknown star-pair tag rejected safely");

                // 4. Formato futuro incompatible (boolean inválido 0x05) rechazado limpiamente
                string badBoolDb = Path.Combine(dir, "future_bad_bool.db");
                WriteSyntheticOsuDb(badBoolDb, 20290101, starValTag: 0x0C, invalidBoolByte: 0x05);
                Check(Nullscent.IO.StableBeatmapDatabase.Read(badBoolDb, songs, CancellationToken.None).Count == 0,
                    "invalid boolean byte rejected safely");

                // 5. Bytes extra tras EOF rechazados limpiamente
                string trailingDb = Path.Combine(dir, "future_trailing.db");
                WriteSyntheticOsuDb(trailingDb, 20290101, starValTag: 0x0C, appendTrailingByte: true);
                Check(Nullscent.IO.StableBeatmapDatabase.Read(trailingDb, songs, CancellationToken.None).Count == 0,
                    "trailing bytes after EOF rejected safely");

                // 6. Lectura estrictamente de solo lectura preserva tamaño y timestamp del archivo original
                var beforeInfo = new FileInfo(futureOkDb);
                var okRead = Nullscent.IO.StableBeatmapDatabase.Read(futureOkDb, songs, CancellationToken.None);
                var afterInfo = new FileInfo(futureOkDb);
                Check(okRead.Count == 1 && beforeInfo.Length == afterInfo.Length && beforeInfo.LastWriteTimeUtc == afterInfo.LastWriteTimeUtc,
                    "osu!.db strictly read-only");
            }
            finally { TryDeleteDir(dir); }
        }

        private static void WriteSyntheticOsuDb(string path, int version, byte starValTag, byte invalidBoolByte = 1, bool appendTrailingByte = false)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            using var bw = new BinaryWriter(fs, Encoding.UTF8);
            bw.Write(version);
            bw.Write(1); // folderCount
            bw.Write(invalidBoolByte); // AccountUnlocked
            bw.Write(0L); // unlock ticks
            WriteOsuString(bw, "Player");
            bw.Write(1); // beatmap count

            WriteOsuString(bw, "Artist");
            WriteOsuString(bw, "Artist");
            WriteOsuString(bw, "Title");
            WriteOsuString(bw, "Title");
            WriteOsuString(bw, "Creator");
            WriteOsuString(bw, "4K Hard");
            WriteOsuString(bw, "audio.mp3");
            WriteOsuString(bw, "0123456789abcdef0123456789abcdef");
            WriteOsuString(bw, "chart.osu");
            bw.Write((byte)4); // ranked
            bw.Write((ushort)100); bw.Write((ushort)0); bw.Write((ushort)0);
            bw.Write(638700000000000000L);
            bw.Write(5f); bw.Write(4f); bw.Write(7f); bw.Write(8f);
            bw.Write(1.4);

            for (int mode = 0; mode < 4; mode++)
            {
                if (mode == 3)
                {
                    bw.Write(1);
                    bw.Write((byte)0x08); bw.Write(0);
                    bw.Write(starValTag);
                    if (starValTag == 0x0D) bw.Write(4.5);
                    else bw.Write(4.5f);
                }
                else bw.Write(0);
            }

            bw.Write(90); bw.Write(95000); bw.Write(30000);
            bw.Write(1); // 1 timing point
            bw.Write(500.0); bw.Write(0.0); bw.Write((byte)1);
            bw.Write(1001); bw.Write(2001);
            bw.Write(0); // thread
            bw.Write((byte)9); bw.Write((byte)9); bw.Write((byte)9); bw.Write((byte)9);
            bw.Write((short)0); bw.Write(0.7f);
            bw.Write((byte)3); // Mania
            WriteOsuString(bw, "");
            WriteOsuString(bw, "mania");
            bw.Write((short)0);
            WriteOsuString(bw, "");
            bw.Write((byte)0); bw.Write(0L); bw.Write((byte)0);
            WriteOsuString(bw, "Set1");
            bw.Write(0L);
            bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)0);
            bw.Write(0); bw.Write((byte)0);
            bw.Write(0); // permissions
            if (appendTrailingByte) bw.Write((byte)0xFF);
        }

        private static void TestLibraryCacheV2RoundtripAndMigration()
        {
            string dir = CreateTempDir("cachev2");
            try
            {
                string jsonPath = Path.Combine(dir, "beatmap-cache.json");
                var cache = new PersistentBeatmapCache
                {
                    RatingAlgorithmVersion = PersistentBeatmapCache.CurrentRatingAlgorithmVersion,
                    LocalRoot = dir,
                    ExternalRoot = null,
                    Entries = BuildSyntheticCacheEntries(200, dir)
                };

                // Guardar v1 JSON y verificar migración no destructiva vía LibraryCacheV2.TryLoad
                Check(BeatmapLibraryCache.TrySave(jsonPath, cache), "save v1 json");
                var migrated = LibraryCacheV2.TryLoad(jsonPath, null, out long v1Bytes, out bool fromV2);
                Check(migrated != null && !fromV2 && v1Bytes > 0 && migrated.Entries.Count == 200, "load from v1 json fallback");

                // Guardar v2 binario y verificar lectura rápida v2
                Check(LibraryCacheV2.TrySave(jsonPath, cache), "save v2 binary");
                var loadedV2 = LibraryCacheV2.TryLoad(jsonPath, null, out long v2Bytes, out bool isV2);
                Check(loadedV2 != null && isV2 && v2Bytes > 0 && loadedV2.Entries.Count == 200, "load from v2 binary");
                Check(loadedV2!.Entries[0].Title == cache.Entries[0].Title &&
                      loadedV2.Entries[0].StarNormal == cache.Entries[0].StarNormal, "v2 entry fields exact");

                // Corrupción controlada del archivo v2 -> devuelve null sin lanzar excepción
                File.WriteAllBytes(jsonPath, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 });
                var recovered = LibraryCacheV2.TryLoad(jsonPath, null, out _, out bool isV2AfterCorrupt);
                Check(recovered == null && !isV2AfterCorrupt, "corrupt v2 handled safely without throwing");
            }
            finally { TryDeleteDir(dir); }
        }

        private static void TestDeduplicationPreservesMultipleLocationsAndCollections()
        {
            string dir = CreateTempDir("dedup");
            try
            {
                string localRoot = Path.Combine(dir, "LocalSongs");
                string stableRoot = Path.Combine(dir, "Stable");
                string stableSongs = Path.Combine(stableRoot, "Songs");
                string localMapDir = Path.Combine(localRoot, "Set1");
                string stableMapDir = Path.Combine(stableSongs, "Set1");
                Directory.CreateDirectory(localMapDir);
                Directory.CreateDirectory(stableMapDir);

                string osuContent = BuildMinimalManiaOsu("Shared Song", "Shared Artist", "4K Hard");
                string localOsu = Path.Combine(localMapDir, "chart.osu");
                string stableOsu = Path.Combine(stableMapDir, "chart.osu");
                File.WriteAllText(localOsu, osuContent);
                File.WriteAllText(stableOsu, osuContent);
                File.WriteAllBytes(Path.Combine(localMapDir, "audio.mp3"), new byte[] { 0x49, 0x44, 0x33 });
                File.WriteAllBytes(Path.Combine(stableMapDir, "audio.mp3"), new byte[] { 0x49, 0x44, 0x33 });

                // Calcular MD5 exacto para collection.db
                string hash;
                using (var md5 = System.Security.Cryptography.MD5.Create())
                {
                    hash = Convert.ToHexString(md5.ComputeHash(File.ReadAllBytes(localOsu))).ToLowerInvariant();
                }

                string colPath = Path.Combine(stableRoot, "collection.db");
                WriteSyntheticCollectionDb(colPath, new[] { ("My 4K Favorites", new[] { hash }) });
                string fakeOsuDb = Path.Combine(stableRoot, "osu!.db"); // no existe, pero su directorio tiene collection.db

                string cachePath = Path.Combine(dir, "cache.json");
                var sets = BeatmapScanner.ScanLibrariesAsync(localRoot, stableSongs, cachePath: cachePath, stableDatabase: fakeOsuDb)
                    .GetAwaiter().GetResult();

                Check(sets.Count == 1 && sets[0].Difficulties.Count == 1, $"deduplicated to 1 difficulty (got {sets.Count} sets)");
                var diff = sets[0].Difficulties[0];
                Check(diff.AlternateLocations.Count == 2, $"preserved 2 physical locations (got {diff.AlternateLocations.Count})");
                Check(diff.Collections.Contains("My 4K Favorites"), "collection.db attached to deduplicated chart");
            }
            finally { TryDeleteDir(dir); }
        }

        private static void TestOfflineExternalDriveRecovery()
        {
            string dir = CreateTempDir("offline");
            try
            {
                string localRoot = Path.Combine(dir, "LocalSongs");
                string localMapDir = Path.Combine(localRoot, "Set1");
                Directory.CreateDirectory(localMapDir);
                File.WriteAllText(Path.Combine(localMapDir, "chart.osu"), BuildMinimalManiaOsu("Local Only", "Artist", "4K Normal"));

                string missingExternal = Path.Combine(dir, "DisconnectedDrive", "Songs");
                var provider = new OsuStableLibraryProvider(missingExternal);
                var health = provider.CheckHealth(out string? diag);
                Check(health == LibraryProviderHealth.Offline && !string.IsNullOrEmpty(diag), "offline provider detected");

                var sets = BeatmapScanner.ScanLibrariesAsync(localRoot, missingExternal, cachePath: Path.Combine(dir, "c.json"))
                    .GetAwaiter().GetResult();
                Check(sets.Count == 1 && BeatmapScanner.LastMetrics?.OfflineProviders == 1,
                    "local library stays usable when external drive is offline");
            }
            finally { TryDeleteDir(dir); }
        }

        private static void TestOsuLazerProviderReadOnlyDetection()
        {
            string dir = CreateTempDir("lazer");
            try
            {
                string filesDir = Path.Combine(dir, "files", "a", "ab");
                Directory.CreateDirectory(filesDir);
                string realmPath = Path.Combine(dir, "client.realm");
                File.WriteAllBytes(realmPath, new byte[] { 0x54, 0x2D, 0x44, 0x42 });
                var beforeWrite = File.GetLastWriteTimeUtc(realmPath);

                var provider = new OsuLazerLibraryProvider(dir);
                var health = provider.CheckHealth(out string? diag);
                Check(provider.IsReadOnly && health == LibraryProviderHealth.UnsupportedFormat && !string.IsNullOrEmpty(diag),
                    "lazer detected cleanly as read-only UnsupportedFormat");
                Check(File.GetLastWriteTimeUtc(realmPath) == beforeWrite, "client.realm untouched");

                string? resolved = provider.ResolveHashedFilePath("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789");
                Check(resolved != null && resolved.EndsWith(Path.Combine("files", "a", "ab", "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789")),
                    "lazer SHA-256 StoragePath resolution");
            }
            finally { TryDeleteDir(dir); }
        }

        private static void TestAsyncQueryEngineFiltersSortAndCancellation()
        {
            var sets = BuildSyntheticBeatmapSets(500);
            var practice = new Dictionary<string, BeatmapPracticeAggregate>(StringComparer.OrdinalIgnoreCase)
            {
                [sets[10].Difficulties[0].Hash] = new BeatmapPracticeAggregate
                {
                    BeatmapKey = sets[10].Difficulties[0].Hash,
                    AttemptCount = 12,
                    BestAccuracy = 98.4,
                    LastPlayedUtc = DateTimeOffset.UtcNow
                }
            };

            // Filtros: played:yes, acc>=95, collection:Favorites, source:stable
            var rPlayed = AsyncLibraryQueryEngine.ExecuteQuery(sets, "played:yes acc>=95 attempts>=10", 1.0, LibrarySortMode.BestAccuracy, practice, null, null, null, 0);
            Check(rPlayed.FilteredSets.Count == 1 && rPlayed.FilteredSets[0].Difficulties[0].Hash == sets[10].Difficulties[0].Hash,
                "practice index filters (played/acc/attempts)");

            var rCol = AsyncLibraryQueryEngine.ExecuteQuery(sets, "collection:Dan source:stable", 1.0, LibrarySortMode.DifficultyDesc, practice,
                sets[0].Difficulties[0].Hash, sets[0].Difficulties[0].FilePath, sets[0].GroupKey, 0);
            Check(rCol.FilteredSets.Count > 0, "collection and source filters");
            Check(rCol.FilteredSets[0].MaxStarsAt(1.0) >= rCol.FilteredSets[^1].MaxStarsAt(1.0), "DifficultyDesc sort order");

            // Cancelación por ráfagas en AsyncLibraryQueryEngine
            using var engine = new AsyncLibraryQueryEngine();
            var t1 = engine.QueryAsync(sets, "keys=4", 1.0, LibrarySortMode.Title, practice, null, null, null, 0);
            var t2 = engine.QueryAsync(sets, "keys=4 bpm>=150", 1.0, LibrarySortMode.BpmDesc, practice,
                sets[10].Difficulties[0].Hash, sets[10].Difficulties[0].FilePath, sets[10].GroupKey, 0);
            var res2 = t2.GetAwaiter().GetResult();
            Check(res2.Generation == engine.CurrentGeneration && res2.FilteredSets.Count > 0, "async generation & burst cancellation");
            try { t1.Wait(200); } catch { /* Cancelada por t2 */ }
        }

        /// <summary>
        /// Benchmark comparativo reproducible (1.000, 10.000, 50.000 y 100.000 dificultades sintéticas) en %TEMP%:
        /// - Compara Cache v1 JSON (anterior) vs Cache v2 Binario (nuevo).
        /// - Mide latencia P50 / P95 / P99 de búsqueda y ordenamiento asíncrono.
        /// - Mide arranque frío vs caliente vs actualización incremental en disco (1.000 .osu reales sintéticos).
        /// </summary>
        public static void RunScalabilityBenchmark()
        {
            string tempDir = CreateTempDir("bench");
            Console.WriteLine("[Phase6Bench] Comparative Library Benchmark (Synthetic datasets in %TEMP%, NO user library touched):");
            try
            {
                int[] sizes = { 1_000, 10_000, 50_000, 100_000 };
                foreach (int n in sizes)
                {
                    var entries = BuildSyntheticCacheEntries(n, tempDir);
                    var cache = new PersistentBeatmapCache
                    {
                        RatingAlgorithmVersion = PersistentBeatmapCache.CurrentRatingAlgorithmVersion,
                        LocalRoot = tempDir,
                        Entries = entries
                    };

                    string v1Path = Path.Combine(tempDir, $"cache_{n}.json");
                    string v2Path = Path.Combine(tempDir, $"cache_{n}.v2.bin");

                    // 1. Cache v1 JSON (anterior)
                    var sw = Stopwatch.StartNew();
                    BeatmapLibraryCache.TrySave(v1Path, cache);
                    double v1WriteMs = sw.Elapsed.TotalMilliseconds;
                    double v1Mb = new FileInfo(v1Path).Length / (1024.0 * 1024.0);

                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    long memBeforeV1 = GC.GetTotalMemory(true);
                    sw.Restart();
                    var loadedV1 = BeatmapLibraryCache.TryLoad(v1Path);
                    double v1ReadMs = sw.Elapsed.TotalMilliseconds;
                    double v1MemMb = (GC.GetTotalMemory(false) - memBeforeV1) / (1024.0 * 1024.0);
                    Check(loadedV1 != null && loadedV1.Entries.Count == n, $"v1 count {n}");
                    loadedV1 = null;

                    // 2. Cache v2 Binario (nuevo)
                    sw.Restart();
                    LibraryCacheV2.TryWriteBinary(v2Path, cache);
                    double v2WriteMs = sw.Elapsed.TotalMilliseconds;
                    double v2Mb = new FileInfo(v2Path).Length / (1024.0 * 1024.0);

                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    long memBeforeV2 = GC.GetTotalMemory(true);
                    sw.Restart();
                    var loadedV2 = LibraryCacheV2.TryReadBinary(v2Path, out _);
                    double v2ReadMs = sw.Elapsed.TotalMilliseconds;
                    double v2MemMb = (GC.GetTotalMemory(false) - memBeforeV2) / (1024.0 * 1024.0);
                    Check(loadedV2 != null && loadedV2.Entries.Count == n, $"v2 count {n}");
                    loadedV2 = null;

                    // 3. Búsqueda y ordenamiento P50 / P95 / P99 sobre N dificultades
                    var sets = BuildSyntheticBeatmapSets(n / 4); // 4 dificultades por set = N dificultades
                    var practice = new Dictionary<string, BeatmapPracticeAggregate>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < Math.Min(sets.Count, 500); i++)
                    {
                        string h = sets[i].Difficulties[0].Hash;
                        practice[h] = new BeatmapPracticeAggregate { BeatmapKey = h, AttemptCount = (i % 15) + 1, BestAccuracy = 90.0 + (i % 10), LastPlayedUtc = DateTimeOffset.UtcNow.AddHours(-i) };
                    }

                    string[] queries = { "keys=4 stars>=3", "collection:Dan bpm>=150", "played:yes acc>=92", "Song_1", "source:stable length<=180" };
                    var latSamples = new double[25];
                    for (int i = 0; i < latSamples.Length; i++)
                    {
                        var res = AsyncLibraryQueryEngine.ExecuteQuery(
                            sets, queries[i % queries.Length], 1.0, (LibrarySortMode)(i % 5), practice, null, null, null, 0);
                        latSamples[i] = res.ElapsedMs;
                    }
                    Array.Sort(latSamples);
                    double p50 = latSamples[latSamples.Length / 2];
                    double p95 = latSamples[(int)Math.Floor(latSamples.Length * 0.95)];
                    double p99 = latSamples[latSamples.Length - 1];
                    int handles = Process.GetCurrentProcess().HandleCount;

                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                        "[Phase6Bench] N={0,6} | CacheV1(JSON {1,5:F1}MB): W={2,6:F1}ms R={3,6:F1}ms (+{4,5:F1}MB) | CacheV2(BIN {5,5:F1}MB): W={6,5:F1}ms R={7,5:F1}ms (+{8,5:F1}MB) | Search P50={9,5:F2}ms P95={10,5:F2}ms P99={11,5:F2}ms | Handles={12}",
                        n, v1Mb, v1WriteMs, v1ReadMs, v1MemMb, v2Mb, v2WriteMs, v2ReadMs, v2MemMb, p50, p95, p99, handles));

                    File.Delete(v1Path);
                    File.Delete(v2Path);
                }

                // 4. Prueba real en disco (1.000 archivos .osu en %TEMP%): frío vs caliente vs incremental
                string diskRoot = Path.Combine(tempDir, "Disk1k");
                Directory.CreateDirectory(diskRoot);
                for (int s = 0; s < 250; s++)
                {
                    string sd = Path.Combine(diskRoot, $"Set_{s:D4}");
                    Directory.CreateDirectory(sd);
                    for (int d = 0; d < 4; d++)
                        File.WriteAllText(Path.Combine(sd, $"diff_{d}.osu"), BuildMinimalManiaOsu($"Song {s}", $"Artist {s % 40}", $"4K Diff {d}"));
                }
                string diskCache = Path.Combine(tempDir, "disk1k.json");

                var coldSets = BeatmapScanner.ScanLibrariesAsync(diskRoot, null, cachePath: diskCache).GetAwaiter().GetResult();
                var mCold = BeatmapScanner.LastMetrics!;

                var warmSets = BeatmapScanner.ScanLibrariesAsync(diskRoot, null, cachePath: diskCache).GetAwaiter().GetResult();
                var mWarm = BeatmapScanner.LastMetrics!;

                // Incremental: +10 nuevos, 5 modificados, 5 eliminados
                string incDir = Path.Combine(diskRoot, "Set_New");
                Directory.CreateDirectory(incDir);
                for (int i = 0; i < 10; i++)
                    File.WriteAllText(Path.Combine(incDir, $"new_{i}.osu"), BuildMinimalManiaOsu($"NewSong {i}", "NewArtist", $"4K New {i}"));
                for (int i = 0; i < 5; i++)
                    File.AppendAllText(Path.Combine(diskRoot, $"Set_{i:D4}", "diff_0.osu"), "\n// modified\n");
                for (int i = 10; i < 15; i++)
                    File.Delete(Path.Combine(diskRoot, $"Set_{i:D4}", "diff_0.osu"));

                var incSets = BeatmapScanner.ScanLibrariesAsync(diskRoot, null, forceRescan: true, cachePath: diskCache).GetAwaiter().GetResult();
                var mInc = BeatmapScanner.LastMetrics!;

                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "[Phase6Bench] Disk1000 (.osu real) | Cold: usable={0:F1}ms full={1:F1}ms osuOpened={2} | Warm(v2): usable={3:F1}ms full={4:F1}ms osuOpened={5} cacheHits={6} | Incremental(+10/5m/5d): full={7:F1}ms osuOpened={8} cacheHits={9}",
                    mCold.TimeToUsableMs, mCold.FullIndexMs, mCold.OsuFilesOpened,
                    mWarm.TimeToUsableMs, mWarm.FullIndexMs, mWarm.OsuFilesOpened, mWarm.CacheHits,
                    mInc.FullIndexMs, mInc.OsuFilesOpened, mInc.CacheHits));

                Check(coldSets.Count == 250 && warmSets.Count == 250 && mWarm.OsuFilesOpened == 0 && mInc.OsuFilesOpened == 15,
                    $"disk 1k integrity (warmOpened={mWarm.OsuFilesOpened}, incOpened={mInc.OsuFilesOpened})");
            }
            finally { TryDeleteDir(tempDir); }
        }

        private static List<CachedBeatmapEntry> BuildSyntheticCacheEntries(int count, string root)
        {
            var list = new List<CachedBeatmapEntry>(count);
            for (int i = 0; i < count; i++)
            {
                int setIdx = i / 4;
                list.Add(new CachedBeatmapEntry
                {
                    FilePath = Path.Combine(root, $"Set_{setIdx:D5}", $"diff_{i % 4}.osu"),
                    FileLength = 4096 + (i % 2048),
                    LastWriteTimeUtcTicks = 638700000000000000L + i,
                    Mode = 3,
                    Hash = $"{i:x32}",
                    BeatmapSetID = setIdx + 1,
                    Directory = Path.Combine(root, $"Set_{setIdx:D5}"),
                    Title = $"Song_{setIdx}",
                    TitleUnicode = $"Song_{setIdx}",
                    Artist = $"Artist_{setIdx % 80}",
                    ArtistUnicode = $"Artist_{setIdx % 80}",
                    Creator = $"Mapper_{setIdx % 50}",
                    DifficultyName = $"4K Lv.{i % 4}",
                    KeyCount = (i % 5 == 0) ? 7 : 4,
                    OverallDifficulty = 8f,
                    HPDrainRate = 7f,
                    BPM = 120 + (i % 120),
                    Length = 90000 + (i % 120000),
                    ObjectCount = 600 + (i % 1200),
                    BeatmapID = i + 1,
                    AudioFilename = "audio.mp3",
                    BackgroundFilename = "bg.jpg",
                    Tags = "mania rice ln stamina",
                    PreviewTime = 30000,
                    StarNormal = 2.0 + (i % 50) * 0.12,
                    StarHalfTime = 1.6 + (i % 50) * 0.10,
                    StarDoubleTime = 2.8 + (i % 50) * 0.15,
                    RatingChecked = true
                });
            }
            return list;
        }

        private static List<BeatmapSet> BuildSyntheticBeatmapSets(int setCount)
        {
            var sets = new List<BeatmapSet>(setCount);
            string[] danCols = { "Dan", "LN" };
            for (int s = 0; s < setCount; s++)
            {
                var set = new BeatmapSet
                {
                    BeatmapSetID = s + 1,
                    GroupKey = $"syn_{s}",
                    Directory = $"C:\\Syn\\Set_{s}",
                    Title = $"Song_{s}",
                    Artist = $"Artist_{s % 80}",
                    Creator = $"Mapper_{s % 40}"
                };
                for (int d = 0; d < 4; d++)
                {
                    int idx = s * 4 + d;
                    set.Difficulties.Add(new BeatmapDifficulty
                    {
                        Hash = $"{idx:x32}",
                        FilePath = $"C:\\Syn\\Set_{s}\\diff_{d}.osu",
                        DifficultyName = $"4K Diff {d}",
                        KeyCount = 4,
                        OverallDifficulty = 8f,
                        HPDrainRate = 7f,
                        BPM = 120 + (idx % 120),
                        Length = 90000 + (idx % 150000),
                        ObjectCount = 800,
                        BeatmapID = idx + 1,
                        AudioFilename = "audio.mp3",
                        Tags = "mania practice",
                        StarRatings = new ManiaStarRatings(2.0 + (idx % 60) * 0.1, 1.5, 2.8),
                        PrimarySource = (s % 2 == 0) ? LibraryProviderKind.OsuStable : LibraryProviderKind.NullscentLocal,
                        Collections = (s % 3 == 0) ? danCols : Array.Empty<string>()
                    });
                }
                sets.Add(set);
            }
            return sets;
        }

        private static string BuildMinimalManiaOsu(string title, string artist, string version) =>
            $"osu file format v14\n\n[General]\nAudioFilename: audio.mp3\nMode: 3\n\n[Metadata]\nTitle:{title}\nArtist:{artist}\nCreator:Test\nVersion:{version}\n\n[Difficulty]\nHPDrainRate:7\nCircleSize:4\nOverallDifficulty:8\n\n[TimingPoints]\n0,500,4,1,0,100,1,0\n\n[HitObjects]\n64,192,1000,1,0,0:0:0:0:\n192,192,1500,1,0,0:0:0:0:\n";

        private static void WriteSyntheticCollectionDb(string path, (string Name, string[] Hashes)[] collections)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            using var bw = new BinaryWriter(fs, Encoding.UTF8);
            bw.Write(20240101);
            bw.Write(collections.Length);
            foreach (var (name, hashes) in collections)
            {
                WriteOsuString(bw, name);
                bw.Write(hashes.Length);
                foreach (var h in hashes) WriteOsuString(bw, h);
            }
        }

        private static void WriteOsuString(BinaryWriter bw, string value)
        {
            if (string.IsNullOrEmpty(value)) { bw.Write((byte)0x00); return; }
            bw.Write((byte)0x0B);
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            bw.Write7BitEncodedInt(bytes.Length);
            bw.Write(bytes);
        }

        private static string CreateTempDir(string tag)
        {
            string dir = Path.Combine(Path.GetTempPath(), $"nullscent-p6-{tag}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void TryDeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException($"Phase6LibrarySelfTests failed: {message}");
        }
    }
}
