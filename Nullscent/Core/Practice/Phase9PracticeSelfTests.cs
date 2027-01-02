#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Nullscent.Beatmap;
using Nullscent.Core.Library;
using Nullscent.Gameplay;
using Nullscent.Rulesets.Mania.Objects;
using Nullscent.UI;

namespace Nullscent.Core.Practice
{
    internal static class Phase9PracticeSelfTests
    {
        public static void RunAll()
        {
            TestBookmarksSegmentsPersistenceAndCorruptionRecovery();
            TestAbLoopBoundaryPoliciesAndLongNotes();
            TestProgressiveRateTraining();
            TestSmartAutoRetryGuardsAndNoFalseTriggers();
            TestPracticeGoalsAndMissingMetrics();
            TestCountdownAndColumnPractice();
            TestMetronomeTimingSyncAndZeroAlloc();
            TestBeatmapCompositionStatsFiltersAndLoveModeCase();
            TestSettingsRegistryAndBilingualDiscovery();
            Console.WriteLine("[Phase9PracticeSelfTests] All assertions passed.");
        }

        private static void TestBookmarksSegmentsPersistenceAndCorruptionRecovery()
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "nullscent_p9_store_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tmpDir);
            try
            {
                string storePath = Path.Combine(tmpDir, "practice-data.json");
                const string mapHash = "abcdef0123456789abcdef0123456789";

                var store = new PracticeDataStore(storePath);
                var bm1 = store.AddOrUpdateBookmark(mapHash, new BeatmapBookmark { TimeMs = 12_000, Label = "Intro", ColorHex = "#22CC88" }, "Test Song", "4K");
                var bm2 = store.AddOrUpdateBookmark(mapHash, new BeatmapBookmark { TimeMs = 45_000, Label = "Stream" });
                var seg = store.AddOrUpdateSegment(mapHash, new PracticeSegment { Name = "Chorus", StartTimeMs = 12_000, EndTimeMs = 45_000, BookmarkStartId = bm1.Id, BookmarkEndId = bm2.Id });
                store.AddOrUpdateGoal(mapHash, new PracticeGoal { Name = "98% Acc", Metric = PracticeGoalMetric.Accuracy, TargetValue = 98.0 });

                // Reabrir en nueva instancia -> persistencia intacta por BeatmapHash (independiente de rutas de disco)
                var reloaded = new PracticeDataStore(storePath);
                var rec = reloaded.GetRecord(mapHash);
                Check(rec.Bookmarks.Count == 2 && rec.Bookmarks[0].Label == "Intro" && rec.Bookmarks[1].TimeMs == 45_000, "bookmarks persisted and sorted");
                Check(rec.Segments.Count == 1 && rec.Segments[0].Id == seg.Id, "segment persisted");
                Check(reloaded.GetActiveGoals(mapHash).Count == 1, "goal persisted");

                // Navegación adelante/atrás
                var nextBm = reloaded.NavigateBookmark(mapHash, 15_000, forward: true);
                Check(nextBm != null && nextBm.Label == "Stream", "navigate bookmark forward");
                var prevBm = reloaded.NavigateBookmark(mapHash, 44_000, forward: false);
                Check(prevBm != null && prevBm.Label == "Intro", "navigate bookmark backward");

                // Exportación / importación portable sin rutas locales
                string exported = reloaded.ExportBeatmapBundleJson(mapHash);
                Check(!exported.Contains("C:\\", StringComparison.OrdinalIgnoreCase) && !exported.Contains(tmpDir, StringComparison.OrdinalIgnoreCase),
                    "exported bundle contains no local filesystem paths");
                var otherStore = new PracticeDataStore(Path.Combine(tmpDir, "practice-data-2.json"));
                Check(otherStore.TryImportBeatmapBundleJson(exported, out int impBm, out int impSeg, out int impGoals) && impBm == 2 && impSeg == 1 && impGoals == 1,
                    "imported bundle cleanly into separate store");

                // Recuperación ante archivo corrupto
                string corruptPath = Path.Combine(tmpDir, "corrupt-practice.json");
                File.WriteAllText(corruptPath, "{ invalid json :::");
                var corruptStore = new PracticeDataStore(corruptPath);
                corruptStore.EnsureLoaded();
                Check(corruptStore.RecoveredFromCorruption && File.Exists(corruptPath + ".corrupt"), "corrupt store recovered safely with backup");
            }
            finally
            {
                try { Directory.Delete(tmpDir, recursive: true); } catch { }
            }
        }

