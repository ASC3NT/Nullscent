#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Nullscent.Config;
using Nullscent.Core.PlayerData;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.Rulesets.Mania.UI;
using Nullscent.Screens;

namespace Nullscent.Core.Analytics
{
    internal static class Phase5AnalyticsSelfTests
    {
        public static void RunAll()
        {
            TestChanWelfordExactCombinedVariance();
            TestWeightedVsPerAttemptAccuracy();
            TestFiltersAndExclusions();
            TestHistogramHeatmapAndNoteKindBreakdown();
            TestAttemptComparison();
            TestCsvAndJsonExportSecurity();
            TestAsyncQueryCacheAndIncrementalInvalidation();
            TestNoRaceBetweenEnqueueAndQuery();
            TestCompactTimingSnapshotPersistenceAcrossRestart();
            TestOverlayMultiResolutionLayouts();
            TestCompactSnapshotAndPhaseContracts();
            Console.WriteLine("[Phase5AnalyticsSelfTests] All assertions passed.");
        }

        private static void TestChanWelfordExactCombinedVariance()
        {
            // Dos grupos con distinto tamaño, media y dispersión
            double[] g1 = { -15.0, -10.0, -5.0, 0.0, 5.0 }; // n=5, mean=-5, var=50
            double[] g2 = { 10.0, 12.0, 14.0, 16.0, 18.0, 20.0, 22.0, 24.0, 26.0, 28.0 }; // n=10, mean=19, var=33
            double[] pooled = g1.Concat(g2).ToArray();

            double expectedMean = pooled.Average();
            double expectedVar = pooled.Select(x => (x - expectedMean) * (x - expectedMean)).Average();
            double expectedUr = Math.Sqrt(expectedVar) * 10.0;

            static (double Mean, double Ur) GroupStats(double[] xs)
            {
                double m = xs.Average();
                double v = xs.Select(x => (x - m) * (x - m)).Average();
                return (m, Math.Sqrt(v) * 10.0);
            }

            var (m1, ur1) = GroupStats(g1);
            var (m2, ur2) = GroupStats(g2);

            var r1 = MakeAttempt("mapA", 4, 98.0, g1.Length, 0, m1, ur1);
            var r2 = MakeAttempt("mapA", 4, 95.0, g2.Length, 0, m2, ur2);

            var dash = PlayerAnalyticsEngine.ComputeDashboard(new[] { r1, r2 });
            Check(dash.CombinedMeanOffsetMs.HasValue, "combined mean must exist");
            Check(dash.CombinedUnstableRate.HasValue, "combined UR must exist");
            Check(Math.Abs(dash.CombinedMeanOffsetMs!.Value - expectedMean) < 1e-6,
                $"combined mean exactness: expected {expectedMean:F6}, got {dash.CombinedMeanOffsetMs.Value:F6}");
            Check(Math.Abs(dash.CombinedUnstableRate!.Value - expectedUr) < 1e-6,
                $"combined UR exactness: expected {expectedUr:F6}, got {dash.CombinedUnstableRate.Value:F6}");

            // Confirmar que difiere del promedio ingenuo de UR
            double naiveUr = (ur1 + ur2) / 2.0;
            Check(Math.Abs(dash.CombinedUnstableRate.Value - naiveUr) > 30.0,
                "combined UR must include between-group mean variance, not naive average");
        }

        private static void TestWeightedVsPerAttemptAccuracy()
        {
            // Intento corto (10 juicios, 50% acc) + intento largo (990 juicios, 100% acc)
            var shortAttempt = MakeAttempt("map1", 4, 50.0, 10, 0, 0.0, 80.0);
            var longAttempt = MakeAttempt("map1", 4, 100.0, 990, 0, 0.0, 80.0);
            var dash = PlayerAnalyticsEngine.ComputeDashboard(new[] { shortAttempt, longAttempt });
            Check(Math.Abs(dash.MeanAccuracyPerAttempt - 75.0) < 1e-6,
                $"per-attempt mean must be 75.0, got {dash.MeanAccuracyPerAttempt:F4}");
            Check(Math.Abs(dash.WeightedMeanAccuracy - 99.5) < 1e-6,
                $"weighted mean must be 99.5, got {dash.WeightedMeanAccuracy:F4}");
        }

