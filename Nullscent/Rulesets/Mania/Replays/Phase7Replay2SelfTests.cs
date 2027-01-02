#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Microsoft.Xna.Framework;
using Nullscent.Config;
using Nullscent.Core.Analytics;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.Rulesets.Mania.Mods;
using Nullscent.Rulesets.Mania.Objects;
using Nullscent.Rulesets.Mania.Scoring;

namespace Nullscent.Rulesets.Mania.Replays
{
    internal static class Phase7Replay2SelfTests
    {
        public static void RunAll()
        {
            TestNsrV1AndV2BackwardCompatibility();
            TestDeterministicSeekForwardAndBackward();
            TestReplayMarkerBuilderAndNavigation();
            TestReplayPlaybackControllerAndTimelineHit();
            TestReplayLibraryCatalogAndPathTraversal();
            TestDeterministicEquivalenceLinearVsSeek();
            TestLiveColumnVisualEquivalence100PercentLnAfterSeek();
            TestFailRecoveryOnBackwardSeek();
            TestGhostReplayCompatibilityAndZeroAllocSampling();
            Console.WriteLine("[Phase7Replay2SelfTests] All assertions passed.");
        }

        private static void TestNsrV1AndV2BackwardCompatibility()
        {
            string dir = Path.Combine(Path.GetTempPath(), $"nullscent-p7-nsr-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                // Guardar y leer v1 legado (NSR1)
                var v1 = new ManiaReplay
                {
                    FormatVersion = 1,
                    BeatmapHash = "hash_v1",
                    BeatmapTitle = "Legacy Replay",
                    KeyCount = 4,
                    Frames = new List<ManiaReplayFrame> { new(100, 1), new(200, 0) }
                };
                string v1Path = Path.Combine(dir, "legacy.nsr");
                NsrReplayCodec.Save(v1Path, v1);
                var loadedV1 = NsrReplayCodec.Load(v1Path);
                Check(loadedV1.FormatVersion == 1 && loadedV1.Frames.Count == 2 && loadedV1.Markers.Count == 0,
                    "v1 NSR1 roundtrip");

                // Guardar y leer v2 (NSR2) con Markers + TimingSnapshot + Ruleset + OD
                var samples = new List<HitErrorSample>
                {
                    new(1000, -10, HitResult.Perfect, 0, HitNoteKind.Tap),
                    new(2000, double.NaN, HitResult.Miss, 1, HitNoteKind.Tap),
                    new(2400, double.NaN, HitResult.Miss, 2, HitNoteKind.Tap),
                    new(5000, 80, HitResult.Meh, 3, HitNoteKind.LongNoteTail)
                };
                var v2 = new ManiaReplay
                {
                    FormatVersion = ManiaReplay.CurrentFormatVersion,
                    BeatmapHash = "hash_v2",
                    BeatmapTitle = "Modern Replay",
                    Ruleset = "Lazer",
                    OverallDifficulty = 8.5f,
                    KeyCount = 4,
                    Frames = new List<ManiaReplayFrame> { new(1000, 1), new(1050, 0), new(2000, 2), new(2050, 0) },
                    Markers = ReplayMarkerBuilder.BuildFromSamples(samples, 1.0),
                    TimingSnapshot = CompactTimingSnapshot.FromSamples(Guid.NewGuid(), "hash_v2", samples, 4, 1.0)
                };
                string v2Path = Path.Combine(dir, "modern.nsr");
                NsrReplayCodec.Save(v2Path, v2);
                var loadedV2 = NsrReplayCodec.Load(v2Path);
                Check(loadedV2.FormatVersion == 2 && loadedV2.Ruleset == "Lazer" && Math.Abs(loadedV2.OverallDifficulty - 8.5f) < 1e-4f,
                    "v2 metadata preserved");
                Check(loadedV2.Markers.Count == 2 && loadedV2.Markers[0].Kind == "miss_cluster" && loadedV2.Markers[1].Kind == "large_error",
                    $"v2 markers preserved (got {loadedV2.Markers.Count})");
                Check(loadedV2.TimingSnapshot != null && loadedV2.TimingSnapshot.TotalSamples == 2,
                    "v2 compact timing snapshot preserved");
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        private static void TestDeterministicSeekForwardAndBackward()
        {
            var replay = new ManiaReplay
            {
                KeyCount = 4,
                Frames = new List<ManiaReplayFrame>
                {
                    new(100, 0b0001),
                    new(200, 0b0011),
                    new(300, 0b0010),
                    new(400, 0b0000),
                    new(1000, 0b1000),
                    new(1100, 0b0000)
                }
            };
            var player = new ManiaReplayPlayer(replay, 4);
            var events = new List<(int Col, double T, bool Pressed)>();

            // Avanzar hasta 250ms -> columnas 0 y 1 activas (0b0011)
            player.Advance(250, (c, t, p) => events.Add((c, t, p)));
            Check(player.ActiveMask == 0b0011 && player.FrameIndex == 2, "advance to 250ms");

            // Seek adelante a 1050ms -> debe liberar 0 y 1 sin dejar teclas pegadas y reconstruir ActiveMask = 0b1000
            var releases = new List<int>();
            player.SeekTo(1050, (c, _, p) => { if (!p) releases.Add(c); });
            Check(releases.Count == 2 && releases.Contains(0) && releases.Contains(1), "seek releases active keys");
            Check(player.ActiveMask == 0b1000 && player.FrameIndex == 5, $"seek forward state (mask={player.ActiveMask}, idx={player.FrameIndex})");

            // Seek atrás a 150ms -> debe liberar col 3, restaurar ActiveMask = 0b0001 y FrameIndex = 1
            releases.Clear();
            player.SeekTo(150, (c, _, p) => { if (!p) releases.Add(c); });
            Check(releases.Count == 1 && releases[0] == 3, "seek backward releases previous key");
            Check(player.ActiveMask == 0b0001 && player.FrameIndex == 1, $"seek backward state (mask={player.ActiveMask}, idx={player.FrameIndex})");

            // Continuar reproducción tras seek atrás -> reproduce frame 200ms exactamente
            events.Clear();
            player.Advance(210, (c, t, p) => events.Add((c, t, p)));
            Check(events.Count == 1 && events[0] == (1, 200.0, true), "deterministic playback after backward seek");
        }

        private static void TestReplayMarkerBuilderAndNavigation()
        {
            var samples = new List<HitErrorSample>
            {
                new(5000, double.NaN, HitResult.Miss, 0, HitNoteKind.Tap),
                new(5400, double.NaN, HitResult.Miss, 1, HitNoteKind.Tap),
                new(20000, -95.0, HitResult.Meh, 2, HitNoteKind.Tap),
                new(45000, double.NaN, HitResult.Miss, 3, HitNoteKind.Tap)
            };
            var markers = ReplayMarkerBuilder.BuildFromSamples(samples, 1.0);
            Check(markers.Count == 3 && markers[0].Label == "2 misses", "cluster grouping");

            var replay = new ManiaReplay { Markers = markers };
            var ctrl = new ReplayPlaybackController(replay, 60000.0, 1.0);
            double? next1 = ctrl.FindNextMarkerTime(0);
            Check(next1.HasValue && Math.Abs(next1.Value - 4000.0) < 1e-6, "next marker with 1s pre-roll");
            double? next2 = ctrl.FindNextMarkerTime(6000.0);
            Check(next2.HasValue && Math.Abs(next2.Value - 19000.0) < 1e-6, "second marker");
            double? prev = ctrl.FindPreviousMarkerTime(25000.0);
            Check(prev.HasValue && Math.Abs(prev.Value - 19000.0) < 1e-6, "previous marker");
        }

        private static void TestReplayPlaybackControllerAndTimelineHit()
        {
            var ctrl = new ReplayPlaybackController(new ManiaReplay(), 120000.0, 1.0);
            Check(ctrl.TogglePause() && ctrl.IsPaused, "toggle pause on");
            Check(Math.Abs(ctrl.ComputeFrameStep(10000.0, +1) - 10050.0) < 1e-6, "frame step forward");
            Check(Math.Abs(ctrl.ComputeFrameStep(10000.0, -1) - 9950.0) < 1e-6, "frame step backward");
            Check(Math.Abs(ctrl.SetSpeed(0.10) - ReplayPlaybackController.MinSpeed) < 1e-6, "speed lower clamp 0.25x");
            Check(Math.Abs(ctrl.SetSpeed(3.50) - ReplayPlaybackController.MaxSpeed) < 1e-6, "speed upper clamp 2.00x");

            // Regresión F6/F7: bajar más allá del mínimo y volver a subir debe responder en el 1er F7 y aterrizar exacto en 1.00x
            ctrl.SetSpeed(0.50);
            Check(Math.Abs(ctrl.AdjustSpeed(-0.10) - 0.25) < 1e-6, "F6 from 0.50 -> 0.25");
            Check(Math.Abs(ctrl.AdjustSpeed(-0.10) - 0.25) < 1e-6, "repeated F6 clamps cleanly at 0.25");
            Check(Math.Abs(ctrl.AdjustSpeed(+0.10) - 0.50) < 1e-6, "first F7 from 0.25 -> 0.50 immediately");
            for (int i = 0; i < 5; i++) ctrl.AdjustSpeed(+0.10);
            Check(Math.Abs(ctrl.PlaybackSpeed - 1.00) < 1e-6, $"5x F7 from 0.50 lands on exact 1.00x (got {ctrl.PlaybackSpeed})");

            var bar = ReplayTimelineBar.ComputeBarRect(1280, 720);
            Check(ReplayTimelineBar.TryHitSeek(bar, new Point(bar.X + bar.Width / 2, bar.Y + bar.Height / 2), 120000.0, out double midT) &&
                  Math.Abs(midT - 60000.0) < 500.0, "timeline bar click-to-seek midpoint");
        }

        private static void TestReplayLibraryCatalogAndPathTraversal()
        {
            string dir = Path.Combine(Path.GetTempPath(), $"nullscent-p7-lib-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                var svc = new ReplayLibraryService(dir);
                var r1 = new ManiaReplay { BeatmapHash = "hashA", BeatmapTitle = "Map A", Score = 950000, PlayedAtUtc = DateTime.UtcNow.AddMinutes(-5) };
                var r2 = new ManiaReplay { BeatmapHash = "hashB", BeatmapTitle = "Map B", Score = 880000, PlayedAtUtc = DateTime.UtcNow };

                string p1 = svc.SaveReplaySafe(r1, "..\\..\\escape_attempt.nsr");
                Check(Path.GetDirectoryName(p1)!.Equals(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase),
                    "path traversal neutralized into replays directory");
                svc.SaveReplaySafe(r2, "map_b.nsr");

                var all = svc.ListReplays();
                Check(all.Count == 2 && all[0].BeatmapHash == "hashB", "catalog sorted newest first");
                var filtered = svc.ListReplays("hashA");
                Check(filtered.Count == 1 && filtered[0].Score == 950000, "catalog filtered by BeatmapHash");
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        private static void TestDeterministicEquivalenceLinearVsSeek()
        {
            var configs = new (string Name, int Keys, ManiaGameplayRuleset Ruleset, double Rate, List<ManiaMod> Mods)[]
            {
                ("4K Classic 1.0x", 4, ManiaGameplayRuleset.Stable, 1.0, new List<ManiaMod>()),
                ("4K Lazer 1.0x", 4, ManiaGameplayRuleset.Lazer, 1.0, new List<ManiaMod>()),
                ("7K Lazer DT 1.5x", 7, ManiaGameplayRuleset.Lazer, 1.5, new List<ManiaMod> { new ManiaModDoubleTime() }),
                ("4K Classic HT 0.75x", 4, ManiaGameplayRuleset.Stable, 0.75, new List<ManiaMod> { new ManiaModHalfTime() })
            };

            foreach (var cfg in configs)
            {
                var objects = BuildRichSyntheticChart(cfg.Keys, durationMs: 32000.0);
                var replay = BuildImperfectReplayFromChart(objects, cfg.Keys, cfg.Rate);

                // 1. Simulador de referencia (reproducción lineal pura)
                var linear = new DeterministicManiaSimulator(
                    objects, cfg.Keys, 8.0, 7.0, false, cfg.Mods, cfg.Ruleset, cfg.Rate, 1.0, replay);

                // 2. Simulador con checkpoints + seeks aleatorios y dentro de LNs
                var seeker = new DeterministicManiaSimulator(
                    objects, cfg.Keys, 8.0, 7.0, false, cfg.Mods, cfg.Ruleset, cfg.Rate, 1.0, replay);
                seeker.BuildCheckpoints(intervalMs: 5000.0);

                // Puntos de prueba: inicio, dentro de LN activa, acorde, mitad, cerca del final, pasado el final
                double[] checkpointsToVerify = { 0.0, 1250.0, 4800.0, 7650.0, 12500.0, 18350.0, 25000.0, 31500.0, 34000.0 };

                // Hacer saltos aleatorios previos (adelante/atrás/repetidos) para probar ausencia de estado residual
                double[] randomJumps = { 28000.0, 3000.0, 19500.0, 0.0, 33000.0, 7650.0, 1200.0 };
                foreach (double jt in randomJumps)
                    seeker.SeekTo(jt);

                foreach (double t in checkpointsToVerify)
                {
                    linear.StepTo(t);
                    seeker.SeekTo(t);
                    AssertSimulatorStatesEqual(linear, seeker, $"{cfg.Name} @ {t}ms");
                }

                // Probar seek hacia atrás tras llegar al final (regresar a mitad de LN en 7650ms)
                var linearRefMid = new DeterministicManiaSimulator(
                    objects, cfg.Keys, 8.0, 7.0, false, cfg.Mods, cfg.Ruleset, cfg.Rate, 1.0, replay);
                linearRefMid.StepTo(7650.0);
                seeker.SeekTo(7650.0);
                AssertSimulatorStatesEqual(linearRefMid, seeker, $"{cfg.Name} backward seek @ 7650ms");
            }
        }

        /// <summary>
        /// Regresión visual/lógica sobre Column + DrawableLongNote reales en un mapa 100% LN 4K (caso Love Mode):
        /// verifica que tras consumir drawables de _drawableHitObjects y hacer seek adelante/atrás,
        /// las notas activas y futuras NO desaparecen y coinciden exactamente con reproducción lineal.
        /// </summary>
        private static void TestLiveColumnVisualEquivalence100PercentLnAfterSeek()
        {
            // 100% LN chart (80 LNs repartidas en 4 columnas durante 24s)
            var objects = new List<ManiaHitObject>();
            for (int i = 0; i < 80; i++)
            {
                double start = 1000.0 + i * 280.0;
                objects.Add(new LongNote(start, start + 220.0, i % 4, 8.0));
            }
            var replay = ManiaReplayPlayer.GenerateAutoReplay(objects, 4, "love_mode_syn", "Love Mode", "Test", "4K", 1.0);
            var mods = new List<ManiaMod>();

            // Crear 4 columnas reales para el test de seek (sin GraphicsDevice: pixel=null no se usa en Update/Input)
            var seekCols = new UI.Column[4];
            var seekScore = new ManiaScoreProcessor(0, objects.Count, 7.0, false, mods, isScoreV2: true, ruleset: ManiaGameplayRuleset.Lazer);
            for (int c = 0; c < 4; c++)
            {
                seekCols[c] = new UI.Column(c, c * 80, 80, 720, null!, 8.0, null, isScoreV2: true, totalColumnCount: 4,
                    skinManager: null, ruleset: ManiaGameplayRuleset.Lazer, speedMultiplier: 1.0, difficultyMultiplier: 1.0);
                seekCols[c].SuppressEffects = true;
            }
            foreach (var obj in objects)
            {
                var ln = (LongNote)obj;
                seekCols[ln.Column].AddHitObject(new LongNote(ln.StartTime, ln.EndTime, ln.Column, 8.0));
            }

            var sim = new DeterministicManiaSimulator(objects, 4, 8.0, 7.0, false, mods, ManiaGameplayRuleset.Lazer, 1.0, 1.0, replay);
            sim.BuildCheckpoints(intervalMs: 5000.0);

            // 1. Reproducir linealmente hasta t=10.000ms (consumiendo y eliminando drawables reales de _drawableHitObjects)
            var player = new ManiaReplayPlayer(replay, 4);
            for (double t = 0; t <= 10_000.0; t += 20.0)
            {
                player.Advance(t, (col, time, pressed) =>
                {
                    if (pressed) seekCols[col].OnKeyPress(time, seekScore);
                    else seekCols[col].OnKeyRelease(time, seekScore);
                });
                for (int c = 0; c < 4; c++)
                    seekCols[c].Update(t, seekScore, 24.0, 0.85f, true, 600, 0, 720, 1.0);
            }
            int activeBeforeSeek = 0;
            for (int c = 0; c < 4; c++) activeBeforeSeek += seekCols[c].DrawableHitObjects.Count;
            Check(activeBeforeSeek < objects.Count && activeBeforeSeek > 20,
                $"some LNs must have been consumed before seek (remaining={activeBeforeSeek})");

            // 2. Seek ADELANTE (+5s a 15.000ms) -> reproducía el bug de desaparición total de notas
            sim.SeekTo(15_000.0);
            seekScore.RestoreState(sim.ScoreProcessor.CaptureState());
            for (int c = 0; c < 4; c++) sim.ApplyToLiveColumn(seekCols[c], c);

            // Simular varios frames después del seek para confirmar que Column.Update NO borra las notas futuras
            for (int c = 0; c < 4; c++)
                seekCols[c].Update(15_016.0, seekScore, 24.0, 0.85f, true, 600, 0, 720, 1.0);

            int activeAfterForwardSeek = 0;
            for (int c = 0; c < 4; c++) activeAfterForwardSeek += seekCols[c].DrawableHitObjects.Count;
            Check(activeAfterForwardSeek >= 25,
                $"future LNs must remain visible after forward seek (got {activeAfterForwardSeek})");

            // 3. Seek ATRÁS (a 3.000ms) -> las LNs ya consumidas deben reaparecer intactas
            sim.SeekTo(3_000.0);
            seekScore.RestoreState(sim.ScoreProcessor.CaptureState());
            for (int c = 0; c < 4; c++) sim.ApplyToLiveColumn(seekCols[c], c);
            for (int c = 0; c < 4; c++)
                seekCols[c].Update(3_016.0, seekScore, 24.0, 0.85f, true, 600, 0, 720, 1.0);

            int activeAfterBackwardSeek = 0;
            for (int c = 0; c < 4; c++) activeAfterBackwardSeek += seekCols[c].DrawableHitObjects.Count;
            Check(activeAfterBackwardSeek > activeBeforeSeek,
                $"consumed LNs must reappear after backward seek (got {activeAfterBackwardSeek}, before={activeBeforeSeek})");

            for (int c = 0; c < 4; c++) seekCols[c].Dispose();
        }

        private static void TestFailRecoveryOnBackwardSeek()
        {
            var objects = BuildRichSyntheticChart(4, durationMs: 20000.0);
            // Replay vacío (todos misses) con healthDrainEnabled = true -> provoca Fail
            var emptyReplay = new ManiaReplay { KeyCount = 4, Frames = new List<ManiaReplayFrame>() };
            var sim = new DeterministicManiaSimulator(
                objects, 4, 8.0, 9.0, healthDrainEnabled: true, new List<ManiaMod>(), ManiaGameplayRuleset.Lazer, 1.0, 1.0, emptyReplay);
            sim.BuildCheckpoints(intervalMs: 5000.0);

            sim.SeekTo(19000.0);
            Check(sim.HasFailed && sim.ScoreProcessor.Health <= 0.0, "empty replay fails under high HP drain");

            // Seek atrás al inicio -> debe restaurar HasFailed=false, Health=1.0 y 0 misses
            sim.SeekTo(200.0);
            Check(!sim.HasFailed && Math.Abs(sim.ScoreProcessor.Health - 1.0) < 1e-6 &&
                  sim.ScoreProcessor.Statistics[HitResult.Miss] == 0,
                "backward seek before fail restores non-failed state and full health");
        }

        private static void TestGhostReplayCompatibilityAndZeroAllocSampling()
        {
            var objects = BuildRichSyntheticChart(4, durationMs: 25000.0);
            var replay = BuildImperfectReplayFromChart(objects, 4, 1.0);
            replay.BeatmapHash = "hash_ghost_1";
            replay.Ruleset = "Lazer";
            replay.Rate = 1.0;

            var badMap = GhostReplayTimeline.ValidateCompatibility(replay, "other_hash", 4, ManiaGameplayRuleset.Lazer, 1.0);
            Check(!badMap.IsSupported, "different beatmap hash rejected");

            var badKeys = GhostReplayTimeline.ValidateCompatibility(replay, "hash_ghost_1", 7, ManiaGameplayRuleset.Lazer, 1.0);
            Check(!badKeys.IsSupported, "different keycount rejected");

            var diffRate = GhostReplayTimeline.ValidateCompatibility(replay, "hash_ghost_1", 4, ManiaGameplayRuleset.Stable, 1.25);
            Check(diffRate.IsSupported && !diffRate.IsFullyComparable && diffRate.Warnings.Count == 2,
                "different rate/ruleset reports explicit warnings");

            var timeline = GhostReplayTimeline.Build(
                replay, objects, "hash_ghost_1", 4, 8.0, 7.0, new List<ManiaMod>(), ManiaGameplayRuleset.Lazer, 1.0, 1.0);
            Check(timeline != null && timeline.Compatibility.IsFullyComparable && timeline.SampleCount > 100,
                "ghost timeline built");

            // Verificar 0 bytes asignados en 10.000 muestreos consecutivos
            _ = timeline!.SampleAt(5000.0);
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            long scoreAcc = 0;
            for (int i = 0; i < 10_000; i++)
                scoreAcc += timeline.SampleAt((i * 2.5) % 25000.0).Score;
            long allocAfter = GC.GetAllocatedBytesForCurrentThread();
            Check(allocAfter == allocBefore && scoreAcc > 0,
                $"ghost SampleAt must allocate 0 bytes (allocated {allocAfter - allocBefore}B)");
        }

        public static void RunReplayBenchmark()
        {
            Console.WriteLine("[Phase7Bench] Replay 7B Scalability Benchmark (3 / 10 / 30 min dense charts + LNs, O(N + C*A) checkpoints):");
            var scenarios = new (string Label, int Keys, ManiaGameplayRuleset Ruleset, double Rate, double DurationMs)[]
            {
                ("3m  4K Lazer 1.0x", 4, ManiaGameplayRuleset.Lazer, 1.0, 180_000.0),
                ("3m  4K Classic 1.0x", 4, ManiaGameplayRuleset.Stable, 1.0, 180_000.0),
                ("10m 4K Lazer 1.0x", 4, ManiaGameplayRuleset.Lazer, 1.0, 600_000.0),
                ("30m 4K Lazer 1.0x", 4, ManiaGameplayRuleset.Lazer, 1.0, 1_800_000.0),
                ("30m 7K Lazer DT 1.5x", 7, ManiaGameplayRuleset.Lazer, 1.5, 1_800_000.0)
            };

            var rng = new Random(70707);
            foreach (var sc in scenarios)
            {
                var objects = BuildRichSyntheticChart(sc.Keys, durationMs: sc.DurationMs);
                var replay = BuildImperfectReplayFromChart(objects, sc.Keys, sc.Rate);
                var mods = Math.Abs(sc.Rate - 1.5) < 0.01 ? new List<ManiaMod> { new ManiaModDoubleTime() } : new List<ManiaMod>();

                var sim = new DeterministicManiaSimulator(
                    objects, sc.Keys, 8.0, 7.0, false, mods, sc.Ruleset, sc.Rate, 1.0, replay);
                double buildMs = sim.BuildCheckpoints(intervalMs: 5000.0);

                // Warmup + 200 random seeks (adelante, atrás, dentro de LNs)
                sim.SeekTo(sc.DurationMs * 0.5);
                var totalSeek = new double[200];
                var cursorSeek = new double[200];
                var restoreSeek = new double[200];
                var resimSeek = new double[200];
                long seekAllocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 200; i++)
                {
                    double t = rng.NextDouble() * sc.DurationMs;
                    sim.SeekTo(t);
                    var tel = sim.LastSeekTelemetry;
                    totalSeek[i] = tel.TotalSeekMs;
                    cursorSeek[i] = tel.CursorSeekMs;
                    restoreSeek[i] = tel.RestoreCheckpointMs;
                    resimSeek[i] = tel.ResimulationMs;
                }
                long avgSeekAlloc = (GC.GetAllocatedBytesForCurrentThread() - seekAllocBefore) / 200;
                Array.Sort(totalSeek);
                Array.Sort(cursorSeek);
                Array.Sort(restoreSeek);
                Array.Sort(resimSeek);

                var gSw = Stopwatch.StartNew();
                var ghost = GhostReplayTimeline.Build(
                    replay, objects, "bench_hash", sc.Keys, 8.0, 7.0, mods, sc.Ruleset, sc.Rate, 1.0);
                gSw.Stop();

                var gSampleSw = new Stopwatch();
                _ = ghost!.SampleAt(5000.0);
                long gAllocBefore = GC.GetAllocatedBytesForCurrentThread();
                gSampleSw.Start();
                long sum = 0;
                for (int i = 0; i < 100_000; i++)
                    sum += ghost.SampleAt((i * 1.8) % sc.DurationMs).Score;
                gSampleSw.Stop();
                long gAlloc = GC.GetAllocatedBytesForCurrentThread() - gAllocBefore;

                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "[Phase7Bench] {0,-20} | Obj={1,5} | CP({2,3})={3,5:F1}ms ({4,6:F1}KiB) | Seek P50={5:F3}ms (Cur={6:F4} Rest={7:F3} Resim={8:F3}) P95={9:F3}ms P99={10:F3}ms Alloc/seek={11}B | Ghost={12:F1}ms ({13:F1}KiB) 100k={14:F2}ms ({15}B)",
                    sc.Label, objects.Count, sim.CheckpointCount, buildMs, sim.EstimateCheckpointMemoryBytes() / 1024.0,
                    totalSeek[100], cursorSeek[100], restoreSeek[100], resimSeek[100], totalSeek[190], totalSeek[198], avgSeekAlloc,
                    gSw.Elapsed.TotalMilliseconds, ghost.EstimatedMemoryBytes / 1024.0, gSampleSw.Elapsed.TotalMilliseconds, gAlloc));
                Check(sum > 0 && gAlloc == 0, "ghost bench integrity");
            }
        }

        private static void AssertSimulatorStatesEqual(DeterministicManiaSimulator a, DeterministicManiaSimulator b, string ctx)
        {
            var sa = a.ScoreProcessor;
            var sb = b.ScoreProcessor;
            Check(sa.Score == sb.Score, $"{ctx}: Score {sa.Score} vs {sb.Score}");
            Check(sa.Combo == sb.Combo, $"{ctx}: Combo {sa.Combo} vs {sb.Combo}");
            Check(sa.MaxCombo == sb.MaxCombo, $"{ctx}: MaxCombo {sa.MaxCombo} vs {sb.MaxCombo}");
            Check(Math.Abs(sa.AccuracyPercent - sb.AccuracyPercent) < 1e-6, $"{ctx}: Acc {sa.AccuracyPercent:F6} vs {sb.AccuracyPercent:F6}");
            Check(Math.Abs(sa.Health - sb.Health) < 1e-6, $"{ctx}: Health {sa.Health:F6} vs {sb.Health:F6}");
            Check(a.HasFailed == b.HasFailed, $"{ctx}: HasFailed {a.HasFailed} vs {b.HasFailed}");
            Check(a.PressedMask == b.PressedMask, $"{ctx}: PressedMask {a.PressedMask} vs {b.PressedMask}");
            Check(a.Samples.Count == b.Samples.Count, $"{ctx}: Samples {a.Samples.Count} vs {b.Samples.Count}");

            foreach (HitResult r in Enum.GetValues(typeof(HitResult)))
                Check(sa.Statistics[r] == sb.Statistics[r], $"{ctx}: Stat[{r}] {sa.Statistics[r]} vs {sb.Statistics[r]}");

            for (int i = 0; i < a.ObjectCount; i++)
            {
                var oa = a.GetSimulatedObject(i);
                var ob = b.GetSimulatedObject(i);
                Check(oa.IsJudged == ob.IsJudged && oa.HitResult == ob.HitResult, $"{ctx}: Obj[{i}] judged/result mismatch");
                if (oa is LongNote la && ob is LongNote lb)
                {
                    Check(la.State == lb.State && la.HeadJudged == lb.HeadJudged && la.TailJudged == lb.TailJudged &&
                          la.HeadResult == lb.HeadResult && la.TailResult == lb.TailResult,
                        $"{ctx}: LN[{i}] state mismatch");
                }
            }
        }

        private static List<ManiaHitObject> BuildRichSyntheticChart(int keyCount, double durationMs)
        {
            var list = new List<ManiaHitObject>();
            double t = 1000.0;
            int step = 0;
            while (t < durationMs - 600.0)
            {
                int col = step % keyCount;
                if (step % 7 == 0)
                {
                    // Acorde de 2 notas simultáneas
                    list.Add(new Note { StartTime = t, Column = col });
                    list.Add(new Note { StartTime = t, Column = (col + 2) % keyCount });
                    t += 150.0;
                }
                else if (step % 5 == 0)
                {
                    // Long Note de 450 ms
                    list.Add(new LongNote(t, t + 450.0, col, 8.0));
                    t += 220.0;
                }
                else
                {
                    list.Add(new Note { StartTime = t, Column = col });
                    t += 120.0;
                }
                step++;
            }
            return list;
        }

        private static ManiaReplay BuildImperfectReplayFromChart(List<ManiaHitObject> objects, int keyCount, double rate)
        {
            // Generar un replay realista con offsets variados (early/late), algunos early releases en LNs y misses
            var edges = new List<(double Time, bool Pressed, int Col)>();
            for (int i = 0; i < objects.Count; i++)
            {
                if (i % 23 == 0) continue; // miss deliberado
                var obj = objects[i];
                double offset = ((i % 7) - 3) * 8.0 * rate; // -24ms .. +24ms
                if (obj is LongNote ln)
                {
                    double pressT = Math.Max(0.0, ln.StartTime + offset);
                    double relT = (i % 15 == 0)
                        ? ln.StartTime + (ln.EndTime - ln.StartTime) * 0.5 // early release deliberado
                        : ln.EndTime + offset * 0.8;
                    if (relT <= pressT + 10.0) relT = pressT + 20.0;
                    edges.Add((pressT, true, ln.Column));
                    edges.Add((relT, false, ln.Column));
                }
                else
                {
                    double pressT = Math.Max(0.0, obj.StartTime + offset);
                    edges.Add((pressT, true, obj.Column));
                    edges.Add((pressT + 25.0, false, obj.Column));
                }
            }
            edges.Sort((a, b) => a.Time != b.Time ? a.Time.CompareTo(b.Time) : a.Pressed.CompareTo(b.Pressed));

            var frames = new List<ManiaReplayFrame>(edges.Count);
            int mask = 0;
            foreach (var e in edges)
            {
                int bit = 1 << e.Col;
                int next = e.Pressed ? (mask | bit) : (mask & ~bit);
                if (next != mask)
                {
                    mask = next;
                    frames.Add(new ManiaReplayFrame(e.Time, mask));
                }
            }
            return new ManiaReplay
            {
                FormatVersion = ManiaReplay.CurrentFormatVersion,
                KeyCount = keyCount,
                Rate = rate,
                PlayerName = "TestPlayer",
                Frames = frames
            };
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException($"Phase7Replay2SelfTests failed: {message}");
        }
    }
}