        private static void TestAbLoopBoundaryPoliciesAndLongNotes()
        {
            var objs = new List<ManiaHitObject>
            {
                new Note { StartTime = 5_000, Column = 0 },                     // antes de A
                new LongNote(8_000, 12_000, 1),                                 // cruza A (inicia antes)
                new Note { StartTime = 10_500, Column = 2 },                    // dentro de [A, B]
                new LongNote(18_000, 22_000, 3),                                // inicia dentro, cola cruza B
                new Note { StartTime = 25_000, Column = 0 }                     // después de B
            };

            var incTail = PracticeSegment.FilterSegmentObjects(objs, 10_000, 20_000, SegmentBoundaryPolicy.StrictStartIncludeTail);
            Check(incTail.Count == 2 && incTail[0].StartTime == 10_500 && incTail[1] is LongNote ln1 && ln1.EndTime == 22_000,
                "StrictStartIncludeTail excludes pre-A objects/LNs and preserves tail of LNs starting in [A,B]");

            var strict = PracticeSegment.FilterSegmentObjects(objs, 10_000, 20_000, SegmentBoundaryPolicy.StrictContained);
            Check(strict.Count == 1 && strict[0].StartTime == 10_500,
                "StrictContained excludes LNs whose tail exceeds B");

            var sec = PracticeSectionConfig.Normalize(10_000, 20_000, 60_000, loopEnabled: true);
            sec.MaxRepetitions = 2;
            sec.PauseBetweenRepsMs = 600;
            Check(!sec.ShouldLoopAt(20_500, 20_000), "does not loop before PauseBetweenRepsMs");
            Check(sec.ShouldLoopAt(20_650, 20_000), "loops after PauseBetweenRepsMs");
            sec.CompletedRepetitions = 2;
            Check(!sec.ShouldLoopAt(21_000, 20_000), "stops looping once MaxRepetitions reached");
        }

        private static void TestProgressiveRateTraining()
        {
            var cfg = new ProgressiveRateConfig
            {
                Enabled = true,
                InitialRate = 0.85,
                MinRate = 0.70,
                MaxRate = 1.20,
                TargetRate = 1.00,
                StepUp = 0.05,
                StepDown = 0.05,
                MinAccuracy = 96.0,
                MaxMisses = 2,
                MaxUnstableRate = 100.0,
                RequiredConsecutivePasses = 2,
                FailurePolicy = ProgressiveRateFailurePolicy.StepDown
            };
            var session = new ProgressiveRateSession(cfg);
            Check(Math.Abs(session.CurrentRate - 0.85) < 1e-6, "starts at InitialRate");

            // Métrica UR ausente cuando MaxUnstableRate está configurado -> NO aprueba
            var dMissing = session.EvaluateCompletedAttempt(new ProgressiveRateAttemptMetrics(99.0, 0, 0, UnstableRate: null, MaPaRatio: 5.0, Failed: false));
            Check(!dMissing.PassedAttempt && Math.Abs(session.CurrentRate - 0.80) < 1e-6, "missing UR fails attempt and steps down");

            // Dos aprobados consecutivos -> sube velocidad 0.80 -> 0.85
            var d1 = session.EvaluateCompletedAttempt(new ProgressiveRateAttemptMetrics(97.5, 1, 0, 82.0, 4.0, false));
            Check(d1.PassedAttempt && Math.Abs(d1.NextRate - 0.80) < 1e-6 && d1.ConsecutivePasses == 1, "1/2 consecutive pass holds rate");
            var d2 = session.EvaluateCompletedAttempt(new ProgressiveRateAttemptMetrics(98.2, 0, 0, 78.0, 5.0, false));
            Check(d2.PassedAttempt && Math.Abs(d2.NextRate - 0.85) < 1e-6 && session.History.Count == 3, "2/2 consecutive passes steps rate up");
        }

