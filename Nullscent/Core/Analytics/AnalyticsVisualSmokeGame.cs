#if DEBUG
#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Config;
using Nullscent.Core.PlayerData;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.Rulesets.Mania.UI;
using Nullscent.Screens;

namespace Nullscent.Core.Analytics
{
    /// <summary>
    /// Arnes gráfico aislado (solo Debug) para capturar PlayerAnalyticsOverlay en 800x600, 1280x720 y 1920x1080
    /// con datos sintéticos representativos, sin tocar el historial real del usuario.
    /// </summary>
    internal sealed class AnalyticsVisualSmokeGame : Game1
    {
        private readonly string _outputDir;
        private bool _captured;

        public AnalyticsVisualSmokeGame(string outputDir)
        {
            _outputDir = outputDir;
        }

        protected override void Draw(GameTime gameTime)
        {
            base.Draw(gameTime);
            if (_captured) return;
            _captured = true;

            try
            {
                Directory.CreateDirectory(_outputDir);
                var (records, samples) = BuildSyntheticFixture();
                string tempStorePath = Path.Combine(Path.GetTempPath(), $"nullscent-vis-{Guid.NewGuid():N}.jsonl");
                using var dummyStore = new JsonlPlayerHistoryStore(tempStorePath);
                var queryService = new AnalyticsQueryService(dummyStore, tempStorePath);
                using var overlay = new PlayerAnalyticsOverlay(this, queryService);
                var sb = GameSpriteBatch;

                var resolutions = new (int W, int H)[] { (800, 600), (1280, 720), (1920, 1080) };
                var tabs = new (PlayerAnalyticsOverlay.AnalyticsTab Tab, string Tag)[]
                {
                    (PlayerAnalyticsOverlay.AnalyticsTab.Dashboard, "dashboard"),
                    (PlayerAnalyticsOverlay.AnalyticsTab.ColumnsAndTiming, "columns_timing")
                };

                foreach (var (w, h) in resolutions)
                {
                    using var rt = new RenderTarget2D(GraphicsDevice, w, h, false, SurfaceFormat.Color, DepthFormat.None);
                    foreach (var (tab, tag) in tabs)
                    {
                        overlay.LoadSyntheticForVisualTest(records, samples, 4, tab);
                        GraphicsDevice.SetRenderTarget(rt);
                        GraphicsDevice.Clear(new Color(14, 18, 16));
                        overlay.Draw(sb, w, h);
                        GraphicsDevice.SetRenderTarget(null);

                        string pngPath = Path.Combine(_outputDir, $"analytics_{tag}_{w}x{h}.png");
                        using var fs = File.Create(pngPath);
                        rt.SaveAsPng(fs, w, h);
                        Console.WriteLine($"[AnalyticsVisualSmoke] Saved {pngPath}");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[AnalyticsVisualSmoke] ERROR: {ex}");
                Environment.ExitCode = 1;
            }
            finally
            {
                try { GraphicsDevice.SetRenderTarget(null); } catch { }
                Exit();
            }
        }

        private static (List<PlayAttemptRecord> Records, List<HitErrorSample> Samples) BuildSyntheticFixture()
        {
            var rng = new Random(2027);
            var records = new List<PlayAttemptRecord>(36);
            var baseTime = DateTimeOffset.UtcNow.AddDays(-14);
            Guid sessionId = Guid.NewGuid();
            string[] titles = { "Galaxy Collapse", "Freedom Dive", "Triumph & Regret", "Xronier", "Halcyon", "Blue Zenith" };

            for (int i = 0; i < 36; i++)
            {
                if (i % 6 == 0) sessionId = Guid.NewGuid();
                string title = titles[i % titles.Length];
                double acc = 93.0 + (i * 0.16) + (rng.NextDouble() - 0.5) * 1.4;
                acc = Math.Clamp(acc, 88.0, 99.85);
                double ur = Math.Clamp(112.0 - i * 0.8 + (rng.NextDouble() - 0.5) * 10.0, 62.0, 140.0);
                double mean = (rng.NextDouble() - 0.45) * 10.0;
                int hits = 600 + (i % 4) * 120;
                int miss = rng.Next(0, 8);

                records.Add(new PlayAttemptRecord
                {
                    AttemptId = Guid.NewGuid(),
                    SessionId = sessionId,
                    TimestampUtc = baseTime.AddHours(i * 8),
                    BeatmapHash = $"syn_hash_{i % titles.Length}",
                    Title = title,
                    Artist = "Synthetic Artist",
                    DifficultyName = "4K Insane",
                    KeyCount = 4,
                    Ruleset = ManiaGameplayRuleset.Lazer,
                    SessionKind = PlaySessionKind.NormalGameplay,
                    Outcome = miss > 6 ? PracticeAttemptOutcome.Failed : PracticeAttemptOutcome.Completed,
                    InitialRate = 1.0,
                    FinalRate = 1.0,
                    EffectivePracticeMs = 115000.0,
                    Score = 880000 + i * 2400,
                    Accuracy = acc,
                    MaxCombo = 320 + i * 10,
                    Grade = acc >= 95 ? "S" : "A",
                    PerfectCount = (int)(hits * 0.72),
                    GreatCount = (int)(hits * 0.22),
                    GoodCount = (int)(hits * 0.04),
                    OkCount = (int)(hits * 0.015),
                    MehCount = (int)(hits * 0.005),
                    MissCount = miss,
                    UnstableRate = ur,
                    MeanOffsetMs = mean,
                    EarlyCount = hits / 2,
                    LateCount = hits / 2,
                    PeakKps = 22 + (i % 6),
                    ColumnSummaries = new List<ColumnTimingSummary>
                    {
                        new() { Column = 0, HitCount = hits / 4, MissCount = miss / 4, MeanOffsetMs = mean - 2.2, StdDevMs = ur / 10.0, TapCount = 110, LnHeadCount = 25, LnTailCount = 25 },
                        new() { Column = 1, HitCount = hits / 4, MissCount = miss / 4, MeanOffsetMs = mean + 0.6, StdDevMs = ur / 10.5, TapCount = 115, LnHeadCount = 22, LnTailCount = 22 },
                        new() { Column = 2, HitCount = hits / 4, MissCount = miss / 4, MeanOffsetMs = mean + 1.4, StdDevMs = ur / 9.8, TapCount = 112, LnHeadCount = 24, LnTailCount = 24 },
                        new() { Column = 3, HitCount = hits / 4, MissCount = miss - 3 * (miss / 4), MeanOffsetMs = mean - 0.5, StdDevMs = ur / 9.2, TapCount = 108, LnHeadCount = 28, LnTailCount = 28 }
                    }
                });
            }

            var samples = new List<HitErrorSample>(600);
            for (int i = 0; i < 600; i++)
            {
                int col = i % 4;
                double t = 1000.0 + i * 180.0;
                // Distribución pseudo-gaussiana (suma de 3 uniformes)
                double offset = ((rng.NextDouble() + rng.NextDouble() + rng.NextDouble()) / 3.0 - 0.5) * 90.0 + (col == 0 ? -4.0 : col == 3 ? 3.5 : 0.0);
                HitNoteKind kind = (i % 5) switch { 0 => HitNoteKind.LongNoteHead, 1 => HitNoteKind.LongNoteTail, _ => HitNoteKind.Tap };
                bool isMiss = (i % 47 == 0) || (col == 3 && i > 400 && i % 19 == 0);
                HitResult res = isMiss ? HitResult.Miss
                    : Math.Abs(offset) <= 16 ? HitResult.Perfect
                    : Math.Abs(offset) <= 38 ? HitResult.Great
                    : Math.Abs(offset) <= 68 ? HitResult.Good
                    : HitResult.Ok;
                samples.Add(new HitErrorSample(t, isMiss ? double.NaN : offset, res, col, kind));
            }

            return (records, samples);
        }
    }
}
#endif