        private static void TestNoRaceBetweenEnqueueAndQuery()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"nullscent-p5-race-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string historyFile = Path.Combine(tempDir, "history.jsonl");
            try
            {
                using var store = new JsonlPlayerHistoryStore(historyFile);
                var svc = new AnalyticsQueryService(store, historyFile);
                // Primera consulta vacía
                var empty = svc.QueryFullSnapshotAsync(new AnalyticsFilter()).GetAwaiter().GetResult();
                Check(empty.Dashboard.TotalAttempts == 0, "initially empty");

                // Encolar intento SIN llamar Flush en el llamador y consultar inmediatamente
                store.EnqueueAttempt(MakeAttempt("mapRace", 4, 98.5, 250, 1, -1.5, 78.0));
                var fresh = svc.QueryFullSnapshotAsync(new AnalyticsFilter()).GetAwaiter().GetResult();
                Check(fresh.Dashboard.TotalAttempts == 1,
                    $"query immediately after EnqueueAttempt must see persisted record (got {fresh.Dashboard.TotalAttempts})");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        private static void TestCompactTimingSnapshotPersistenceAcrossRestart()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"nullscent-p5-snap-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string snapFile = Path.Combine(tempDir, "timing_snapshots_v1.jsonl");
            try
            {
                Guid attemptId = Guid.NewGuid();
                var samples = new List<HitErrorSample>
                {
                    new(1000, -10.0, HitResult.Perfect, 0, HitNoteKind.Tap),
                    new(2000, 15.0, HitResult.Great, 1, HitNoteKind.LongNoteHead),
                    new(2500, 22.0, HitResult.Good, 1, HitNoteKind.LongNoteTail),
                    new(3000, double.NaN, HitResult.Miss, 2, HitNoteKind.Tap)
                };

                using (var store1 = new CompactTimingSnapshotStore(snapFile))
                {
                    var snap = CompactTimingSnapshot.FromSamples(attemptId, "hash_restart", samples, 4, 1.0);
                    Check(store1.Enqueue(snap), "snapshot enqueued");
                    store1.Flush(3000);
                }

                // Simular reinicio abriendo una nueva instancia del store sobre el mismo archivo
                using var store2 = new CompactTimingSnapshotStore(snapFile);
                var recovered = store2.FindLatest(attemptId, "hash_restart");
                Check(recovered != null && recovered.AttemptId == attemptId, "snapshot recovered after restart");
                Check(recovered!.TotalSamples == 3 && recovered.NoteKinds?.LongNoteTail.HitCount == 1, "histogram & note kinds intact");
                var heat = recovered.ToHeatmap();
                Check(heat != null && heat.KeyCount == 4 && heat.BucketCount == 24, "heatmap reconstructed after restart");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        private static void TestFiltersAndExclusions()
        {
            var now = DateTimeOffset.UtcNow;
            var records = new List<PlayAttemptRecord>
            {
                MakeAttempt("map1", 4, 99.1, 100, 1, -2.0, 80.0, ManiaGameplayRuleset.Lazer, PlaySessionKind.NormalGameplay, PracticeAttemptOutcome.Completed, 1.0, now.AddDays(-2), "Alpha Song", "Artist A"),
                MakeAttempt("map2", 7, 94.5, 200, 5, 4.0, 110.0, ManiaGameplayRuleset.Stable, PlaySessionKind.ModifiedPractice, PracticeAttemptOutcome.Failed, 1.25, now.AddDays(-1), "Beta Track", "Artist B"),
                MakeAttempt("map1", 4, 100.0, 100, 0, 0.0, 0.0, ManiaGameplayRuleset.Lazer, PlaySessionKind.Autoplay, PracticeAttemptOutcome.Completed, 1.0, now, "Alpha Song", "Artist A"),
                MakeAttempt("map1", 4, 99.5, 100, 0, -1.0, 75.0, ManiaGameplayRuleset.Lazer, PlaySessionKind.Replay, PracticeAttemptOutcome.Completed, 1.0, now, "Alpha Song", "Artist A")
            };

            // Por defecto excluye Autoplay y Replay
            var def = PlayerAnalyticsEngine.FilterAttempts(records, new AnalyticsFilter());
            Check(def.Count == 2, $"default filter excludes Autoplay/Replay (got {def.Count})");

            // Filtro por KeyCount + Ruleset + Rate
            var f7k = PlayerAnalyticsEngine.FilterAttempts(records, new AnalyticsFilter
            {
                KeyCount = 7,
                Ruleset = ManiaGameplayRuleset.Stable,
                MinRate = 1.2,
                MaxRate = 1.3,
                Outcome = PracticeAttemptOutcome.Failed,
                SearchQuery = "Beta"
            });
            Check(f7k.Count == 1 && f7k[0].BeatmapIndexKey == "map2", "combined filter matches map2");

            // Filtro por rango de fechas
            var fDate = PlayerAnalyticsEngine.FilterAttempts(records, new AnalyticsFilter
            {
                DateFromUtc = now.AddHours(-36),
                DateToUtc = now.AddHours(-12)
            });
            Check(fDate.Count == 1 && fDate[0].BeatmapIndexKey == "map2", "date range filter");
        }

        private static void TestHistogramHeatmapAndNoteKindBreakdown()
        {
            var samples = new List<HitErrorSample>
            {
                new(1000, -12.5, HitResult.Perfect, 0, HitNoteKind.Tap),
                new(1500, 12.5, HitResult.Great, 1, HitNoteKind.Tap),
                new(2000, -25.0, HitResult.Great, 2, HitNoteKind.LongNoteHead),
                new(2500, 37.5, HitResult.Good, 2, HitNoteKind.LongNoteTail),
                new(3000, double.NaN, HitResult.Miss, 3, HitNoteKind.Tap),
                new(3500, -250.0, HitResult.Meh, 0, HitNoteKind.Tap), // out-of-range early (con rate 1.25 -> -200ms)
                new(4000, 250.0, HitResult.Meh, 1, HitNoteKind.LongNoteTail) // out-of-range late (+200ms)
            };

            var hist = PlayerAnalyticsEngine.ComputeTimingHistogram(samples, rate: 1.25, rangeMs: 150.0, binWidthMs: 5.0);
            Check(hist.Counts.Length == 60, $"expected 60 bins, got {hist.Counts.Length}");
            Check(hist.TotalSamples == 6, $"expected 6 non-miss samples, got {hist.TotalSamples}");
            Check(hist.OutOfRangeEarly == 1 && hist.OutOfRangeLate == 1, "out of range early/late counters");

            var heat = PlayerAnalyticsEngine.ComputeErrorHeatmap(samples, keyCount: 4, rate: 1.25, timeBuckets: 8);
            Check(heat.KeyCount == 4 && heat.BucketCount == 8, "heatmap dimensions");
            Check(heat.MissCounts[3, 5] >= 1 || Enumerable.Range(0, 8).Sum(b => heat.MissCounts[3, b]) == 1,
                "heatmap records miss in column 3");
            for (int c = 0; c < heat.KeyCount; c++)
                for (int b = 0; b < heat.BucketCount; b++)
                    Check(heat.Intensity[c, b] >= 0f && heat.Intensity[c, b] <= 1f, "heatmap intensity normalized [0..1]");

            var nk = PlayerAnalyticsEngine.ComputeNoteKindBreakdown(samples, rate: 1.25);
            Check(nk.Tap.HitCount == 3 && nk.Tap.MissCount == 1, $"tap counts: {nk.Tap.HitCount}/{nk.Tap.MissCount}");
            Check(nk.LongNoteHead.HitCount == 1 && Math.Abs(nk.LongNoteHead.MeanOffsetMs - (-20.0)) < 1e-6, "LN head normalized offset");
            Check(nk.LongNoteTail.HitCount == 2, $"LN tail hits: {nk.LongNoteTail.HitCount}");
        }

        private static void TestAttemptComparison()
        {
            var a = MakeAttempt("map1", 4, 96.0, 100, 4, -8.0, 120.0);
            a.Score = 820000;
            a.MaxCombo = 200;
            a.ColumnSummaries = new List<ColumnTimingSummary>
            {
                new() { Column = 0, HitCount = 50, MissCount = 3, MeanOffsetMs = -10.0, StdDevMs = 12.0 },
                new() { Column = 1, HitCount = 50, MissCount = 1, MeanOffsetMs = -6.0, StdDevMs = 10.0 }
            };

            var b = MakeAttempt("map1", 4, 98.5, 100, 1, -2.0, 85.0);
            b.Score = 910000;
            b.MaxCombo = 350;
            b.ColumnSummaries = new List<ColumnTimingSummary>
            {
                new() { Column = 0, HitCount = 50, MissCount = 1, MeanOffsetMs = -3.0, StdDevMs = 8.0 },
                new() { Column = 1, HitCount = 50, MissCount = 0, MeanOffsetMs = -1.0, StdDevMs = 7.5 }
            };

            var cmp = PlayerAnalyticsEngine.CompareAttempts(a, b);
            Check(Math.Abs(cmp.DeltaAccuracy - 2.5) < 1e-6, "delta accuracy");
            Check(cmp.DeltaScore == 90000 && cmp.DeltaMaxCombo == 150 && cmp.DeltaMissCount == -3, "delta score/combo/miss");
            Check(cmp.DeltaUnstableRate.HasValue && Math.Abs(cmp.DeltaUnstableRate.Value - (-35.0)) < 1e-6, "delta UR");
            Check(cmp.ColumnDeltas.Count == 2 && cmp.ColumnDeltas[0].DeltaMissCount == -2, "column deltas");
        }

        private static void TestCsvAndJsonExportSecurity()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"nullscent-p5-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var r = MakeAttempt("map1", 4, 98.7654, 120, 1, -3.25, 92.4, title: "=CMD|' /C calc'!A0, \"Quoted\"\nLine2", artist: "+Artist");
                string csv = AnalyticsExportService.BuildAttemptsCsv(new[] { r });
                Check(csv.Contains("\"'=CMD|' /C calc'!A0, \"\"Quoted\"\"\nLine2\""), "RFC 4180 escaping + formula injection neutralization");
                Check(csv.Contains("'+Artist"), "leading + neutralized");
                Check(csv.Contains("98.7654"), "InvariantCulture decimal point");

                string csvPath = Path.Combine(tempDir, "export.csv");
                string jsonPath = Path.Combine(tempDir, "export.json");
                AnalyticsExportService.ExportCsvAtomic(csvPath, new[] { r });
                AnalyticsExportService.ExportJsonAtomic(jsonPath, new[] { r });

                Check(File.Exists(csvPath) && File.Exists(jsonPath), "atomic export files created");
                string jsonText = File.ReadAllText(jsonPath);
                Check(!jsonText.Contains("C:\\Users", StringComparison.OrdinalIgnoreCase), "no private paths in JSON export");
                var parsed = JsonSerializer.Deserialize<AnalyticsExportEnvelope>(jsonText);
                Check(parsed != null && parsed.SchemaVersion == AnalyticsExportEnvelope.CurrentSchemaVersion && parsed.Dashboard.TotalAttempts == 1,
                    "versioned JSON export roundtrip");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        private static void TestAsyncQueryCacheAndIncrementalInvalidation()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"nullscent-p5-cache-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string historyFile = Path.Combine(tempDir, "history.jsonl");
            try
            {
                using var store = new JsonlPlayerHistoryStore(historyFile);
                store.EnqueueAttempt(MakeAttempt("mapA", 4, 97.0, 100, 2, -2.0, 90.0));
                store.Flush(3000);

                var svc = new AnalyticsQueryService(store, historyFile);
                var snap1 = svc.QueryFullSnapshotAsync(new AnalyticsFilter()).GetAwaiter().GetResult();
                Check(snap1.Dashboard.TotalAttempts == 1 && svc.CacheMisses == 1 && svc.CacheHits == 0, "initial cache miss");

                // Segunda consulta idéntica -> cache hit
                var snap2 = svc.QueryFullSnapshotAsync(new AnalyticsFilter()).GetAwaiter().GetResult();
                Check(snap2.Dashboard.TotalAttempts == 1 && svc.CacheHits == 1, "cache hit on identical filter");

                // Crecimiento del archivo JSONL -> invalidación incremental automática
                store.EnqueueAttempt(MakeAttempt("mapB", 4, 99.0, 100, 0, 1.0, 70.0));
                store.Flush(3000);

                var snap3 = svc.QueryFullSnapshotAsync(new AnalyticsFilter()).GetAwaiter().GetResult();
                Check(snap3.Dashboard.TotalAttempts == 2 && snap3.Beatmaps.Count == 2, "incremental invalidation on file growth");

                // Cancelación respetada
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                bool cancelled = false;
                try { svc.QueryFullSnapshotAsync(new AnalyticsFilter(), cts.Token).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { cancelled = true; }
                Check(cancelled, "CancellationToken cancels async query");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        private static void TestOverlayMultiResolutionLayouts()
        {
            var resolutions = new (int W, int H)[] { (800, 600), (1280, 720), (1920, 1080), (2560, 1080) };
            foreach (var (w, h) in resolutions)
            {
                var l = PlayerAnalyticsOverlay.ComputeLayout(w, h);
                Check(l.Root.X >= 0 && l.Root.Y >= 0 && l.Root.Right <= w && l.Root.Bottom <= h,
                    $"root inside viewport {w}x{h}");
                Check(l.Header.Bottom <= l.FilterBar.Top, $"header above filterBar {w}x{h}");
                Check(l.FilterBar.Bottom <= l.TabBar.Top, $"filterBar above tabBar {w}x{h}");
                Check(l.TabBar.Bottom <= l.Content.Top, $"tabBar above content {w}x{h}");
                Check(l.Content.Bottom <= l.Footer.Top, $"content above footer {w}x{h}");
                Check(l.Content.Height >= 120, $"content readable height {w}x{h}");
                Check(l.ExportCsvButton.Right < l.ExportJsonButton.Left && l.ExportJsonButton.Right < l.CloseButton.Left,
                    $"header buttons non-overlapping {w}x{h}");
                for (int i = 0; i < l.TabRects.Length - 1; i++)
                    Check(l.TabRects[i].Right <= l.TabRects[i + 1].Left, $"tabs non-overlapping {w}x{h}");
                for (int i = 0; i < l.FilterRects.Length - 1; i++)
                    Check(l.FilterRects[i].Right <= l.FilterRects[i + 1].Left, $"filters non-overlapping {w}x{h}");
            }
        }

        private static void TestCompactSnapshotAndPhaseContracts()
        {
            var snap = new CompactTimingSnapshot
            {
                AttemptId = Guid.NewGuid(),
                HistogramBins = new[] { 0, 2, 10, 4, 1 },
                NoteKinds = new NoteKindTimingBreakdown()
            };
            string json = JsonSerializer.Serialize(snap);
            var restored = JsonSerializer.Deserialize<CompactTimingSnapshot>(json);
            Check(restored != null && restored.SchemaVersion == CompactTimingSnapshot.CurrentSchemaVersion && restored.HistogramBins.Length == 5,
                "CompactTimingSnapshot roundtrip");

            var marker = new ReplayTimelineMarkerContract(12500.0, "LN Stream", "miss_cluster");
            var segment = new PracticeSegmentTargetContract("seg-1", 10000.0, 25000.0, 98.5, 2);
            Check(marker.TimeMs == 12500.0 && segment.TargetAccuracy == 98.5, "Phase 7/10 lightweight contracts");
        }

        /// <summary>
        /// Benchmark reproducible integral: lectura/deserialización JSONL desde disco (%TEMP%) + agregación en memoria
        /// sobre 1.000, 10.000 y 100.000 intentos sintéticos (sin tocar datos del usuario).
        /// </summary>
        public static void RunScalabilityBenchmark()
        {
            int[] sizes = { 1_000, 10_000, 100_000 };
            string tempDir = Path.Combine(Path.GetTempPath(), $"nullscent-p5-bench-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            Console.WriteLine("[Phase5Bench] Integral scalability benchmark (Disk JSONL Read/Deserialize + In-Memory Aggregation):");
            try
            {
                foreach (int n in sizes)
                {
                    var synthetic = GenerateSyntheticAttempts(n);
                    string jsonlPath = Path.Combine(tempDir, $"history_{n}.jsonl");
                    using (var swWrite = new StreamWriter(jsonlPath, false, System.Text.Encoding.UTF8))
                    {
                        for (int i = 0; i < synthetic.Count; i++)
                            swWrite.WriteLine(JsonSerializer.Serialize(synthetic[i]));
                    }
                    double fileMb = new FileInfo(jsonlPath).Length / (1024.0 * 1024.0);
                    synthetic = null!;

                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    long memBefore = GC.GetTotalMemory(true);

                    var sw = Stopwatch.StartNew();
                    List<PlayAttemptRecord> records;
                    using (var store = new JsonlPlayerHistoryStore(jsonlPath))
                    {
                        records = store.ReadAll(out _);
                    }
                    double diskReadMs = sw.Elapsed.TotalMilliseconds;

                    sw.Restart();
                    var dash = PlayerAnalyticsEngine.ComputeDashboard(records);
                    double dashMs = sw.Elapsed.TotalMilliseconds;

                    sw.Restart();
                    var maps = PlayerAnalyticsEngine.ComputeBeatmapSummaries(records);
                    double mapsMs = sw.Elapsed.TotalMilliseconds;

                    sw.Restart();
                    var sessions = PlayerAnalyticsEngine.ComputeSessionSummaries(records);
                    double sessionsMs = sw.Elapsed.TotalMilliseconds;

                    sw.Restart();
                    var cols = PlayerAnalyticsEngine.ComputeColumnSummaries(records);
                    double colsMs = sw.Elapsed.TotalMilliseconds;

                    sw.Restart();
                    string csv = AnalyticsExportService.BuildAttemptsCsv(records);
                    double csvMs = sw.Elapsed.TotalMilliseconds;

                    long memAfter = GC.GetTotalMemory(false);
                    double deltaMb = (memAfter - memBefore) / (1024.0 * 1024.0);

                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                        "[Phase5Bench] N={0,7} | DiskJSONL({1:F1}MB)={2,7:F1}ms | Dash={3,5:F1}ms | Maps={4,5:F1}ms | Sess={5,5:F1}ms | Cols={6,5:F1}ms | CSV={7,6:F1}ms | ManagedDelta={8:+0.0;-0.0;0.0}MB",
                        n, fileMb, diskReadMs, dashMs, mapsMs, sessionsMs, colsMs, csvMs, deltaMb));

                    Check(dash.TotalAttempts == n && maps.Count > 0 && sessions.Count > 0 && cols.Count == 4, $"bench integrity N={n}");
                }
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        private static List<PlayAttemptRecord> GenerateSyntheticAttempts(int count)
        {
            var rng = new Random(50505);
            var list = new List<PlayAttemptRecord>(count);
            var baseTime = DateTimeOffset.UtcNow.AddDays(-90);
            Guid currentSession = Guid.NewGuid();

            for (int i = 0; i < count; i++)
            {
                if (i % 15 == 0) currentSession = Guid.NewGuid();
                int mapIdx = i % 250;
                int hits = 400 + (i % 300);
                int miss = rng.Next(0, 12);
                double acc = Math.Clamp(92.0 + rng.NextDouble() * 8.0, 50.0, 100.0);
                double mean = (rng.NextDouble() - 0.5) * 18.0;
                double ur = 65.0 + rng.NextDouble() * 75.0;

                var rec = MakeAttempt(
                    $"hash_{mapIdx:D4}",
                    4,
                    acc,
                    hits,
                    miss,
                    mean,
                    ur,
                    ManiaGameplayRuleset.Lazer,
                    PlaySessionKind.NormalGameplay,
                    miss > 9 ? PracticeAttemptOutcome.Failed : PracticeAttemptOutcome.Completed,
                    1.0,
                    baseTime.AddSeconds(i * 45),
                    $"Synthetic Map {mapIdx}",
                    $"Artist {mapIdx % 30}");
                rec.SessionId = currentSession;
                rec.ColumnSummaries = new List<ColumnTimingSummary>(4)
                {
                    new() { Column = 0, HitCount = hits / 4, MissCount = miss / 4, MeanOffsetMs = mean - 1.5, StdDevMs = ur / 10.0, TapCount = hits / 5, LnHeadCount = hits / 20, LnTailCount = hits / 20 },
                    new() { Column = 1, HitCount = hits / 4, MissCount = miss / 4, MeanOffsetMs = mean + 0.5, StdDevMs = ur / 10.0, TapCount = hits / 5, LnHeadCount = hits / 20, LnTailCount = hits / 20 },
                    new() { Column = 2, HitCount = hits / 4, MissCount = miss / 4, MeanOffsetMs = mean + 1.0, StdDevMs = ur / 10.0, TapCount = hits / 5, LnHeadCount = hits / 20, LnTailCount = hits / 20 },
                    new() { Column = 3, HitCount = hits / 4, MissCount = miss - 3 * (miss / 4), MeanOffsetMs = mean, StdDevMs = ur / 10.0, TapCount = hits / 5, LnHeadCount = hits / 20, LnTailCount = hits / 20 }
                };
                list.Add(rec);
            }
            return list;
        }

        private static PlayAttemptRecord MakeAttempt(
            string beatmapKey,
            int keyCount,
            double accuracy,
            int hitCount,
            int missCount,
            double meanMs,
            double ur,
            ManiaGameplayRuleset ruleset = ManiaGameplayRuleset.Lazer,
            PlaySessionKind kind = PlaySessionKind.NormalGameplay,
            PracticeAttemptOutcome outcome = PracticeAttemptOutcome.Completed,
            double rate = 1.0,
            DateTimeOffset? timestamp = null,
            string title = "Test Song",
            string artist = "Test Artist")
        {
            return new PlayAttemptRecord
            {
                AttemptId = Guid.NewGuid(),
                SessionId = Guid.NewGuid(),
                TimestampUtc = timestamp ?? DateTimeOffset.UtcNow,
                BeatmapHash = beatmapKey,
                Title = title,
                Artist = artist,
                DifficultyName = "Insane",
                KeyCount = keyCount,
                Ruleset = ruleset,
                SessionKind = kind,
                Outcome = outcome,
                InitialRate = rate,
                FinalRate = rate,
                EffectivePracticeMs = 90000.0,
                Score = 900000,
                Accuracy = accuracy,
                MaxCombo = hitCount,
                Grade = accuracy >= 95 ? "S" : "A",
                PerfectCount = hitCount / 2,
                GreatCount = hitCount - hitCount / 2,
                MissCount = missCount,
                UnstableRate = ur,
                MeanOffsetMs = meanMs,
                EarlyCount = hitCount / 2,
                LateCount = hitCount / 2,
                PeakKps = 18
            };
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException($"Phase5AnalyticsSelfTests failed: {message}");
        }
    }
}