        private static void TestSmartAutoRetryGuardsAndNoFalseTriggers()
        {
            // Desactivado por defecto
            var defCfg = new SmartAutoRetryConfig();
            Check(!defCfg.Enabled, "SmartAutoRetry must be disabled by default");

            var cfg = new SmartAutoRetryConfig
            {
                Enabled = true,
                MinAccuracy = 95.0,
                MaxMisses = 3,
                RetryOnUnreachableGoal = true,
                GracePeriodMs = 3000.0,
                MinJudgements = 10,
                CooldownMs = 1500.0,
                MaxConsecutiveRetries = 2
            };
            var guard = new SmartAutoRetryGuard(cfg);

            // Dentro del periodo de gracia -> NO dispara
            var early = guard.Evaluate(new SmartRetryLiveSnapshot(1200, 15, 80.0, 90.0, 5, 2, null, null, false), wallClockMs: 1200);
            Check(!early.ShouldRetry, "no retry during grace period");

            // Pocos juicios (< MinJudgements) -> NO dispara
            var few = guard.Evaluate(new SmartRetryLiveSnapshot(5000, 5, 70.0, 85.0, 5, 2, null, null, false), wallClockMs: 5000);
            Check(!few.ShouldRetry, "no retry before MinJudgements");

            // Condición real cumplida -> dispara con motivo claro
            var trig1 = guard.Evaluate(new SmartRetryLiveSnapshot(5000, 20, 92.0, 94.0, 4, 2, 120.0, 2.0, false), wallClockMs: 5000);
            Check(trig1.ShouldRetry && trig1.Reason != null && trig1.Reason.Contains("Misses"), "triggers retry with clear reason");

            // Cooldown -> bloqueado
            var cool = guard.Evaluate(new SmartRetryLiveSnapshot(5500, 25, 90.0, 93.0, 5, 2, 120.0, 2.0, false), wallClockMs: 5500);
            Check(!cool.ShouldRetry, "cooldown prevents rapid retry loop");

            // Segundo retry tras cooldown (objetivo inalcanzable) -> dispara; tercero bloqueado por MaxConsecutiveRetries=2
            var trig2 = guard.Evaluate(new SmartRetryLiveSnapshot(7500, 25, 96.0, 97.5, 0, 0, 80.0, 4.0, false), wallClockMs: 7500, targetAccuracyGoal: 98.5);
            Check(trig2.ShouldRetry && trig2.Reason!.Contains("inalcanzable"), "unreachable goal triggers retry");
            var capped = guard.Evaluate(new SmartRetryLiveSnapshot(10000, 30, 80.0, 85.0, 10, 5, 180.0, 1.0, false), wallClockMs: 10000);
            Check(!capped.ShouldRetry, "MaxConsecutiveRetries prevents infinite loops");

            // Cancelación manual inmediata
            guard.ResetConsecutiveCounter();
            guard.CancelManually();
            var cancelled = guard.Evaluate(new SmartRetryLiveSnapshot(15000, 30, 50.0, 60.0, 20, 10, 250.0, 0.5, false), wallClockMs: 15000);
            Check(!cancelled.ShouldRetry && guard.IsManuallyCancelled, "manual cancellation stops auto-retry immediately");
        }

