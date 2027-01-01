#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Nullscent.Config;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.Rulesets.Mania.UI;

namespace Nullscent.Core.PlayerData
{
    /// <summary>
    /// Pruebas deterministas para Fase 2 — Player Data Foundation:
    /// persistencia JSONL append-only, deduplicación, exclusión de Replay/Autoplay,
    /// recuperación ante corrupción, migración de esquema, concurrencia multihilo,
    /// índices por beatmap y muestras de timing extendidas (columna + tipo de nota).
    /// </summary>
    internal static class PlayerDataSelfTests
    {
        public static void RunAll()
        {
            TestAdmissionPolicy();
            TestExtendedTimingSamplesAndColumnSummaries();
            TestPersistenceDeduplicationCorruptionAndMigration();
            TestConcurrencyAndBeatmapIndex();
            Console.WriteLine("[PlayerDataTests] Persistence, dedup, corruption recovery, migration, concurrency, index, and column-timing checks passed.");
        }

        private static void TestAdmissionPolicy()
        {
            var baseRec = new PlayAttemptRecord
            {
                BeatmapHash = "abc123",
                SessionKind = PlaySessionKind.NormalGameplay,
                Outcome = PracticeAttemptOutcome.Completed,
                PerfectCount = 10
            };
            Check(PlayerAttemptPolicy.ShouldRecord(baseRec), "Normal completed attempt is admitted");

            // Replay y Autoplay siempre excluidos
            Check(!PlayerAttemptPolicy.ShouldRecord(new PlayAttemptRecord { SessionKind = PlaySessionKind.Replay, Outcome = PracticeAttemptOutcome.Completed, PerfectCount = 50 }),
                "Replay is excluded from player statistics");
            Check(!PlayerAttemptPolicy.ShouldRecord(new PlayAttemptRecord { SessionKind = PlaySessionKind.Autoplay, Outcome = PracticeAttemptOutcome.Completed, PerfectCount = 50 }),
                "Autoplay is excluded from player statistics");

            // Abandonos/reinicios triviales (<3 juicios y <2000ms) se descartan; fails siempre se guardan
            Check(!PlayerAttemptPolicy.ShouldRecord(new PlayAttemptRecord
            {
                SessionKind = PlaySessionKind.NormalGameplay,
                Outcome = PracticeAttemptOutcome.ManualRestart,
                PerfectCount = 1,
                EffectivePracticeMs = 500
            }), "Trivial accidental restart (<3 hits and <2s) is ignored");
            Check(PlayerAttemptPolicy.ShouldRecord(new PlayAttemptRecord
            {
                SessionKind = PlaySessionKind.NormalGameplay,
                Outcome = PracticeAttemptOutcome.ManualRestart,
                PerfectCount = 5,
                EffectivePracticeMs = 1200
            }), "Meaningful restart (>=3 hits) is preserved");
            Check(PlayerAttemptPolicy.ShouldRecord(new PlayAttemptRecord
            {
                SessionKind = PlaySessionKind.NormalGameplay,
                Outcome = PracticeAttemptOutcome.Failed,
                MissCount = 1,
                EffectivePracticeMs = 800
            }), "Failed attempt is always recorded");

            Check(PlayerAttemptPolicy.ShouldRecord(new PlayAttemptRecord
            {
                SessionKind = PlaySessionKind.SegmentPractice,
                Outcome = PracticeAttemptOutcome.ManualRestart,
                PerfectCount = 1,
                EffectivePracticeMs = 800
            }), "Short segment practice attempt (>=1 hit) is not discarded as accidental");

            // Práctica modificada / segmentos no califican para rankings normales
            Check(PlayerAttemptPolicy.IsEligibleForNormalRankings(PlaySessionKind.NormalGameplay) &&
                  !PlayerAttemptPolicy.IsEligibleForNormalRankings(PlaySessionKind.SegmentPractice) &&
                  !PlayerAttemptPolicy.IsEligibleForNormalRankings(PlaySessionKind.ModifiedPractice),
                "Only NormalGameplay qualifies for normal rankings");
        }

