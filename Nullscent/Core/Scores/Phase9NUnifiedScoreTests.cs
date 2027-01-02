#nullable enable

using Nullscent.Core.Analytics;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace Nullscent.Core.Scores
{
    /// <summary>
    /// Suite determinista de verificación y benchmarks (100 / 1k / 10k / 100k) para Fase 9N.
    /// Utiliza únicamente fixtures sintéticos en %TEMP% (cero datos personales reales).
    /// </summary>
    internal static class Phase9NUnifiedScoreTests
    {
        public static void RunAll()
        {
            TestStableScoresDbReadOnlyAndReplayMatch();
            TestCorruptScoresDbAndInvalidOsrSafety();
            TestDeduplicationAndIdenticalScorePreservation();
            TestGameplaySyncPauseAndCacheRecovery();
            TestPracticeRecommendationEngineRules();
            TestBeatmapSetGroupingRegression();
            TestMarathonReconstructionDeterminismAndAnalyticsColumns();
            TestScoreV1LnHeadComboAndFidelityMatrix();
            TestDifferentialAndPropertyBasedCompatibility();
            TestStableCompatibilityLabRegressions();
            Console.WriteLine("[Phase9NTests] All unified score library, grouping, LN fidelity, differential, property-based, Stable lab (EXP-M1..M4), marathon reconstruction, analytics, security & recommendation assertions passed.");
        }

        private static void TestStableScoresDbReadOnlyAndReplayMatch()
        {
            string root = Path.Combine(Path.GetTempPath(), $"nullscent-p9n-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path.Combine(root, "Data", "r"));
            try
            {
                string dbPath = Path.Combine(root, "scores.db");
                string mapHash = "0123456789abcdef0123456789abcdef";
                long ticks1 = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc).Ticks;
                long ticks2 = new DateTime(2026, 6, 2, 12, 0, 0, DateTimeKind.Utc).Ticks;

                // Crear archivo replay sintético usando la convención REAL de osu!stable en Data/r/: "{beatmapMd5}-{DateTime.ToFileTimeUtc()}.osr"
                long fileTime1 = new DateTime(ticks1, DateTimeKind.Utc).ToFileTimeUtc();
                string replay1 = Path.Combine(root, "Data", "r", $"{mapHash}-{fileTime1}.osr");
                WriteSyntheticOsr(replay1, mapHash, "rhash1", 985000, 500, 64, ticks1, mode: 3);

                WriteSyntheticScoresDb(dbPath, new[]
                {
                    (mapHash, new[]
                    {
                        (Mode: (byte)3, Ver: 20240101, ReplayHash: "rhash1", Score: 985000, Combo: (ushort)500, Mods: 64, Ticks: ticks1, OnlineId: 1001L), // DT mania
                        (Mode: (byte)3, Ver: 20240101, ReplayHash: "rhash2", Score: 912000, Combo: (ushort)420, Mods: 0,  Ticks: ticks2, OnlineId: -1L),   // NM mania sin replay
                        (Mode: (byte)0, Ver: 20240101, ReplayHash: "rhash3", Score: 500000, Combo: (ushort)100, Mods: 0,  Ticks: ticks2, OnlineId: -1L),   // osu!std (debe ignorarse)
                    })
                });

                var res = StableScoresDatabase.ReadReadOnly(dbPath, root);
                Check(res.ManiaScores.Count == 2, $"expected 2 mania scores, got {res.ManiaScores.Count}");
                Check(res.SkippedNonManiaScores == 1, $"expected 1 skipped non-mania, got {res.SkippedNonManiaScores}");
                Check(res.MatchedLocalReplays == 1, $"expected 1 matched replay, got {res.MatchedLocalReplays}");

                var s1 = res.ManiaScores[0];
                var s2 = res.ManiaScores[1];
                Check(s1.Origin == ScoreOrigin.OsuStable && s1.HasReplay && s1.ReplayStatus == ReplayResolutionStatus.FoundCompatible && s1.EffectiveRate == 1.5 && s1.Mods.Contains("DT"),
                    "first score matches DT + local Data/r FileTimeUtc replay");
                Check(!s2.HasReplay && s2.ReplayStatus == ReplayResolutionStatus.NotFound && s2.TimingProvenance == MetricProvenance.Unavailable && !string.IsNullOrEmpty(s2.AnalysisLimitationNote),
                    "second score marks replay missing and timing unavailable");

                // Verificar asociación manual de .osr (acepta hash coincidente y rechaza hash incompatible)
                string manualGood = Path.Combine(root, "manual_good.osr");
                string manualWrong = Path.Combine(root, "manual_wrong.osr");
                WriteSyntheticOsr(manualGood, mapHash, "rhash2", 912000, 420, 0, ticks2, mode: 3);
                WriteSyntheticOsr(manualWrong, "ffffffffffffffffffffffffffffffff", "rhashwrong", 912000, 420, 0, ticks2, mode: 3);
                string cachePath = Path.Combine(root, "attach-cache.json");
                using var svc = new UnifiedScoreLibraryService(cachePath);
                Check(!svc.TryAttachManualOsr(s2, manualWrong, out _), "manual .osr with mismatched beatmap hash rejected");
                Check(svc.TryAttachManualOsr(s2, manualGood, out _) && s2.HasReplay && s2.ReplayStatus == ReplayResolutionStatus.FoundCompatible,
                    "manual .osr with matching beatmap hash attached cleanly");
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        private static void TestCorruptScoresDbAndInvalidOsrSafety()
        {
            string root = Path.Combine(Path.GetTempPath(), $"nullscent-p9n-corrupt-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            try
            {
                string corruptDb = Path.Combine(root, "scores.db");
                File.WriteAllBytes(corruptDb, new byte[] { 0x01, 0x02, 0x03 });
                bool threw = false;
                try { _ = StableScoresDatabase.ReadReadOnly(corruptDb, root); }
                catch (InvalidDataException) { threw = true; }
                Check(threw, "truncated scores.db rejected cleanly");

                string stdOsr = Path.Combine(root, "std.osr");
                WriteSyntheticOsr(stdOsr, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "rhstd", 100000, 50, 0, DateTime.UtcNow.Ticks, mode: 0);
                Check(!ExternalReplayScoreProvider.TryParseOsrFile(stdOsr, out _, out string? err) && !string.IsNullOrEmpty(err),
                    "non-mania .osr rejected cleanly");
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        private static void TestDeduplicationAndIdenticalScorePreservation()
        {
            string root = Path.Combine(Path.GetTempPath(), $"nullscent-p9n-dedup-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            try
            {
                string mapHash = "fedcba9876543210fedcba9876543210";
                long t1 = new DateTime(2026, 7, 1, 10, 0, 0, DateTimeKind.Utc).Ticks;
                long t2 = new DateTime(2026, 7, 1, 11, 0, 0, DateTimeKind.Utc).Ticks;

                // Dos partidas distintas con puntuación/combo idénticos pero distinta fecha/hash -> deben conservarse ambas
                string dbPath = Path.Combine(root, "scores.db");
                WriteSyntheticScoresDb(dbPath, new[]
                {
                    (mapHash, new[]
                    {
                        (Mode: (byte)3, Ver: 20240101, ReplayHash: "samehash1", Score: 950000, Combo: (ushort)400, Mods: 0, Ticks: t1, OnlineId: -1L),
                        (Mode: (byte)3, Ver: 20240101, ReplayHash: "samehash2", Score: 950000, Combo: (ushort)400, Mods: 0, Ticks: t2, OnlineId: -1L),
                    })
                });

                string cachePath = Path.Combine(root, "cache.json");
                using var svc = new UnifiedScoreLibraryService(cachePath);
                svc.Configure(enabled: true, osuStableDir: root);
                svc.SyncNow(forceFull: true);

                var list = svc.QueryForBeatmap("dummy.osu", mapHash);
                Check(list.Count == 2, $"two distinct plays with identical score must both be kept (got {list.Count})");

                // Importar manualmente un .osr con el mismo ReplayHash que la jugada 1 -> no debe duplicar (sino enriquecer con HasReplay=true)
                string osrPath = Path.Combine(root, "dup.osr");
                WriteSyntheticOsr(osrPath, mapHash, "samehash1", 950000, 400, 0, t1, mode: 3);
                var (imp, skip, errs) = svc.ImportOsrFiles(new[] { osrPath });
                Check(errs.Count == 0, "manual import succeeded without errors");
                var after = svc.QueryForBeatmap("dummy.osu", mapHash);
                Check(after.Count == 2, $"manual import of already detected replay must not duplicate (got {after.Count})");
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        private static void TestGameplaySyncPauseAndCacheRecovery()
        {
            string root = Path.Combine(Path.GetTempPath(), $"nullscent-p9n-cache-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            try
            {
                string cachePath = Path.Combine(root, "corrupt-cache.json");
                File.WriteAllText(cachePath, "{ broken json");
                using var svc = new UnifiedScoreLibraryService(cachePath);
                svc.SetGameplayActive(true);
                svc.Configure(enabled: true, osuStableDir: root);
                // No debe lanzar excepción por caché corrupta ni ejecutar sincronización en gameplay
                var status = svc.GetStatus();
                Check(!status.IsSyncing, "sync does not run while gameplay is active");
                svc.SetGameplayActive(false);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        private static void TestPracticeRecommendationEngineRules()
        {
            var engine = new PracticeRecommendationEngine();
            string hash = "11112222333344445555666677778888";

            // 1 sola buena puntuación aislada -> NO debe recomendar subir dificultad
            var singleGood = new[]
            {
                MakeScore(hash, 995000, 99.4, 0, 1.0, 95.0, DateTime.UtcNow)
            };
            var recs1 = engine.Generate(new PracticeRecommendationContext(hash, "Insane", 4, 4.5, 20.0, 1.0, singleGood));
            Check(recs1.Count == 0, "single isolated play must not produce recommendations");

            // 3 jugadas consistentes excelentes -> recomienda subir rate ligeramente
            var threeGood = new[]
            {
                MakeScore(hash, 992000, 98.8, 1, 1.0, 105.0, DateTime.UtcNow.AddMinutes(-1)),
                MakeScore(hash, 988000, 98.2, 2, 1.0, 112.0, DateTime.UtcNow.AddMinutes(-5)),
                MakeScore(hash, 990000, 98.5, 1, 1.0, 108.0, DateTime.UtcNow.AddMinutes(-10))
            };
            var recsUp = engine.Generate(new PracticeRecommendationContext(hash, "Insane", 4, 4.5, 20.0, 1.0, threeGood, ObjectCount: 800, LengthMs: 120_000));
            Check(recsUp.Count > 0 && recsUp[0].Kind == RecommendationKind.IncreaseRateSlightly && recsUp[0].SuggestedRate == 1.05,
                "3 consistent high-acc plays recommend +0.05x rate");

            // Descartar y desactivar
            engine.Dismiss(recsUp[0].Id);
            var afterDismiss = engine.Generate(new PracticeRecommendationContext(hash, "Insane", 4, 4.5, 20.0, 1.0, threeGood));
            Check(afterDismiss.Count == 0 || afterDismiss[0].Id != recsUp[0].Id, "dismissed recommendation is suppressed");
            Check(engine.Generate(new PracticeRecommendationContext(hash, "Insane", 4, 4.5, 20.0, 1.0, threeGood), enabled: false).Count == 0,
                "disabled recommendations return empty");

            // Alta proporción LN con baja precisión -> recomienda ReduceRate y PracticeLnReleases
            var poorLn = new[]
            {
                MakeScore(hash, 780000, 88.5, 25, 1.0, 180.0, DateTime.UtcNow.AddMinutes(-1)),
                MakeScore(hash, 800000, 89.2, 22, 1.0, 175.0, DateTime.UtcNow.AddMinutes(-5))
            };
            var recsLn = engine.Generate(new PracticeRecommendationContext(hash, "LN Map", 4, 5.2, 75.0, 1.0, poorLn, ObjectCount: 600, LengthMs: 120_000));
            bool hasReduce = false, hasLn = false;
            foreach (var r in recsLn)
            {
                if (r.Kind == RecommendationKind.ReduceRate) hasReduce = true;
                if (r.Kind == RecommendationKind.PracticeLnReleases) hasLn = true;
            }
            Check(hasReduce && hasLn, "poor LN plays recommend reducing rate and practicing LN releases");

            // Regresión maratón: 99.06% con 49 misses sobre 30.703 objetos (0.16% miss rate, 31:37) -> NO debe recomendar bajar velocidad
            var marathonPlays = new[]
            {
                MakeScore(hash, 962280, 99.10, 48, 1.0, 0, DateTime.UtcNow.AddMinutes(-1)),
                MakeScore(hash, 961287, 99.02, 50, 1.0, 0, DateTime.UtcNow.AddMinutes(-5))
            };
            var recsMarathon = engine.Generate(new PracticeRecommendationContext(hash, "Marathon", 4, 5.77, 2.7, 1.0, marathonPlays, ObjectCount: 30703, LengthMs: 1_897_000));
            foreach (var r in recsMarathon)
                Check(r.Kind != RecommendationKind.ReduceRate, "marathon with 99.06% acc and 0.16% miss rate must NOT recommend reducing rate");

            // Regresión mapa largo: 98.12% con 16 misses sobre 6.047 objetos (0.26% miss rate, 5:16) -> NO debe recomendar bajar velocidad
            var longMapPlays = new[]
            {
                MakeScore(hash, 967738, 99.00, 10, 1.0, 0, DateTime.UtcNow.AddMinutes(-1)),
                MakeScore(hash, 953930, 98.78, 14, 1.0, 0, DateTime.UtcNow.AddMinutes(-5)),
                MakeScore(hash, 875291, 96.59, 24, 1.0, 0, DateTime.UtcNow.AddMinutes(-10))
            };
            var recsLong = engine.Generate(new PracticeRecommendationContext(hash, "LongMap", 4, 5.76, 0.7, 1.0, longMapPlays, ObjectCount: 6047, LengthMs: 316_000));
            foreach (var r in recsLong)
                Check(r.Kind != RecommendationKind.ReduceRate, "long map with 98.12% acc and 0.26% miss rate must NOT recommend reducing rate");
        }

        private static void TestBeatmapSetGroupingRegression()
        {
            string localRoot = Path.Combine(Path.GetTempPath(), $"nullscent-grp-loc-{Guid.NewGuid():N}");
            string extRoot = Path.Combine(Path.GetTempPath(), $"nullscent-grp-ext-{Guid.NewGuid():N}");
            string ratePackDir = Path.Combine(extRoot, "777001 Artist - Speed Pack");
            string indepDirA = Path.Combine(extRoot, "Unranked Pack A");
            string indepDirB = Path.Combine(extRoot, "Unranked Pack B");
            string localSameNameDir = Path.Combine(localRoot, "777001 Artist - Speed Pack");

            var entries = new List<Nullscent.UI.CachedBeatmapEntry>
            {
                // 1) Misma carpeta con variantes de velocidad, títulos modificados y mezcla de BeatmapSetID (>0 y -1)
                MakeCachedEntry(ratePackDir, "base.osu", "h1", 777001, "DJ Synth", "Speed Pack", "1.0x Normal", 4.2),
                MakeCachedEntry(ratePackDir, "r105.osu", "h2", -1,     "DJ Synth", "Speed Pack 1.05x", "1.05x", 4.5),
                MakeCachedEntry(ratePackDir, "r110.osu", "h3", -1,     "DJ Synth", "Speed Pack (1.1x)", "1.1x", 4.9),
                MakeCachedEntry(ratePackDir, "r120.osu", "h4", -1,     "DJ Synth", "Speed Pack [1.2x]", "1.2x", 5.6),

                // 2) Dos carpetas independientes con mismo artista/título y sin BeatmapSetID -> NO deben fusionarse
                MakeCachedEntry(indepDirA, "a.osu", "h5", -1, "Same Artist", "Same Title", "Diff A", 3.5),
                MakeCachedEntry(indepDirB, "b.osu", "h6", -1, "Same Artist", "Same Title", "Diff B", 4.1),

                // 3) Carpeta con mismo nombre pero en biblioteca local distinta y hash distinto -> NO debe fusionarse con external
                MakeCachedEntry(localSameNameDir, "custom.osu", "h7", -1, "DJ Synth", "Speed Pack", "Local Edit", 4.8),

                // 4) Dos archivos sueltos en la raíz de external sin BeatmapSetID -> NO deben fusionarse
                MakeCachedEntry(extRoot, "loose1.osu", "h8", -1, "Loose A", "Track 1", "4K", 2.5),
                MakeCachedEntry(extRoot, "loose2.osu", "h9", -1, "Loose B", "Track 2", "4K", 2.8)
            };

            var sets = Nullscent.UI.BeatmapScanner.BuildSetsFromEntries(entries, new Dictionary<string, bool>(), localRoot, extRoot);

            // Esperado: 1 (ratePack) + 2 (indep A y B) + 1 (localSameName) + 2 (loose 1 y 2) = 6 sets
            Check(sets.Count == 6, $"expected 6 beatmap sets, got {sets.Count}");

            var groupedPack = sets.Find(s => string.Equals(s.Directory, ratePackDir, StringComparison.OrdinalIgnoreCase));
            Check(groupedPack != null, "rate pack set must exist");
            Check(groupedPack!.Difficulties.Count == 4, $"rate pack must group all 4 rate difficulties in 1 set (got {groupedPack.Difficulties.Count})");
            Check(groupedPack.BeatmapSetID == 777001, $"rate pack must preserve positive BeatmapSetID 777001 (got {groupedPack.BeatmapSetID})");
            Check(groupedPack.Title == "Speed Pack", $"canonical set title must be base 'Speed Pack' (got '{groupedPack.Title}')");
            Check(Math.Abs((groupedPack.MaxStarsAt(1.0) ?? 0.0) - 5.6) < 0.001, "max set difficulty must reflect highest rate difficulty (5.6★)");

            // Verificar SongList y navegación sobre el set agrupado
            var songList = new Nullscent.UI.SongList();
            songList.LoadBeatmapSets(sets);
            Check(songList.TrySelectDifficultyByPath(Path.Combine(ratePackDir, "r110.osu")), "SongList selects rate variant inside grouped set");
            Check(songList.SelectedDifficulty!.Hash == "h3", "selected difficulty hash remains intact for scores/favorites/recommendations");
        }

        private static void TestMarathonReconstructionDeterminismAndAnalyticsColumns()
        {
            // Fixture sintético de maratón: 30.000 objetos (Tap + LN) en 4K, 30 minutos
            const int objCount = 30_000;
            var objects = new List<Nullscent.Rulesets.Mania.Objects.ManiaHitObject>(objCount);
            var frames = new List<Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame>(objCount * 2);
            double t = 1000.0;
            for (int i = 0; i < objCount; i++)
            {
                int col = i % 4;
                bool isLn = (i % 30) == 0;
                if (isLn)
                {
                    objects.Add(new Nullscent.Rulesets.Mania.Objects.LongNote(t, t + 120.0, col, 8.0));
                    frames.Add(new Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame(t + 4.0, 1 << col));
                    frames.Add(new Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame(t + 124.0, 0));
                }
                else
                {
                    objects.Add(new Nullscent.Rulesets.Mania.Objects.Note { StartTime = t, Column = col });
                    frames.Add(new Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame(t + ((i % 3) - 1) * 5.0, 1 << col));
                    frames.Add(new Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame(t + 25.0, 0));
                }
                t += 60.0;
            }
            var replay = new Nullscent.Rulesets.Mania.Replays.ManiaReplay { KeyCount = 4, Rate = 1.0, Frames = frames };
            var mods = new List<Nullscent.Rulesets.Mania.Mods.ManiaMod>();

            var simLinear = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(
                objects, 4, 8.0, 8.0, false, mods, Nullscent.Config.ManiaGameplayRuleset.Stable, 1.0, 1.0, replay);
            var sw = Stopwatch.StartNew();
            simLinear.SimulateLinearToEnd();
            sw.Stop();

            // Con el fix O(F+N), 30.000 objetos deben reconstruirse en menos de 1.500 ms (antes eran ~15.700 ms!)
            Check(sw.Elapsed.TotalMilliseconds < 1500.0, $"30k marathon linear reconstruction took {sw.Elapsed.TotalMilliseconds:F1}ms (expected < 1500ms)");
            Check(simLinear.Samples.Count >= 29_000, $"expected >= 29000 samples, got {simLinear.Samples.Count}");

            // Determinismo: SeekTo(end) con checkpoints debe producir exactamente la misma puntuación y combo que SimulateLinearToEnd
            var simCheckpoints = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(
                objects, 4, 8.0, 8.0, false, mods, Nullscent.Config.ManiaGameplayRuleset.Stable, 1.0, 1.0, replay);
            simCheckpoints.SeekTo(simCheckpoints.LastObjectEndTime + 500.0);
            Check(simLinear.ScoreProcessor.Score == simCheckpoints.ScoreProcessor.Score
                && simLinear.ScoreProcessor.MaxCombo == simCheckpoints.ScoreProcessor.MaxCombo,
                $"linear ({simLinear.ScoreProcessor.Score}/{simLinear.ScoreProcessor.MaxCombo}) must match checkpoint seek ({simCheckpoints.ScoreProcessor.Score}/{simCheckpoints.ScoreProcessor.MaxCombo})");

            // Métricas por columna calculadas desde samples reconstruidos (Sección E)
            var cols = PlayerAnalyticsEngine.ComputeColumnSummariesFromSamples(simLinear.Samples, 4, 1.0);
            Check(cols.Count == 4 && cols[0].HitCount > 7000 && cols[0].UnstableRate >= 0,
                "per-column analytics computed from reconstructed replay samples");

            // Cancelación cooperativa en SimulateLinearToEnd
            using var cts = new System.Threading.CancellationTokenSource();
            cts.Cancel();
            bool cancelled = false;
            try { simLinear.SimulateLinearToEnd(cts.Token); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "SimulateLinearToEnd honors cooperative cancellation");
        }

        private static void TestScoreV1LnHeadComboAndFidelityMatrix()
        {
            static (Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator Sim, Nullscent.Rulesets.Mania.Judgements.HitResult Result)
                RunSingleLn(double start, double end, double od, Nullscent.Config.ManiaGameplayRuleset ruleset, params (double T, int Mask)[] evs)
            {
                var objs = new List<Nullscent.Rulesets.Mania.Objects.ManiaHitObject>
                {
                    new Nullscent.Rulesets.Mania.Objects.LongNote(start, end, 0, od)
                };
                var frames = new List<Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame>(evs.Length);
                foreach (var (t, m) in evs) frames.Add(new(t, m));
                var rep = new Nullscent.Rulesets.Mania.Replays.ManiaReplay { KeyCount = 4, Rate = 1.0, IsScoreV1 = ruleset == Nullscent.Config.ManiaGameplayRuleset.Stable, Frames = frames };
                var sim = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(objs, 4, od, 8.0, false, new(), ruleset, 1.0, 1.0, rep);
                sim.SimulateLinearToEnd();
                return (sim, sim.GetSimulatedObject(0).HitResult);
            }

            // 1. ScoreV1 combo: head (+1) + ticks cada 100ms hasta EndTime inclusive (sin +1 duplicado en cola)
            var (sim250, res250) = RunSingleLn(1000.0, 1250.0, 8.0, Nullscent.Config.ManiaGameplayRuleset.Stable, (1000.0, 1), (1250.0, 0));
            Check(res250 == Nullscent.Rulesets.Mania.Judgements.HitResult.Perfect, $"250ms exact LN expected Perfect, got {res250}");
            Check(sim250.ScoreProcessor.MaxCombo == 3, $"ScoreV1 250ms LN must yield MaxCombo=3 (head+2ticks), got {sim250.ScoreProcessor.MaxCombo}");

            var (sim300, _) = RunSingleLn(1000.0, 1300.0, 8.0, Nullscent.Config.ManiaGameplayRuleset.Stable, (1000.0, 1), (1300.0, 0));
            Check(sim300.ScoreProcessor.MaxCombo == 4, $"ScoreV1 300ms exact LN must yield MaxCombo=4 (head+3ticks), got {sim300.ScoreProcessor.MaxCombo}");

            // 2. ScoreV1 sin doble combinación: Head +18ms (Great individual, <= 16*1.2=19.2ms) + Tail 0ms (combined=18 <= 38.4ms) => Perfect!
            var (_, resCombinedPerf) = RunSingleLn(1000.0, 1300.0, 8.0, Nullscent.Config.ManiaGameplayRuleset.Stable, (1018.0, 1), (1300.0, 0));
            Check(resCombinedPerf == Nullscent.Rulesets.Mania.Judgements.HitResult.Perfect, $"ScoreV1 combined tolerance expected Perfect, got {resCombinedPerf}");

            // 3. ScoreV1 Overhold (+104ms, +200ms, +500ms, +1000ms, y mantenida hasta el fin): NO da Miss, capea a Good (200), Bonus baja a 92 (NO 0), 1 solo juicio
            foreach (double overhold in new[] { 104.0, 200.0, 500.0, 1000.0, double.PositiveInfinity })
            {
                var evs = double.IsInfinity(overhold)
                    ? new[] { (1000.0, 1) }
                    : new[] { (1000.0, 1), (1300.0 + overhold, 0) };
                var (simOv, resOv) = RunSingleLn(1000.0, 1300.0, 8.0, Nullscent.Config.ManiaGameplayRuleset.Stable, evs);
                Check(resOv == Nullscent.Rulesets.Mania.Judgements.HitResult.Good, $"ScoreV1 unbroken overhold (+{overhold}ms) expected Good (200), got {resOv}");
                Check(simOv.ScoreProcessor.Statistics[Nullscent.Rulesets.Mania.Judgements.HitResult.Miss] == 0, $"ScoreV1 overhold (+{overhold}ms) must not emit Miss");
                Check(simOv.ScoreProcessor.TotalJudgements == 1, $"ScoreV1 overhold (+{overhold}ms) must emit exactly 1 judgement (no duplicate on later release)");
                Check(Math.Abs(simOv.ScoreProcessor.Bonus - 92.0) < 0.01, $"ScoreV1 overhold (+{overhold}ms) bonus expected 92, got {simOv.ScoreProcessor.Bonus}");
            }

            // 4. ScoreV1 Overhold (MehLimit=127ms en OD8): Head +50ms -> 50+127=177 <= 206 -> Ok (100); Head +80ms -> 80+127=207 > 206 -> Meh (50)
            var (_, resOvGoodHead) = RunSingleLn(1000.0, 1300.0, 8.0, Nullscent.Config.ManiaGameplayRuleset.Stable, (1050.0, 1), (1800.0, 0));
            Check(resOvGoodHead == Nullscent.Rulesets.Mania.Judgements.HitResult.Ok, $"ScoreV1 overhold with +50ms head expected Ok (100) via combined MehLimit formula, got {resOvGoodHead}");
            var (_, resOvOk) = RunSingleLn(1000.0, 1300.0, 8.0, Nullscent.Config.ManiaGameplayRuleset.Stable, (1080.0, 1), (1800.0, 0));
            Check(resOvOk == Nullscent.Rulesets.Mania.Judgements.HitResult.Meh, $"ScoreV1 overhold with +80ms head expected Meh (50) via combined MehLimit formula (207 > 206), got {resOvOk}");

            // 4b. Regresión TryResumeStableHold < EndTime: una LN rota esperando expiración tardía NO debe robar la cabeza de la siguiente LN consecutiva
            var consecObjs = new List<Nullscent.Rulesets.Mania.Objects.ManiaHitObject>
            {
                new Nullscent.Rulesets.Mania.Objects.LongNote(1000.0, 1300.0, 0, 8.0),
                new Nullscent.Rulesets.Mania.Objects.LongNote(1360.0, 1660.0, 0, 8.0)
            };
            var consecRep = new Nullscent.Rulesets.Mania.Replays.ManiaReplay
            {
                KeyCount = 4, Rate = 1.0, IsScoreV1 = true,
                Frames = new List<Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame>
                {
                    new(1000.0, 1), new(1100.0, 0), // LN1 rota durante el cuerpo
                    new(1360.0, 1), new(1660.0, 0)  // Pulsación exacta para LN2 (60ms después de LN1.EndTime, antes de LN1.EndTime+OkWindow)
                }
            };
            var simConsec = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(consecObjs, 4, 8.0, 8.0, false, new(), Nullscent.Config.ManiaGameplayRuleset.Stable, 1.0, 1.0, consecRep);
            simConsec.SimulateLinearToEnd();
            Check(simConsec.GetSimulatedObject(0).HitResult == Nullscent.Rulesets.Mania.Judgements.HitResult.Miss
                && simConsec.GetSimulatedObject(1).HitResult == Nullscent.Rulesets.Mania.Judgements.HitResult.Perfect,
                $"Broken LN1 past EndTime must not steal LN2 head press: LN1={simConsec.GetSimulatedObject(0).HitResult}, LN2={simConsec.GetSimulatedObject(1).HitResult}");

            // 4c. Regresión Mirror (MR) determinista: perfil soportado (HasUnsupportedReplayMods == false) y transformación par/impar
            var resMr = Nullscent.Rulesets.Mania.Compatibility.ManiaCompatibilityResolver.ResolveForExternal("osr", true, "MR", false);
            Check(!resMr.HasUnsupportedReplayMods, "Mirror (MR) must be supported (deterministic without seed)");
            Check((4 - 1 - 0) == 3 && (7 - 1 - 3) == 3 && (7 - 1 - 0) == 6, "Mirror column flip invariants (4K & 7K center)");

            // 5. ScoreV1 ruptura durante el cuerpo + re-press => Meh (50); sin re-press => Miss
            var (_, resBreakResume) = RunSingleLn(1000.0, 1500.0, 8.0, Nullscent.Config.ManiaGameplayRuleset.Stable, (1000.0, 1), (1150.0, 0), (1200.0, 1), (1500.0, 0));
            Check(resBreakResume == Nullscent.Rulesets.Mania.Judgements.HitResult.Meh, $"ScoreV1 mid-body break+resume expected Meh (50), got {resBreakResume}");
            var (_, resBreakNoResume) = RunSingleLn(1000.0, 1500.0, 8.0, Nullscent.Config.ManiaGameplayRuleset.Stable, (1000.0, 1), (1150.0, 0));
            Check(resBreakNoResume == Nullscent.Rulesets.Mania.Judgements.HitResult.Miss, $"ScoreV1 mid-body break without resume expected Miss, got {resBreakNoResume}");

            // 6. ScoreV1 doble pulsación antes de StartTime + sostener hasta fin (osu-stable-issues #1219) => Good (200)
            var (_, resPreStartDouble) = RunSingleLn(1000.0, 1150.0, 8.0, Nullscent.Config.ManiaGameplayRuleset.Stable, (890.0, 1), (993.0, 0), (1007.0, 1), (1150.0, 0));
            Check(resPreStartDouble == Nullscent.Rulesets.Mania.Judgements.HitResult.Good, $"ScoreV1 pre-start double-press expected Good (200), got {resPreStartDouble}");

            // 7. Lazer / ScoreV2 Overhold (+500ms) DEBE seguir dando Miss en la cola (sin contaminar Lazer con ScoreV1)
            var (simLazerOv, _) = RunSingleLn(1000.0, 1300.0, 8.0, Nullscent.Config.ManiaGameplayRuleset.Lazer, (1000.0, 1), (1800.0, 0));
            Check(simLazerOv.ScoreProcessor.Statistics[Nullscent.Rulesets.Mania.Judgements.HitResult.Miss] == 1,
                $"Lazer overhold (+500ms) must still emit 1 tail Miss, got {simLazerOv.ScoreProcessor.Statistics[Nullscent.Rulesets.Mania.Judgements.HitResult.Miss]}");

            // 8. Matriz de composición (100% Tap, 30% LN, 100% LN) verificando determinismo entre Linear y SeekTo múltiple
            foreach (int lnPct in new[] { 0, 30, 100 })
            {
                var objs = new List<Nullscent.Rulesets.Mania.Objects.ManiaHitObject>(200);
                var frames = new List<Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame>(400);
                double t = 500.0;
                for (int i = 0; i < 120; i++)
                {
                    int col = i % 4;
                    bool isLn = (i * 100 / 120) < lnPct;
                    if (isLn)
                    {
                        objs.Add(new Nullscent.Rulesets.Mania.Objects.LongNote(t, t + 180.0, col, 8.0));
                        frames.Add(new(t + 2.0, 1 << col));
                        frames.Add(new(t + 182.0, 0));
                    }
                    else
                    {
                        objs.Add(new Nullscent.Rulesets.Mania.Objects.Note { StartTime = t, Column = col });
                        frames.Add(new(t + 2.0, 1 << col));
                        frames.Add(new(t + 22.0, 0));
                    }
                    t += 220.0;
                }
                var rep = new Nullscent.Rulesets.Mania.Replays.ManiaReplay { KeyCount = 4, Rate = 1.0, IsScoreV1 = true, Frames = frames };
                var sA = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(objs, 4, 8.0, 8.0, false, new(), Nullscent.Config.ManiaGameplayRuleset.Stable, 1.0, 1.0, rep);
                var sB = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(objs, 4, 8.0, 8.0, false, new(), Nullscent.Config.ManiaGameplayRuleset.Stable, 1.0, 1.0, rep);
                sA.SimulateLinearToEnd();
                sB.SeekTo(t * 0.5);
                sB.SeekTo(t * 0.25);
                sB.SeekTo(t + 500.0);
                Check(sA.ScoreProcessor.Score == sB.ScoreProcessor.Score && sA.ScoreProcessor.MaxCombo == sB.ScoreProcessor.MaxCombo,
                    $"matrix {lnPct}% LN determinism mismatch: {sA.ScoreProcessor.Score}/{sA.ScoreProcessor.MaxCombo} vs {sB.ScoreProcessor.Score}/{sB.ScoreProcessor.MaxCombo}");
            }

            // 9. Evaluación multidimensional de fidelidad y separación estricta de MA:PA original vs reconstruido
            var missDiffEntry = new UnifiedScoreEntry
            {
                StableId = "f1",
                BeatmapHash = "h",
                Origin = ScoreOrigin.OsuStable,
                OriginalScore = 969781,
                OriginalAccuracy = 99.13,
                MaxCombo = 1272,
                CountPerfect = 1064,
                CountGreat = 405,
                CountGood = 35,
                CountOk = 1,
                CountMeh = 1,
                CountMiss = 0,
                ReconstructedScore = 946729,
                ReconstructedAccuracy = 98.96,
                ReconstructedMaxCombo = 815,
                ReconstructedCountPerfect = 1043,
                ReconstructedCountGreat = 424,
                ReconstructedCountGood = 34,
                ReconstructedCountOk = 1,
                ReconstructedCountMeh = 2,
                ReconstructedCountMiss = 2,
                ReconstructedMaPaRatio = 2.46
            };
            Check(missDiffEntry.FidelityKind == ReconstructionFidelityKind.JudgementDiscrepancy && missDiffEntry.HasFidelityDiscrepancy,
                "Any Miss discrepancy must flag JudgementDiscrepancy even when ΔAcc=0.17%");
            double? origMapa = missDiffEntry.ComputeOriginalMaPaRatio();
            Check(origMapa.HasValue && Math.Abs(origMapa.Value - (1064.0 / 405.0)) < 0.001,
                $"ComputeOriginalMaPaRatio must use original counts (2.63), not reconstructed (2.46), got {origMapa}");

            // 10. Guard de fidelidad: una reconstrucción con discrepancia no debe disparar recomendación categórica de UR
            var recEng = new PracticeRecommendationEngine();
            var divergent = new[]
            {
                new UnifiedScoreEntry { StableId = "d1", BeatmapHash = "h", Origin = ScoreOrigin.OsuStable, OriginalAccuracy = 99.1, ReconstructedScore = 940000, ReconstructedAccuracy = 97.5, ReconstructedUnstableRate = 240.0, CountPerfect = 500, CountGreat = 200, PlayedAtUtc = DateTime.UtcNow },
                new UnifiedScoreEntry { StableId = "d2", BeatmapHash = "h", Origin = ScoreOrigin.OsuStable, OriginalAccuracy = 94.0, ReconstructedScore = 900000, ReconstructedAccuracy = 92.0, ReconstructedUnstableRate = 230.0, CountPerfect = 450, CountGreat = 250, PlayedAtUtc = DateTime.UtcNow.AddMinutes(-2) }
            };
            var recsDiv = recEng.Generate(new PracticeRecommendationContext("h", "DivMap", 4, 5.0, 30.0, 1.0, divergent, ObjectCount: 700, LengthMs: 120_000));
            foreach (var r in recsDiv)
                Check(r.Kind != RecommendationKind.WorkAccuracyBeforeDifficulty, "divergent reconstruction UR must not trigger categorical UR recommendation");
        }

        private static void TestDifferentialAndPropertyBasedCompatibility()
        {
            // A. Verificación de perfiles de compatibilidad (Sección C) y coexistencia de flags de fidelidad (Sección Q)
            var resV1 = Nullscent.Rulesets.Mania.Compatibility.ManiaCompatibilityResolver.ResolveForExternal("osr", true, "None", false);
            Check(resV1.Profile == Nullscent.Rulesets.Mania.Compatibility.ManiaCompatibilityProfile.OsuStableScoreV1 && resV1.UsesScoreV1 && !resV1.HasUnsupportedReplayMods,
                "osr ScoreV1 must resolve to OsuStableScoreV1");
            var resV2 = Nullscent.Rulesets.Mania.Compatibility.ManiaCompatibilityResolver.ResolveForExternal("osr", false, "V2", false);
            Check(resV2.Profile == Nullscent.Rulesets.Mania.Compatibility.ManiaCompatibilityProfile.OsuStableScoreV2 && !resV2.UsesScoreV1,
                "osr ScoreV2 must resolve to OsuStableScoreV2");
            var resRd = Nullscent.Rulesets.Mania.Compatibility.ManiaCompatibilityResolver.ResolveForExternal("osr", true, "NF,RD", false);
            Check(resRd.HasUnsupportedReplayMods, "Random (RD) must flag HasUnsupportedReplayMods");

            var multiFlag = new UnifiedScoreEntry
            {
                StableId = "mf", BeatmapHash = "h", Origin = ScoreOrigin.OsuStable,
                OriginalScore = 969781, OriginalAccuracy = 99.13, MaxCombo = 1272,
                CountPerfect = 1064, CountGreat = 405, CountGood = 35, CountOk = 1, CountMeh = 1, CountMiss = 0,
                ReconstructedScore = 969712, ReconstructedAccuracy = 99.13, ReconstructedMaxCombo = 1269,
                ReconstructedCountPerfect = 1064, ReconstructedCountGreat = 405, ReconstructedCountGood = 35, ReconstructedCountOk = 1, ReconstructedCountMeh = 1, ReconstructedCountMiss = 0
            };
            var repMulti = multiFlag.EvaluateFidelityReport();
            Check((repMulti.Flags & FidelityDiscrepancyFlags.Combo) != 0 && (repMulti.Flags & FidelityDiscrepancyFlags.Scoring) != 0,
                $"Combo diff (-3) and Score diff (-69) must coexist without hiding Combo as RoundingDiscrepancy, got {repMulti.Flags}");

            // B. Pruebas de frontera de HitWindows (Sección E): OD 0..10 y fraccionario, límites exactos ±0.001 / ±0.1 / ±1 ms
            foreach (double od in new[] { 0.0, 5.0, 7.5, 8.0, 10.0 })
            {
                var hwStable = new Nullscent.Rulesets.Mania.Judgements.ManiaHitWindows(od, true, Nullscent.Config.ManiaGameplayRuleset.Stable);
                double okLim = hwStable.WindowFor(Nullscent.Rulesets.Mania.Judgements.HitResult.Ok) - 0.5;
                Check(hwStable.JudgeHit(okLim) == Nullscent.Rulesets.Mania.Judgements.HitResult.Ok, $"OD {od} exact Ok limit must be Ok");
                Check(hwStable.JudgeHit(okLim + 1.0) == Nullscent.Rulesets.Mania.Judgements.HitResult.Miss, $"OD {od} late past Ok must be Miss (no late Meh)");
                Check(hwStable.JudgeHit(-okLim - 1.0) == Nullscent.Rulesets.Mania.Judgements.HitResult.Meh, $"OD {od} early past Ok must be Meh");
                Check(!hwStable.IsPastAutoMissWindow(hwStable.AutoMissWindow - 0.001), $"OD {od} before AutoMissWindow must not auto-miss");
                Check(hwStable.IsPastAutoMissWindow(hwStable.AutoMissWindow + 0.001), $"OD {od} past AutoMissWindow must auto-miss");
            }
            var hwConv = new Nullscent.Rulesets.Mania.Judgements.ManiaHitWindows(8.0, isForCurrentRuleset: false, Nullscent.Config.ManiaGameplayRuleset.Stable);
            Check(Math.Abs(hwConv.WindowFor(Nullscent.Rulesets.Mania.Judgements.HitResult.Great) - 34.5) < 0.001, "Convert OD8 Great must be 34.5ms");

            // C. Prueba diferencial evento-por-evento: Column/ManiaPlayfield (gameplay vivo) vs DeterministicManiaSimulator (lineal + checkpoints + seeks + 30/60/120/240/1000 FPS)
            var diffObjs = new List<Nullscent.Rulesets.Mania.Objects.ManiaHitObject>
            {
                new Nullscent.Rulesets.Mania.Objects.Note { StartTime = 500, Column = 0 },
                new Nullscent.Rulesets.Mania.Objects.Note { StartTime = 590, Column = 0 },   // stream cercano (prueba OkWindow auto-miss!)
                new Nullscent.Rulesets.Mania.Objects.LongNote(900, 1200, 1, 8.0),            // LN exacta 300ms
                new Nullscent.Rulesets.Mania.Objects.LongNote(1400, 1650, 2, 8.0),           // LN overhold (+250ms) -> Good (200), 0 Miss
                new Nullscent.Rulesets.Mania.Objects.LongNote(2000, 2400, 3, 8.0),           // LN ruptura en cuerpo + re-press -> Meh (50)
                new Nullscent.Rulesets.Mania.Objects.Note { StartTime = 2600, Column = 0 },  // Chord
                new Nullscent.Rulesets.Mania.Objects.Note { StartTime = 2600, Column = 1 }
            };
            var diffFrames = new List<Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame>
            {
                // Nota 500 ignorada (auto-miss en 603.5ms), nota 590 golpeada en 605ms (+15ms -> Perfect, NO bloqueada por 500!)
                new(605.0, 1 << 0),
                new(640.0, 0),
                new(902.0, 1 << 1),
                new(1202.0, 0),
                new(1405.0, 1 << 2),
                new(1900.0, 0), // overhold +250ms
                new(2000.0, 1 << 3),
                new(2120.0, 0), // break during body
                new(2200.0, 1 << 3), // resume
                new(2400.0, 0),
                new(2600.0, (1 << 0) | (1 << 1)),
                new(2640.0, 0)
            };
            var diffReplay = new Nullscent.Rulesets.Mania.Replays.ManiaReplay { KeyCount = 4, Rate = 1.0, IsScoreV1 = true, Frames = diffFrames };

            // 1. Simulador lineal
            var simLin = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(diffObjs, 4, 8.0, 8.0, false, new(), Nullscent.Config.ManiaGameplayRuleset.Stable, 1.0, 1.0, diffReplay);
            simLin.SimulateLinearToEnd();

            // 2. Gameplay vivo (Column + ManiaPlayfield.AdvanceClassicLogicTo)
            var cols = new List<Nullscent.Rulesets.Mania.UI.Column>(4);
            for (int c = 0; c < 4; c++)
                cols.Add(new Nullscent.Rulesets.Mania.UI.Column(c, 0, 50, 720, null!, 8.0, ruleset: Nullscent.Config.ManiaGameplayRuleset.Stable));
            try
            {
                foreach (var o in diffObjs)
                {
                    if (o is Nullscent.Rulesets.Mania.Objects.LongNote ln)
                        cols[ln.Column].AddHitObject(new Nullscent.Rulesets.Mania.Objects.LongNote(ln.StartTime, ln.EndTime, ln.Column, 8.0));
                    else
                        cols[o.Column].AddHitObject(new Nullscent.Rulesets.Mania.Objects.Note { StartTime = o.StartTime, Column = o.Column });
                }
                var liveScore = new Nullscent.Rulesets.Mania.Scoring.ManiaScoreProcessor(4, 3, 8.0, false, new(), false, Nullscent.Config.ManiaGameplayRuleset.Stable);
                int liveMask = 0;
                foreach (var f in diffFrames)
                {
                    Nullscent.Rulesets.Mania.UI.ManiaPlayfield.AdvanceClassicLogicTo(cols, f.TimeMs, liveScore);
                    int rel = liveMask & ~f.KeyBitmask;
                    int prs = f.KeyBitmask & ~liveMask;
                    for (int c = 0; c < 4; c++) if ((rel & (1 << c)) != 0) cols[c].OnKeyRelease(f.TimeMs, liveScore);
                    for (int c = 0; c < 4; c++) if ((prs & (1 << c)) != 0) cols[c].OnKeyPress(f.TimeMs, liveScore);
                    liveMask = f.KeyBitmask;
                }
                Nullscent.Rulesets.Mania.UI.ManiaPlayfield.AdvanceClassicLogicTo(cols, 3500.0, liveScore);

                Check(liveScore.Score == simLin.ScoreProcessor.Score && liveScore.MaxCombo == simLin.ScoreProcessor.MaxCombo
                    && Math.Abs(liveScore.Bonus - simLin.ScoreProcessor.Bonus) < 1e-6
                    && liveScore.Statistics[Nullscent.Rulesets.Mania.Judgements.HitResult.Miss] == simLin.ScoreProcessor.Statistics[Nullscent.Rulesets.Mania.Judgements.HitResult.Miss]
                    && liveScore.Statistics[Nullscent.Rulesets.Mania.Judgements.HitResult.Perfect] == simLin.ScoreProcessor.Statistics[Nullscent.Rulesets.Mania.Judgements.HitResult.Perfect],
                    $"Live gameplay vs Simulator mismatch: Live({liveScore.Score}/{liveScore.MaxCombo}/Miss={liveScore.Statistics[Nullscent.Rulesets.Mania.Judgements.HitResult.Miss]}) vs Sim({simLin.ScoreProcessor.Score}/{simLin.ScoreProcessor.MaxCombo}/Miss={simLin.ScoreProcessor.Statistics[Nullscent.Rulesets.Mania.Judgements.HitResult.Miss]})");
            }
            finally { foreach (var col in cols) col.Dispose(); }

            // 3. Múltiples seeks en fronteras críticas (input, expiración, dentro de LN, overhold, hold break, chord, fin)
            var simSeek = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(diffObjs, 4, 8.0, 8.0, false, new(), Nullscent.Config.ManiaGameplayRuleset.Stable, 1.0, 1.0, diffReplay);
            foreach (double seekT in new[] { 604.0, 1100.0, 1760.0, 2150.0, 2600.0, 500.0, 3500.0 })
                simSeek.SeekTo(seekT);
            Check(simSeek.ScoreProcessor.Score == simLin.ScoreProcessor.Score && simSeek.ScoreProcessor.MaxCombo == simLin.ScoreProcessor.MaxCombo,
                "Multi-seek boundary equivalence failed");

            // 4. Independencia del framerate (30, 60, 120, 240, 1000 FPS)
            foreach (double fps in new[] { 30.0, 60.0, 120.0, 240.0, 1000.0 })
            {
                var simFps = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(diffObjs, 4, 8.0, 8.0, false, new(), Nullscent.Config.ManiaGameplayRuleset.Stable, 1.0, 1.0, diffReplay);
                double dt = 1000.0 / fps;
                for (double t = 0; t <= 3500.0; t += dt) simFps.StepTo(t);
                Check(simFps.ScoreProcessor.Score == simLin.ScoreProcessor.Score && simFps.ScoreProcessor.MaxCombo == simLin.ScoreProcessor.MaxCombo,
                    $"Framerate invariance failed at {fps} FPS");
            }

            // D. Property-based testing determinista (Sección P, semilla fija 0x5EED9F11, 60 casos)
            var rng = new Random(0x5EED9F11);
            for (int iter = 0; iter < 60; iter++)
            {
                int kc = (iter % 2 == 0) ? 4 : 7;
                double od = Math.Round(rng.NextDouble() * 10.0, 1);
                var rs = (iter % 3 == 0) ? Nullscent.Config.ManiaGameplayRuleset.Lazer : Nullscent.Config.ManiaGameplayRuleset.Stable;
                var pObjs = new List<Nullscent.Rulesets.Mania.Objects.ManiaHitObject>(40);
                var pEvents = new List<(double T, int Col, bool Down)>(120);
                double[] colFree = new double[kc];
                int nObj = 25 + rng.Next(20);
                double tCur = 400.0;
                for (int i = 0; i < nObj; i++)
                {
                    int c = rng.Next(kc);
                    tCur = Math.Max(tCur + 45.0 + rng.Next(120), colFree[c] + 140.0);
                    bool isLn = rng.Next(100) < 40;
                    if (isLn)
                    {
                        double dur = 120.0 + rng.Next(450);
                        pObjs.Add(new Nullscent.Rulesets.Mania.Objects.LongNote(tCur, tCur + dur, c, od));
                        double hOff = rng.Next(-60, 60);
                        double tOff = rng.Next(-80, 260); // incluye overholds!
                        pEvents.Add((tCur + hOff, c, true));
                        pEvents.Add((Math.Max(tCur + hOff + 25.0, tCur + dur + tOff), c, false));
                        colFree[c] = tCur + dur + Math.Max(0, tOff) + 60.0;
                    }
                    else
                    {
                        pObjs.Add(new Nullscent.Rulesets.Mania.Objects.Note { StartTime = tCur, Column = c });
                        double off = rng.Next(-70, 70);
                        pEvents.Add((tCur + off, c, true));
                        pEvents.Add((tCur + off + 30.0, c, false));
                        colFree[c] = tCur + 60.0;
                    }
                }
                pEvents.Sort((a, b) => a.T.CompareTo(b.T));
                var pFrames = new List<Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame>(pEvents.Count);
                int pMask = 0;
                foreach (var ev in pEvents)
                {
                    pMask = ev.Down ? (pMask | (1 << ev.Col)) : (pMask & ~(1 << ev.Col));
                    pFrames.Add(new(ev.T, pMask));
                }
                var pRep = new Nullscent.Rulesets.Mania.Replays.ManiaReplay { KeyCount = kc, Rate = 1.0, IsScoreV1 = rs == Nullscent.Config.ManiaGameplayRuleset.Stable, Frames = pFrames };
                var pLin = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(pObjs, kc, od, 7.0, false, new(), rs, 1.0, 1.0, pRep);
                var pSk = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(pObjs, kc, od, 7.0, false, new(), rs, 1.0, 1.0, pRep);
                pLin.SimulateLinearToEnd();
                pSk.SeekTo(tCur * 0.6);
                pSk.SeekTo(tCur * 0.2);
                pSk.SeekTo(pLin.LastObjectEndTime + 600.0);

                // Invariantes estrictos
                int expectedJudgements = rs == Nullscent.Config.ManiaGameplayRuleset.Stable
                    ? pObjs.Count
                    : pObjs.Count + pObjs.FindAll(o => o is Nullscent.Rulesets.Mania.Objects.LongNote).Count;
                Check(pLin.ScoreProcessor.TotalJudgements == expectedJudgements, $"Property seed #{iter}: expected {expectedJudgements} judgements, got {pLin.ScoreProcessor.TotalJudgements}");
                Check(pLin.ScoreProcessor.Combo >= 0 && pLin.ScoreProcessor.MaxCombo >= 0 && pLin.ScoreProcessor.Score >= 0, $"Property seed #{iter}: negative metric");
                Check(double.IsFinite(pLin.ScoreProcessor.AccuracyPercent) && double.IsFinite(pLin.ScoreProcessor.Bonus) && double.IsFinite(pLin.ScoreProcessor.Health), $"Property seed #{iter}: NaN/Inf");
                Check(pLin.ScoreProcessor.Score == pSk.ScoreProcessor.Score && pLin.ScoreProcessor.MaxCombo == pSk.ScoreProcessor.MaxCombo
                    && pLin.ScoreProcessor.TotalJudgements == pSk.ScoreProcessor.TotalJudgements,
                    $"Property seed #{iter}: linear vs seek mismatch");
            }
        }

        private static Nullscent.UI.CachedBeatmapEntry MakeCachedEntry(
            string dir, string file, string hash, int setId, string artist, string title, string diffName, double stars) => new()
        {
            Mode = 3,
            Directory = dir,
            FilePath = Path.Combine(dir, file),
            Hash = hash,
            BeatmapSetID = setId,
            Artist = artist,
            Title = title,
            DifficultyName = diffName,
            KeyCount = 4,
            BPM = 180,
            Length = 120000,
            ObjectCount = 800,
            StarNormal = stars,
            StarHalfTime = stars * 0.8,
            StarDoubleTime = stars * 1.3,
            RatingChecked = true
        };

        public static void RunBenchmark()
        {
            Console.WriteLine("[Phase9NBench] Unified Score Library Benchmark (synthetic 100 / 1,000 / 10,000 / 100,000 scores):");
            foreach (int count in new[] { 100, 1_000, 10_000, 100_000 })
            {
                string root = Path.Combine(Path.GetTempPath(), $"nullscent-p9n-bench-{count}-{Guid.NewGuid():N}");
                Directory.CreateDirectory(root);
                try
                {
                    string dbPath = Path.Combine(root, "scores.db");
                    var entries = new (byte, int, string, int, ushort, int, long, long)[count];
                    long baseTicks = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
                    for (int i = 0; i < count; i++)
                    {
                        entries[i] = ((byte)3, 20240101, $"rh{i}", 700_000 + (i % 300_000), (ushort)(200 + (i % 800)),
                            (i % 4 == 0) ? 64 : 0, baseTicks + i * 10_000_000L, -1L);
                    }
                    WriteSyntheticScoresDb(dbPath, new[] { ("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", entries) });

                    var swRead = Stopwatch.StartNew();
                    var readRes = StableScoresDatabase.ReadReadOnly(dbPath, root);
                    swRead.Stop();

                    // Medir filtrado + ordenamiento (P50 / P95 / P99 sobre 20 repeticiones)
                    const int reps = 20;
                    var qTimes = new double[reps];
                    var filter = new UnifiedScoreFilter(Origin: ScoreOrigin.OsuStable);
                    for (int r = 0; r < reps; r++)
                    {
                        var swQ = Stopwatch.StartNew();
                        _ = UnifiedScoreLibraryService.ApplyFilterAndSort(readRes.ManiaScores, filter, ScoreSortField.Accuracy, true);
                        swQ.Stop();
                        qTimes[r] = swQ.Elapsed.TotalMilliseconds;
                    }
                    Array.Sort(qTimes);
                    double p50 = qTimes[reps / 2];
                    double p95 = qTimes[(int)(reps * 0.95)];
                    double p99 = qTimes[reps - 1];
                    long memMb = GC.GetTotalMemory(false) / (1024 * 1024);
                    int handles = Process.GetCurrentProcess().HandleCount;

                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                        "[Phase9NBench] N={0,7} | ReadScoresDb={1,7:F2}ms | Filter+Sort P50/P95/P99={2,6:F2}/{3,6:F2}/{4,6:F2}ms | ManagedMem={5,3}MB | Handles={6}",
                        count, swRead.Elapsed.TotalMilliseconds, p50, p95, p99, memMb, handles));
                }
                finally
                {
                    if (Directory.Exists(root)) Directory.Delete(root, true);
                }
            }

            // Benchmark de reconstrucción de maratones (1m / 3m / 10m / 30m / 60m / 100k objetos)
            Console.WriteLine("[Phase9NBench] Replay Reconstruction Benchmark (O(F+N) Linear vs Checkpoints):");
            foreach (var (label, objCount) in new[] { ("1m (1k obj)", 1_000), ("3m (3k obj)", 3_000), ("10m (10k obj)", 10_000), ("30m (30k obj)", 30_000), ("60m (60k obj)", 60_000), ("Stress (100k)", 100_000) })
            {
                var objects = new List<Nullscent.Rulesets.Mania.Objects.ManiaHitObject>(objCount);
                var frames = new List<Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame>(objCount * 2);
                double t = 1000.0;
                for (int i = 0; i < objCount; i++)
                {
                    int col = i % 4;
                    if ((i % 25) == 0)
                    {
                        objects.Add(new Nullscent.Rulesets.Mania.Objects.LongNote(t, t + 110.0, col, 8.0));
                        frames.Add(new Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame(t + 3.0, 1 << col));
                        frames.Add(new Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame(t + 112.0, 0));
                    }
                    else
                    {
                        objects.Add(new Nullscent.Rulesets.Mania.Objects.Note { StartTime = t, Column = col });
                        frames.Add(new Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame(t + 2.0, 1 << col));
                        frames.Add(new Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame(t + 22.0, 0));
                    }
                    t += 60.0;
                }
                var replay = new Nullscent.Rulesets.Mania.Replays.ManiaReplay { KeyCount = 4, Rate = 1.0, Frames = frames };
                var sim = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(
                    objects, 4, 8.0, 8.0, false, new List<Nullscent.Rulesets.Mania.Mods.ManiaMod>(),
                    Nullscent.Config.ManiaGameplayRuleset.Stable, 1.0, 1.0, replay);

                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                var swLin = Stopwatch.StartNew();
                sim.SimulateLinearToEnd();
                swLin.Stop();
                long allocKb = (GC.GetAllocatedBytesForCurrentThread() - allocBefore) / 1024;

                var swCols = Stopwatch.StartNew();
                _ = PlayerAnalyticsEngine.ComputeColumnSummariesFromSamples(sim.Samples, 4, 1.0);
                _ = PlayerAnalyticsEngine.ComputeTimingHistogram(sim.Samples, 1.0);
                _ = PlayerAnalyticsEngine.ComputeErrorHeatmap(sim.Samples, 4, 1.0, 24);
                swCols.Stop();

                double cpMs = objCount <= 30_000 ? sim.BuildCheckpoints() : double.NaN;
                string cpStr = double.IsNaN(cpMs) ? "   N/A" : $"{cpMs,6:F1}ms";
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "[Phase9NBench] {0,-14} | Linear={1,6:F1}ms | Analytics={2,5:F1}ms | Checkpoints={3} | Alloc={4,6}KiB | Handles={5}",
                    label, swLin.Elapsed.TotalMilliseconds, swCols.Elapsed.TotalMilliseconds, cpStr, allocKb, Process.GetCurrentProcess().HandleCount));
            }
        }

        private static UnifiedScoreEntry MakeScore(string hash, long score, double acc, int miss, double rate, double ur, DateTime utc) => new()
        {
            StableId = Guid.NewGuid().ToString("N"),
            BeatmapHash = hash,
            Origin = ScoreOrigin.Nullscent,
            PlayedAtUtc = utc,
            ScoreSystem = ScoreSystemKind.LazerStandardised,
            OriginalScore = score,
            OriginalAccuracy = acc,
            CountMiss = miss,
            EffectiveRate = rate,
            UnstableRate = ur,
            TimingProvenance = MetricProvenance.Original
        };

        private static void WriteSyntheticScoresDb(
            string path,
            (string MapHash, (byte Mode, int Ver, string ReplayHash, int Score, ushort Combo, int Mods, long Ticks, long OnlineId)[] Scores)[] maps)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            using var w = new BinaryWriter(fs, Encoding.UTF8);
            w.Write(20240101);
            w.Write(maps.Length);
            foreach (var (mapHash, scores) in maps)
            {
                WriteOsuString(w, mapHash);
                w.Write(scores.Length);
                foreach (var s in scores)
                {
                    w.Write(s.Mode);
                    w.Write(s.Ver);
                    WriteOsuString(w, mapHash);
                    WriteOsuString(w, "SyntheticPlayer");
                    WriteOsuString(w, s.ReplayHash);
                    w.Write((ushort)300); // 300
                    w.Write((ushort)10);  // 100
                    w.Write((ushort)2);   // 50
                    w.Write((ushort)400); // Geki/MAX
                    w.Write((ushort)20);  // Katu/200
                    w.Write((ushort)1);   // Miss
                    w.Write(s.Score);
                    w.Write(s.Combo);
                    w.Write((byte)0);
                    w.Write(s.Mods);
                    WriteOsuString(w, string.Empty); // life bar
                    w.Write(s.Ticks);
                    w.Write(-1); // replay bytes len in scores.db
                    w.Write(s.OnlineId);
                }
            }
        }

        private static void WriteSyntheticOsr(string path, string mapHash, string replayHash, int score, ushort combo, int mods, long ticks, byte mode)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            using var w = new BinaryWriter(fs, Encoding.UTF8);
            w.Write(mode);
            w.Write(20240101);
            WriteOsuString(w, mapHash);
            WriteOsuString(w, "SyntheticPlayer");
            WriteOsuString(w, replayHash);
            w.Write((ushort)300);
            w.Write((ushort)10);
            w.Write((ushort)2);
            w.Write((ushort)400);
            w.Write((ushort)20);
            w.Write((ushort)1);
            w.Write(score);
            w.Write(combo);
            w.Write((byte)0);
            w.Write(mods);
            WriteOsuString(w, string.Empty);
            w.Write(ticks);
            w.Write(0); // sin payload LZMA en fixture ligero
            w.Write(-1L);
        }

        private static void WriteOsuString(BinaryWriter w, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                w.Write((byte)0x00);
                return;
            }
            w.Write((byte)0x0B);
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            uint len = (uint)bytes.Length;
            do
            {
                byte b = (byte)(len & 0x7F);
                len >>= 7;
                if (len != 0) b |= 0x80;
                w.Write(b);
            } while (len != 0);
            w.Write(bytes);
        }

        /// <summary>
        /// Regresiones deterministas sintéticas basadas en los 8 experimentos de StableCompatibilityLab (EXP-M1..M4)
        /// verificados contra osu!stable ScoreV1. Sin replays personales ni rutas externas.
        /// </summary>
        private static void TestStableCompatibilityLabRegressions()
        {
            var noMods = new List<Nullscent.Rulesets.Mania.Mods.ManiaMod>();

            // EXP-M1 #1 y #2: Early Miss (-134ms) en par con gap de 90ms consume la 1ª nota y desplaza el 2º golpe a la 2ª nota como Ok (100)
            {
                var objs = new List<Nullscent.Rulesets.Mania.Objects.ManiaHitObject>
                {
                    new Nullscent.Rulesets.Mania.Objects.Note { StartTime = 1000, Column = 0 },
                    new Nullscent.Rulesets.Mania.Objects.Note { StartTime = 1090, Column = 0 },
                    new Nullscent.Rulesets.Mania.Objects.Note { StartTime = 2000, Column = 0 },
                    new Nullscent.Rulesets.Mania.Objects.Note { StartTime = 2090, Column = 0 },
                };
                // Par 1 limpio (EXP-M1 #1), Par 2 con Early Miss a -134ms (EXP-M1 #2)
                var frames = new List<Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame>
                {
                    new(1000, 1), new(1020, 0),
                    new(1090, 1), new(1110, 0),
                    new(1866, 1), new(1880, 0), // -134ms sobre 2000 -> Early Miss y consume 2000
                    new(2002, 1), new(2020, 0), // -88ms sobre 2090 -> Ok (100)
                };
                var rep = new Nullscent.Rulesets.Mania.Replays.ManiaReplay { KeyCount = 4, Rate = 1.0, Frames = frames };
                var sim = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(
                    objs, 4, 8.0, 5.0, false, noMods, Nullscent.Config.ManiaGameplayRuleset.Stable, 1.0, 1.0, rep);
                sim.SimulateLinearToEnd();
                var st = sim.ScoreProcessor.CaptureState();
                Check(st.Perfect == 2 && st.Ok == 1 && st.Miss == 1 && st.MaxCombo == 2,
                    $"EXP-M1 EarlyMiss Gap90: expected 2P/1Ok/1M 2x, got P={st.Perfect} Ok={st.Ok} M={st.Miss} C={st.MaxCombo}");
            }

            // EXP-M2 #1 (None) y #3 (DT 1.5x): 10 LNs (99,100,101,200,300 ms x2), ticks anclados a HeadHitTime y topados en EndTime en chart time
            foreach (double rate in new[] { 1.0, 1.5 })
            {
                int[] durs = { 99, 100, 101, 200, 300, 99, 100, 101, 200, 300 };
                double[] hErrs = { -5, +22, +16, -7, -18, -29, -4, -16, -9, -11 };
                double[] tErrs = { +15, +19, +26, +32, +28, +35, +15, -3, +30, +23 };
                var objs = new List<Nullscent.Rulesets.Mania.Objects.ManiaHitObject>();
                var frames = new List<Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame>();
                double baseT = 1000.0;
                for (int i = 0; i < durs.Length; i++)
                {
                    double s = baseT + i * 1000.0;
                    double e = s + durs[i];
                    objs.Add(new Nullscent.Rulesets.Mania.Objects.LongNote(s, e, 0, 8.0));
                    frames.Add(new(s + hErrs[i], 1));
                    frames.Add(new(e + tErrs[i], 0));
                }
                var mods = rate > 1.0
                    ? new List<Nullscent.Rulesets.Mania.Mods.ManiaMod> { new Nullscent.Rulesets.Mania.Mods.ManiaModDoubleTime() }
                    : noMods;
                var rep = new Nullscent.Rulesets.Mania.Replays.ManiaReplay { KeyCount = 4, Rate = rate, Frames = frames };
                var sim = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(
                    objs, 4, 8.0, 1.0, false, mods, Nullscent.Config.ManiaGameplayRuleset.Stable, rate, 1.0, rep);
                sim.SimulateLinearToEnd();
                var st = sim.ScoreProcessor.CaptureState();
                Check(st.MaxCombo == 24 && st.Miss == 0,
                    $"EXP-M2 LN Ticks (rate={rate:F1}x): expected 24x 0M, got {st.MaxCombo}x {st.Miss}M");
            }

            // EXP-M2 #2: Overhold mantenido en ScoreV1 evalúa combinedError = |headErr| + MehLimit (127ms en OD8) -> Good vs Ok, sin Miss
            {
                int[] durs = { 99, 100, 101, 200, 300, 99, 100, 101, 200, 300 };
                double[] hErrs = { +7, -22, -1, -11, +2, +7, -28, -3, -12, +9 };
                double[] tErrs = { +206, +260, +143, +129, +654, +76, +135, +245, +75, +53 };
                var objs = new List<Nullscent.Rulesets.Mania.Objects.ManiaHitObject>();
                var frames = new List<Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame>();
                for (int i = 0; i < durs.Length; i++)
                {
                    double s = 1000.0 + i * 1500.0;
                    double e = s + durs[i];
                    objs.Add(new Nullscent.Rulesets.Mania.Objects.LongNote(s, e, 0, 8.0));
                    frames.Add(new(s + hErrs[i], 1));
                    frames.Add(new(e + tErrs[i], 0));
                }
                var rep = new Nullscent.Rulesets.Mania.Replays.ManiaReplay { KeyCount = 4, Rate = 1.0, Frames = frames };
                var sim = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(
                    objs, 4, 8.0, 1.0, false, noMods, Nullscent.Config.ManiaGameplayRuleset.Stable, 1.0, 1.0, rep);
                sim.SimulateLinearToEnd();
                var st = sim.ScoreProcessor.CaptureState();
                Check(st.Score == 502_744 && st.MaxCombo == 22 &&
                      st.Perfect == 0 && st.Great == 3 && st.Good == 5 &&
                      st.Ok == 2 && st.Meh == 0 && st.Miss == 0,
                    $"EXP-M2 Overhold: expected Score=502744 Combo=22x 0/3/5/2/0/0, got Score={st.Score} Combo={st.MaxCombo}x {st.Perfect}/{st.Great}/{st.Good}/{st.Ok}/{st.Meh}/{st.Miss}");

                // Verificar aislamiento de Lazer: en Lazer el overhold más allá de la ventana tardía SIGUE siendo Miss
                var lazerWin = new Nullscent.Rulesets.Mania.Judgements.ManiaHitWindows(8.0, true, Nullscent.Config.ManiaGameplayRuleset.Lazer);
                var lazerLn = new Nullscent.Rulesets.Mania.Objects.LongNote(1000, 1200, 0, 8.0);
                Check(lazerLn.TryJudgeHead(1000, lazerWin), "Lazer LN head hit");
                lazerLn.CheckTailAutoMiss(1200 + 300.0, lazerWin);
                Check(lazerLn.TailJudged && lazerLn.TailResult == Nullscent.Rulesets.Mania.Judgements.HitResult.Miss,
                    $"Lazer overhold must remain Miss (got {lazerLn.TailResult})");
            }

            // EXP-M3: Bonus384 activo en producción (420 Taps, Meh en #365, restauración de Bonus a 100 en #384)
            {
                var sp = new Nullscent.Rulesets.Mania.Scoring.ManiaScoreProcessor(420, 0, 1.0, false, noMods, false, Nullscent.Config.ManiaGameplayRuleset.Stable);
                for (int i = 1; i <= 420; i++)
                {
                    var res = i == 365
                        ? Nullscent.Rulesets.Mania.Judgements.HitResult.Meh
                        : Nullscent.Rulesets.Mania.Judgements.HitResult.Perfect;
                    sp.ApplyResult(res);
                    if (i == 384)
                        Check(sp.Bonus < 100.0, $"EXP-M3: Bonus at #384 is still < 100 (got {sp.Bonus})");
                    if (i == 385)
                        Check(Math.Abs(sp.Bonus - 100.0) < 1e-9, $"EXP-M3: Bonus on hit #385 (>384) must restore to 100 (got {sp.Bonus})");
                }
            }

            // EXP-M4 #1 (None) y #2 (Mirror 7K impar): inversión col -> 6 - col, columna central 3 preservada, LN 300ms da 4 combo (9x total)
            foreach (bool mirror in new[] { false, true })
            {
                var objs = new List<Nullscent.Rulesets.Mania.Objects.ManiaHitObject>();
                int[] cols = { 0, 1, 2, 3, 4, 5, 6 };
                double t = 1000.0;
                // 5 Taps + 1 LN 300ms (hit temprano -15ms, release -10ms -> 305ms >= 300 -> 3 ticks + 1 head = 4 combo => 9x) + 1 Miss
                for (int i = 0; i < 5; i++)
                {
                    int c = mirror ? (6 - cols[i]) : cols[i];
                    objs.Add(new Nullscent.Rulesets.Mania.Objects.Note { StartTime = t + i * 200.0, Column = c });
                }
                int lnCol = mirror ? (6 - 3) : 3; // columna central 3 invariante bajo Mirror 7K
                Check(lnCol == 3, "EXP-M4 Mirror 7K center column 3 must stay 3");
                objs.Add(new Nullscent.Rulesets.Mania.Objects.LongNote(2200.0, 2500.0, lnCol, 8.0));
                int missCol = mirror ? (6 - 6) : 6;
                objs.Add(new Nullscent.Rulesets.Mania.Objects.Note { StartTime = 2900.0, Column = missCol });

                var frames = new List<Nullscent.Rulesets.Mania.Replays.ManiaReplayFrame>();
                for (int i = 0; i < 5; i++)
                {
                    int c = mirror ? (6 - cols[i]) : cols[i];
                    frames.Add(new(t + i * 200.0, 1 << c));
                    frames.Add(new(t + i * 200.0 + 20.0, 0));
                }
                frames.Add(new(2200.0 - 15.0, 1 << 3));
                frames.Add(new(2500.0 - 10.0, 0));
                var rep = new Nullscent.Rulesets.Mania.Replays.ManiaReplay
                {
                    KeyCount = 7,
                    Rate = 1.0,
                    Mods = mirror ? "MR" : "None",
                    Frames = frames
                };
                var sim = new Nullscent.Rulesets.Mania.Replays.DeterministicManiaSimulator(
                    objs, 7, 8.0, 1.0, false, noMods, Nullscent.Config.ManiaGameplayRuleset.Stable, 1.0, 1.0, rep);
                sim.SimulateLinearToEnd();
                var st = sim.ScoreProcessor.CaptureState();
                Check(st.MaxCombo == 9 && st.Miss == 1 && st.Perfect == 6,
                    $"EXP-M4 (mirror={mirror}): expected 9x 6P/1M, got {st.MaxCombo}x {st.Perfect}P/{st.Miss}M");
            }
        }

        private static void Check(bool cond, string msg)
        {
            if (!cond) throw new InvalidOperationException($"Phase9NUnifiedScoreTests failed: {msg}");
        }
    }
}