        private static void TestPracticeGoalsAndMissingMetrics()
        {
            var gAcc = new PracticeGoal { Metric = PracticeGoalMetric.Accuracy, Comparison = PracticeGoalComparison.GreaterOrEqual, TargetValue = 98.0 };
            var gUr = new PracticeGoal { Metric = PracticeGoalMetric.UnstableRate, Comparison = PracticeGoalComparison.LessOrEqual, TargetValue = 85.0 };
            var gCol = new PracticeGoal { Metric = PracticeGoalMetric.ColumnAccuracy, Comparison = PracticeGoalComparison.GreaterOrEqual, TargetValue = 97.0, ColumnIndex = 2 };

            // Métrica ausente (null) NUNCA cuenta como objetivo cumplido
            var missingRes = PracticeGoalEvaluator.Evaluate(gUr, new PracticeGoalMeasurement(Accuracy: 99.5, UnstableRate: null));
            Check(!missingRes.HasValue && !missingRes.IsMet, "unavailable metric must never evaluate as met");

            var metAcc = PracticeGoalEvaluator.Evaluate(gAcc, new PracticeGoalMeasurement(Accuracy: 98.4));
            Check(metAcc.HasValue && metAcc.IsMet && metAcc.Progress01 >= 1.0, "accuracy goal met");

            var metCol = PracticeGoalEvaluator.Evaluate(gCol, new PracticeGoalMeasurement(ColumnAccuracies: new double?[] { 99.0, 96.0, 97.5, 98.0 }));
            Check(metCol.HasValue && metCol.IsMet, "per-column accuracy goal met");
        }

        private static void TestCountdownAndColumnPractice()
        {
            var cd = new CountdownTracker();
            cd.Start(3000.0);
            Check(cd.IsActive && cd.CurrentDisplaySecond == 3, "countdown starts at 3s");
            Check(cd.Update(500.0) == 3, "first tick announces 3");
            Check(cd.Update(600.0) == 2, "second tick announces 2");
            cd.Update(2000.0);
            Check(!cd.IsActive && cd.Progress01 >= 1.0, "countdown completes cleanly");

            // Column Practice: visual vs modified rules
            var cp = new ColumnPracticeConfig { Preset = ColumnPracticePreset.LeftHand, ExcludeFromEvaluation = false };
            Check(cp.HasExcludedColumns(4) && !cp.IsModifiedGameplayRules(4), "visual-only Column Practice is not modified rules");
            Check(cp.IsColumnActive(0, 4) && cp.IsColumnActive(1, 4) && !cp.IsColumnActive(2, 4) && !cp.IsColumnActive(3, 4), "4K LeftHand selects cols 0,1");

            cp.ExcludeFromEvaluation = true;
            Check(cp.IsModifiedGameplayRules(4), "ExcludeFromEvaluation marks attempt as modified rules");

            cp.Preset = ColumnPracticePreset.RightHand;
            Check(!cp.IsColumnActive(0, 7) && !cp.IsColumnActive(2, 7) && cp.IsColumnActive(3, 7) && cp.IsColumnActive(6, 7), "7K RightHand selects cols 3..6");
        }