        private static void TestExtendedTimingSamplesAndColumnSummaries()
        {
            var samples = new List<HitErrorSample>
            {
                new(1000, -10, HitResult.Great, Column: 0, NoteKind: HitNoteKind.Tap),
                new(1100, 10, HitResult.Great, Column: 0, NoteKind: HitNoteKind.LongNoteHead),
                new(1200, 0, HitResult.Miss, Column: 0, NoteKind: HitNoteKind.LongNoteTail),
                new(1300, -5, HitResult.Perfect, Column: 3, NoteKind: HitNoteKind.Tap),
                new(1400, -5, HitResult.Perfect, Column: 3, NoteKind: HitNoteKind.Tap),
                new(1500, 2, HitResult.Perfect) // muestra legada sin columna (-1) -> ignorada sin error
            };

            var cols = HitTimingStats.ComputeColumnSummaries(samples, keyCount: 4, rate: 1.0);
            Check(cols.Count == 4, "Produces 1 summary per column");
            Check(cols[0].HitCount == 2 && cols[0].MissCount == 1 && Math.Abs(cols[0].MeanOffsetMs) < 1e-3 &&
                  Math.Abs(cols[0].StdDevMs - 10.0) < 1e-3 &&
                  cols[0].TapCount == 1 && cols[0].LnHeadCount == 1 && cols[0].LnTailCount == 1,
                "Column 0 computes exact mean, stddev, miss count, and Tap/LN breakdown");
            Check(cols[3].HitCount == 2 && Math.Abs(cols[3].MeanOffsetMs - (-5.0)) < 1e-3 && cols[3].StdDevMs == 0.0,
                "Column 3 computes exact mean and zero stddev");
        }