        private static void TestMetronomeTimingSyncAndZeroAlloc()
        {
            var tps = new List<TimingPoint>
            {
                new() { Offset = 0.0, BeatLength = 500.0, Meter = 4, Uninherited = true },     // 120 BPM
                new() { Offset = 2000.0, BeatLength = 250.0, Meter = 4, Uninherited = true }   // 240 BPM
            };
            var metro = new MetronomeEngine(tps);
            var cfg = new MetronomeConfig { Enabled = true, AccentFirstBeat = true, Subdivision = 2, PlayDuringLeadIn = true };

            metro.ResetAt(-100.0, cfg.Subdivision);
            Check(metro.Update(0.0, cfg, 1000.0) == MetronomeTickKind.Accent, "beat 0 is Accent");
            Check(metro.Update(250.0, cfg, 1000.0) == MetronomeTickKind.Subdivision, "250ms is Subdivision at 120 BPM 1/2");
            Check(metro.Update(500.0, cfg, 1000.0) == MetronomeTickKind.Beat, "500ms is Beat");
            Check(metro.Update(2000.0, cfg, 1000.0) == MetronomeTickKind.Accent, "tempo change at 2000ms resets Accent cleanly");
            Check(metro.Update(2125.0, cfg, 1000.0) == MetronomeTickKind.Subdivision, "2125ms is Subdivision at 240 BPM 1/2");

            // Salto grande (seek) -> resincroniza sin ráfaga
            Check(metro.Update(50_000.0, cfg, 1000.0) == MetronomeTickKind.None, "large seek resyncs without burst");

            // Cero asignaciones en hot path
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10_000; i++)
                _ = metro.Update(50_000.0 + i * 0.5, cfg, 1000.0);
            long alloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Check(alloc == 0, $"MetronomeEngine.Update must allocate 0 bytes (got {alloc}B)");
        }

        private static void TestBeatmapCompositionStatsFiltersAndLoveModeCase()
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "nullscent_p9_comp_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tmpDir);
            try
            {
                // 1. Caso de referencia: 3475 objetos, 0 Tap Notes, 3475 Long Notes (100% LN) — equivalente a Love Mode — Love is Beautiful Pain
                string lnPath = Path.Combine(tmpDir, "love_mode_100ln.osu");
                var sb = new StringBuilder(160_000);
                sb.AppendLine("osu file format v14");
                sb.AppendLine("[General]");
                sb.AppendLine("Mode: 3");
                sb.AppendLine("[Metadata]");
                sb.AppendLine("Title:Love is Beautiful Pain");
                sb.AppendLine("Artist:Love Mode");
                sb.AppendLine("Version:4K 100% LN");
                sb.AppendLine("[Difficulty]");
                sb.AppendLine("CircleSize:4");
                sb.AppendLine("OverallDifficulty:8");
                sb.AppendLine("[TimingPoints]");
                sb.AppendLine("0,333.3333,4,2,1,70,1,0");
                sb.AppendLine("[HitObjects]");
                for (int i = 0; i < 3475; i++)
                {
                    int colX = (i % 4) * 128 + 64;
                    int t = 1000 + i * 45;
                    sb.Append(colX).Append(",192,").Append(t).Append(",128,0,").Append(t + 120).AppendLine(":0:0:0:0:");
                }
                File.WriteAllText(lnPath, sb.ToString());

                var parsedLn = BeatmapParser.ParseMetadataOnly(lnPath);
                Check(parsedLn.QuickObjectCount == 3475 && parsedLn.QuickTapCount == 0 && parsedLn.QuickLongNoteCount == 3475,
                    "100% LN chart counts 3475 objects, 0 taps, 3475 LNs (each LN = 1 object)");

                // 2. Persistencia en LibraryCacheV2 (bit 16 retrocompatible)
                string cachePath = Path.Combine(tmpDir, "cache.bin");
                var cache = new PersistentBeatmapCache
                {
                    Entries = new List<CachedBeatmapEntry>
                    {
                        CachedBeatmapEntry.FromBeatmap(lnPath, new FileInfo(lnPath).Length, DateTime.UtcNow, parsedLn, null, false)
                    }
                };
                Check(LibraryCacheV2.TrySave(cachePath, cache), "LibraryCacheV2 saved with composition stats");
                var loadedCache = LibraryCacheV2.TryReadBinary(cachePath, out _);
                Check(loadedCache != null && loadedCache.Entries.Count == 1 &&
                    loadedCache.Entries[0].TapNoteCount == 0 && loadedCache.Entries[0].LongNoteCount == 3475,
                    "LibraryCacheV2 round-trips TapNoteCount=0 and LongNoteCount=3475");

                // 3. Filtros de búsqueda: ln>=80%, ln=100%, taps=0, y distinción explícita entre null (desconocido) y 0
                var set = new BeatmapSet { Title = "Love is Beautiful Pain", Artist = "Love Mode" };
                var diff100Ln = new BeatmapDifficulty { DifficultyName = "LN", ObjectCount = 3475, TapNoteCount = 0, LongNoteCount = 3475 };
                var diff0Ln = new BeatmapDifficulty { DifficultyName = "Rice", ObjectCount = 1000, TapNoteCount = 1000, LongNoteCount = 0 };
                var diffMixed = new BeatmapDifficulty { DifficultyName = "Hybrid", ObjectCount = 1000, TapNoteCount = 500, LongNoteCount = 500 };
                var diffUnknown = new BeatmapDifficulty { DifficultyName = "LegacyUnknown", ObjectCount = 1000, TapNoteCount = null, LongNoteCount = null };

                var qLn100 = new BeatmapSearch("ln=100% taps=0");
                Check(qLn100.Matches(set, diff100Ln), "ln=100% taps=0 matches 100% LN chart");
                Check(!qLn100.Matches(set, diff0Ln), "ln=100% taps=0 rejects pure tap chart");
                Check(!qLn100.Matches(set, diffUnknown), "unknown composition (null) does not falsely match taps=0");

                var qLn80 = new BeatmapSearch("ln>=80%");
                Check(qLn80.Matches(set, diff100Ln) && !qLn80.Matches(set, diffMixed) && !qLn80.Matches(set, diffUnknown),
                    "ln>=80% filters accurately and distinguishes null vs 0");

                var qPureTap = new BeatmapSearch("ln=0%");
                Check(qPureTap.Matches(set, diff0Ln) && !qPureTap.Matches(set, diffUnknown),
                    "ln=0% matches real 0% LN and rejects unknown (null)");
            }
            finally
            {
                try { Directory.Delete(tmpDir, recursive: true); } catch { }
            }
        }

        private static void TestSettingsRegistryAndBilingualDiscovery()
        {
            var reg = new Settings.SettingsRegistry();
            reg.Register(new Settings.SettingDescriptor("practice.header", "PRÁCTICA", Settings.SettingCategoryId.Practice, "PRAC", Settings.SettingControlKind.Header, Settings.SettingApplyBehavior.Immediate, 0, CanFavorite: false));
            reg.Register(new Settings.SettingDescriptor("practice.countdown", "Cuenta regresiva (segundos)", Settings.SettingCategoryId.Practice, "PRAC", Settings.SettingControlKind.Selector, Settings.SettingApplyBehavior.Immediate, 1, Keywords: Settings.SettingsRegistry.InferDefaultKeywords("Cuenta regresiva (segundos)", Settings.SettingCategoryId.Practice, "PRAC")));
            reg.Register(new Settings.SettingDescriptor("practice.metronome", "Metrónomo en gameplay (Shift+M)", Settings.SettingCategoryId.Practice, "PRAC", Settings.SettingControlKind.Toggle, Settings.SettingApplyBehavior.Immediate, 2, Keywords: Settings.SettingsRegistry.InferDefaultKeywords("Metrónomo en gameplay (Shift+M)", Settings.SettingCategoryId.Practice, "PRAC")));
            reg.Register(new Settings.SettingDescriptor("integrations.header", "INTEGRACIONES", Settings.SettingCategoryId.Integrations, "RPC", Settings.SettingControlKind.Header, Settings.SettingApplyBehavior.Immediate, 3, CanFavorite: false));
            reg.Register(new Settings.SettingDescriptor("integrations.discord", "Discord Rich Presence", Settings.SettingCategoryId.Integrations, "RPC", Settings.SettingControlKind.Selector, Settings.SettingApplyBehavior.Immediate, 4, Keywords: Settings.SettingsRegistry.InferDefaultKeywords("Discord Rich Presence", Settings.SettingCategoryId.Integrations, "RPC")));

            var headers = new[] { 0, 3 };
            var collapsed = new HashSet<int> { 0 };
            var favs = new List<string>();
            var recents = new List<string>();

            // Categoría colapsada oculta sus hijos en vista normal, pero la búsqueda los encuentra igual
            var normalVis = reg.QueryVisibleIndices("", headers, collapsed, favs, recents);
            Check(normalVis.Contains(0) && !normalVis.Contains(1) && normalVis.Contains(4), "collapsed category hides children when query is empty");

            // Búsqueda bilingüe ES/EN: "countdown" encuentra "Cuenta regresiva (segundos)"
            var cdRes = reg.QueryVisibleIndices("countdown", headers, collapsed, favs, recents);
            Check(cdRes.Contains(1), "English alias 'countdown' finds Spanish 'Cuenta regresiva'");

            var metroRes = reg.QueryVisibleIndices("metronome", headers, collapsed, favs, recents);
            Check(metroRes.Contains(2), "English alias 'metronome' finds Spanish 'Metrónomo'");

            // Favoritos y recientes (@fav / @recent)
            Check(Settings.SettingsDiscoveryStore.ToggleFavorite(favs, "integrations.discord"), "ToggleFavorite adds id");
            var favRes = reg.QueryVisibleIndices("@fav", headers, collapsed, favs, recents);
            Check(favRes.Count == 1 && favRes[0] == 4, "@fav filter returns favorited settings");

            Settings.SettingsDiscoveryStore.RecordRecent(recents, "practice.metronome");
            var recRes = reg.QueryVisibleIndices("@recent", headers, collapsed, favs, recents);
            Check(recRes.Count == 1 && recRes[0] == 2, "@recent filter returns recently modified settings");
        }

        public static void RunPracticeBenchmark()
        {
            Console.WriteLine("[Phase9Bench] Advanced Practice Hot-Path Benchmark (200,000 ticks, steady-state):");
            var tps = new List<TimingPoint>
            {
                new() { Offset = 0.0, BeatLength = 375.0, Meter = 4, Uninherited = true },
                new() { Offset = 60_000.0, BeatLength = 300.0, Meter = 4, Uninherited = true }
            };
            var metro = new MetronomeEngine(tps);
            var metroOff = new MetronomeConfig { Enabled = false };
            var metroOn = new MetronomeConfig { Enabled = true, Subdivision = 4, AccentFirstBeat = true };
            var retryOff = new SmartAutoRetryGuard(new SmartAutoRetryConfig { Enabled = false });
            var retryOn = new SmartAutoRetryGuard(new SmartAutoRetryConfig { Enabled = true, MinAccuracy = 90.0, MaxMisses = 10 });
            var snap = new SmartRetryLiveSnapshot(10_000, 100, 98.5, 99.1, 1, 0, 75.0, 5.2, false);

            Measure("Metronome Disabled", () => { for (int i = 0; i < 200_000; i++) _ = metro.Update(i * 0.5, metroOff, 1000.0); });
            metro.ResetAt(0.0, 4);
            Measure("Metronome Active (1/4)", () => { for (int i = 0; i < 200_000; i++) _ = metro.Update(i * 0.5, metroOn, 1000.0); });
            Measure("SmartAutoRetry Disabled", () => { for (int i = 0; i < 200_000; i++) _ = retryOff.Evaluate(in snap, 10_000.0); });
            Measure("SmartAutoRetry Active", () => { for (int i = 0; i < 200_000; i++) _ = retryOn.Evaluate(in snap, 10_000.0); });
        }

        private static void Measure(string label, Action body)
        {
            body(); // warmup
            var sw = new Stopwatch();
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            sw.Start();
            body();
            sw.Stop();
            long alloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            double ns = sw.Elapsed.TotalNanoseconds / 200_000.0;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "[Phase9Bench] {0,-28} | {1,6:F1} ns/call | Total={2,5:F2}ms | Alloc={3}B",
                label, ns, sw.Elapsed.TotalMilliseconds, alloc));
            Check(alloc == 0, $"{label} must allocate 0 bytes in steady state (got {alloc}B)");
        }

        private static void Check(bool cond, string msg)
        {
            if (!cond) throw new InvalidOperationException($"Phase9PracticeSelfTests failed: {msg}");
        }
    }
}