        private static void TestPersistenceDeduplicationCorruptionAndMigration()
        {
            string dir = Path.Combine(Path.GetTempPath(), $"nullscent-pdata-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "play_history.jsonl");
            try
            {
                Guid dupId = Guid.NewGuid();
                Guid legacyId = Guid.NewGuid();

                using (var store = new JsonlPlayerHistoryStore(path))
                {
                    var rec = new PlayAttemptRecord
                    {
                        AttemptId = dupId,
                        BeatmapHash = "hashA",
                        Title = "Test Map",
                        Accuracy = 98.25,
                        Score = 950000,
                        PerfectCount = 100,
                        Outcome = PracticeAttemptOutcome.Completed,
                        SessionKind = PlaySessionKind.NormalGameplay
                    };
                    Check(store.EnqueueAttempt(rec), "First enqueue succeeds");
                    Check(!store.EnqueueAttempt(rec), "Duplicate AttemptId is rejected in-memory");
                    store.Flush(3000);
                }

                // Inyectar línea truncada SIN salto de línea final + escribir un nuevo registro válido después!
                // Debe insertar '\n' separador automáticamente para NO perder el nuevo registro válido.
                Guid postTruncId = Guid.NewGuid();
                Guid futureId = Guid.NewGuid();
                File.AppendAllText(path, "{\"SchemaVersion\":1,\"AttemptId\":\"trunc-no-newline");
                File.AppendAllText(path, $"\n{{\"SchemaVersion\":99,\"AttemptId\":\"{futureId}\",\"BeatmapHash\":\"hashC\",\"Accuracy\":99.0,\"Outcome\":1,\"SessionKind\":0,\"PerfectCount\":10}}"); // sin \n final!

                using (var storeReopen = new JsonlPlayerHistoryStore(path))
                {
                    Check(storeReopen.EnqueueAttempt(new PlayAttemptRecord
                    {
                        AttemptId = postTruncId,
                        BeatmapHash = "hashD",
                        Accuracy = 97.5,
                        Score = 920000,
                        PerfectCount = 40,
                        Outcome = PracticeAttemptOutcome.Completed,
                        SessionKind = PlaySessionKind.NormalGameplay
                    }), "Enqueue after truncated/no-newline file succeeds");
                    storeReopen.Flush(3000);
                }

                // Inyectar también registro legado SchemaVersion=0 y duplicado en disco
                File.AppendAllText(path, $"{{\"SchemaVersion\":0,\"AttemptId\":\"{legacyId}\",\"BeatmapHash\":\"hashB\",\"Accuracy\":91.5,\"Outcome\":1,\"SessionKind\":0,\"PerfectCount\":20}}\n");
                File.AppendAllText(path, $"{{\"SchemaVersion\":1,\"AttemptId\":\"{dupId}\",\"BeatmapHash\":\"hashA\",\"Accuracy\":98.25,\"Outcome\":1,\"SessionKind\":0,\"PerfectCount\":100}}\n");

                using (var store2 = new JsonlPlayerHistoryStore(path))
                {
                    var all = store2.ReadAll(out var report);
                    Check(all.Count == 4 && report.CorruptedLinesSkipped == 1 && report.DuplicateIdsSkipped == 1 &&
                          report.MigratedRecords == 1 && report.FutureSchemaRecords == 1 &&
                          all.Any(r => r.AttemptId == postTruncId),
                        $"Recovery/no-newline/dedup/migration/future exact (loaded={all.Count}, corrupt={report.CorruptedLinesSkipped}, dup={report.DuplicateIdsSkipped}, mig={report.MigratedRecords}, future={report.FutureSchemaRecords})");
                    var migrated = all.First(r => r.AttemptId == legacyId);
                    Check(migrated.SchemaVersion == PlayAttemptRecord.CurrentSchemaVersion && migrated.InitialRate == 1.0 && migrated.FinalRate == 1.0,
                        "Legacy SchemaVersion=0 record migrated non-destructively");
                }

                // Verificar observabilidad de fallos del escritor (archivo bloqueado exclusivamente -> WriteFailureCount > 0)
                string blockedPath = Path.Combine(dir, "blocked.jsonl");
                using (var exclusiveHolder = new FileStream(blockedPath + ".lock", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                using (var blockedStore = new JsonlPlayerHistoryStore(blockedPath))
                {
                    bool eventFired = false;
                    blockedStore.WriteFailed += (_, _) => eventFired = true;
                    blockedStore.EnqueueAttempt(new PlayAttemptRecord
                    {
                        AttemptId = Guid.NewGuid(),
                        BeatmapHash = "hashErr",
                        PerfectCount = 10,
                        Outcome = PracticeAttemptOutcome.Completed,
                        SessionKind = PlaySessionKind.NormalGameplay
                    });
                    blockedStore.Flush(3000);
                    Check(blockedStore.WriteFailureCount == 1 && !string.IsNullOrEmpty(blockedStore.LastWriteError) && eventFired,
                        "Writer failure under lock contention is observable via WriteFailureCount, LastWriteError, and WriteFailed event");
                }
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static void TestConcurrencyAndBeatmapIndex()
        {
            string dir = Path.Combine(Path.GetTempPath(), $"nullscent-pdata-conc-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "play_history.jsonl");
            try
            {
                using (var store = new JsonlPlayerHistoryStore(path))
                {
                    var tasks = Enumerable.Range(0, 8).Select(t => Task.Run(() =>
                    {
                        for (int i = 0; i < 25; i++)
                        {
                            store.EnqueueAttempt(new PlayAttemptRecord
                            {
                                AttemptId = Guid.NewGuid(),
                                BeatmapHash = (i % 2 == 0) ? "map1" : "map2",
                                SessionKind = (t == 0 && i == 0) ? PlaySessionKind.SegmentPractice : PlaySessionKind.NormalGameplay,
                                Outcome = PracticeAttemptOutcome.Completed,
                                Accuracy = (t == 0 && i == 0) ? 99.99 : 95.0 + (i % 4),
                                Score = 900000 + i * 1000,
                                UnstableRate = 80.0 + i,
                                EffectivePracticeMs = 30000,
                                PerfectCount = 50
                            });
                        }
                    })).ToArray();
                    Task.WaitAll(tasks);
                    store.Flush(5000);

                    var all = store.ReadAll(out var report);
                    Check(all.Count == 200 && report.CorruptedLinesSkipped == 0 && report.DuplicateIdsSkipped == 0,
                        $"8 concurrent threads persisted all 200 attempts cleanly (got {all.Count}, corrupt={report.CorruptedLinesSkipped})");

                    var idx = JsonlPlayerHistoryStore.BuildBeatmapIndex(all);
                    Check(idx.Count == 2 && idx["map1"].AttemptCount == 104 && idx["map2"].AttemptCount == 96,
                        "BeatmapPracticeIndex aggregates attempts per beatmap accurately");
                    // SegmentPractice con 99.99% NO debe contaminar BestAccuracy de ranking normal
                    Check(idx["map1"].BestAccuracy < 99.0,
                        "SegmentPractice accuracy does not contaminate normal ranking BestAccuracy in BeatmapPracticeIndex");
                }
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException($"PlayerData regression: {message}");
        }
    }
}
