#nullable enable
#if DEBUG
using System;
using System.IO;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.Rulesets.Mania.Objects;
using Nullscent.Rulesets.Mania.UI;
using Nullscent.Rulesets.Mania.UI.Drawables;

namespace Nullscent.Beatmap
{
    internal static class ManiaScrollSelfTests
    {
        public static void RunAll()
        {
            CheckTempoAndEffectMerging();
            CheckDominantTempo();
            CheckParsedProjectionAndPreference();
            CheckPlaybackRateScrollConsistency();
            CheckExtremeLegacyTempo();
            CheckOsuManiaScrollSpeedEquivalence();
            Console.WriteLine("[ScrollTests] 6 deterministic BPM/SV & osu!mania scroll checks passed.");
        }

        private static void CheckExtremeLegacyTempo()
        {
            var points = new[]
            {
                Red(0, 428.571428571429), Red(1000, 4.28571428571429), Red(1001, 60_000_000),
                Red(1200, -100_000_000_000_000), Red(1500, 428.571428571429)
            };
            var stable = new ManiaScrollTimeline(points, 4000, legacyTempo: true);
            var lazer = new ManiaScrollTimeline(points, 4000);
            Near(stable.MainBeatLength / 4.28571428571429, stable.PositionAt(1001) - stable.PositionAt(1000),
                "classic retains a one-millisecond tempo spike");
            Near(stable.MainBeatLength * 199 / 60_000_000, stable.PositionAt(1200) - stable.PositionAt(1001),
                "classic retains the long beat interval after the spike");
            Near(stable.MainBeatLength * 300 / 1e14, stable.PositionAt(1500) - stable.PositionAt(1200),
                "extreme negative interval is visually stationary, never a teleport");
            Near(lazer.MainBeatLength / 6, lazer.PositionAt(1001) - lazer.PositionAt(1000), "lazer keeps its own tempo limits");
        }

        private static void CheckTempoAndEffectMerging()
        {
            var timeline = new ManiaScrollTimeline(new[]
            {
                Red(0, 500), Green(600, -200),
                Green(1000, -100), Red(1000, 250), Red(1000, 300), Green(1000, -200),
                Green(1250, -1000), Red(1400, 500), Green(1900, double.NaN),
                Green(2000, -0.01), Green(2100, -50000)
            }, 4000);

            Near(500, timeline.MainBeatLength, "Reference tempo");
            Near(0.5, timeline.InheritedMultiplierAt(1000), "Last green overrides both reds at the same timestamp");
            Near(1, timeline.InheritedMultiplierAt(1400), "A red-only change resets the preceding SV");
            Near(800, timeline.PositionAt(1000), "Distance before simultaneous BPM and SV events");
            Near(1050, timeline.PositionAt(1250), "A half-SV compensates for a doubled BPM");
            Near(1080, timeline.PositionAt(1400), "The very slow interval contributes only its own duration times SV");
            Near(1580, timeline.PositionAt(1900), "NaN tick flags must not stop the scroll");
            Near(10, timeline.InheritedMultiplierAt(2000), "Maximum legacy effect speed");
            Near(0.01, timeline.InheritedMultiplierAt(2100), "Minimum legacy effect speed");
            Near(1, timeline.PositionAt(2200) - timeline.PositionAt(2100), "No freeze or reversal at minimum SV");
        }

        private static void CheckDominantTempo()
        {
            var timeline = new ManiaScrollTimeline(new[]
            {
                Red(400, 500), Red(2200, 250), Red(5000, 500),
                Red(7200, 250), Red(8000, 125)
            }, 7200);
            Near(500, timeline.MainBeatLength, "Repeated tempos contribute together, not as a weighted mean");

            var intro = new ManiaScrollTimeline(new[] { Green(-100, -200), Red(200, 400) }, 1000);
            Near(60, intro.PositionAt(200) - intro.PositionAt(-100), "Before the first red, an explicit green uses the decoder's default beat length");
            Near(200, intro.PositionAt(400) - intro.PositionAt(200), "The first red resets the intro effect");
        }

        private static void CheckParsedProjectionAndPreference()
        {
            string path = Path.Combine(Path.GetTempPath(), $"Nullscent-scroll-{Guid.NewGuid():N}.osu");
            var settings = Core.SettingsService.Instance;
            bool originalScale = settings.ScaleScrollSpeedWithBPM;
            try
            {
                File.WriteAllText(path, """
                    osu file format v14
                    [General]
                    Mode:3
                    [Difficulty]
                    CircleSize:4
                    [TimingPoints]
                    0,400,4,2,1,50,1,0
                    1000,-200,4,2,1,50,0,0
                    1000,200,4,2,1,50,1,0
                    2400,400,4,2,1,50,1,0
                    [HitObjects]
                    64,192,900,128,0,2600:0:0:0:0:
                    192,192,1200,1,0
                    """);
                var map = BeatmapParser.Parse(path);
                var metadata = BeatmapParser.ParseMetadataOnly(path);
                Near(300, map.MostCommonBPM, "Dominant BPM includes the last LN tail");
                Near(map.MostCommonBPM, metadata.MostCommonBPM, "Song select and gameplay reference the same tempo");
                Near(0.5, map.HitObjects[1].ScrollVelocity, "Parsed note metadata sees the green line");
                settings.ScaleScrollSpeedWithBPM = false;
                Near(250, map.GetScrollDistance(800, 1300), "Fixed base speed retains BPM and its compensating SV");
                settings.ScaleScrollSpeedWithBPM = true;
                Near(625, map.GetScrollDistance(800, 1300), "BPM scaling changes only the map-wide baseline");
                settings.ScaleScrollSpeedWithBPM = false;
                Near(250, map.GetScrollDistance(800, 1300), "Changing the preference does not leave stale positions");

                var head = new LongNote(900, 2600, 0);
                var drawable = new ProjectionProbe(head) { Beatmap = map };
                var windows = new ScoreV2HitWindows(5);
                foreach (bool down in new[] { true, false })
                {
                    int receptor = down ? 600 : 120;
                    int previous = drawable.Project(2600, 999, receptor, down);
                    int atChange = drawable.Project(2600, 1000, receptor, down);
                    Near(0, Math.Max(0, Math.Abs(previous - atChange) - 1), "No visual jump at a compensated change");
                    Near(receptor, drawable.Project(2600, 2600, receptor, down), "LN tail reaches the receptor at chart time");
                    if (ManiaPlayfield.IsBeyondVisualLookahead(2600, 1000, 1000, map, down, receptor, 0, 720, 720))
                        throw new InvalidOperationException("The approaching LN tail must not be culled.");
                }
                if (!head.TryJudgeHead(900, windows))
                    throw new InvalidOperationException("Head judgement must still use chart time.");
                head.TryJudgeTail(2600, windows);
                if (head.TailResult != HitResult.Perfect)
                    throw new InvalidOperationException("Tail judgement must still use chart time.");
            }
            finally
            {
                settings.ScaleScrollSpeedWithBPM = originalScale;
                File.Delete(path);
            }
        }

        private static void CheckPlaybackRateScrollConsistency()
        {
            var note = new LongNote(3000, 3600, 0);
            var probe = new ProjectionProbe(note);
            const double scrollSpeed = 28;
            const double realTimeBeforeHit = 400;

            foreach (bool down in new[] { true, false })
            {
                int receptor = down ? 600 : 120;
                int nmY = probe.ProjectAtRate(3000, 3000 - realTimeBeforeHit * 1.0, scrollSpeed, receptor, down, 1.0);
                int dtY = probe.ProjectAtRate(3000, 3000 - realTimeBeforeHit * 1.5, scrollSpeed, receptor, down, 1.5);
                int htY = probe.ProjectAtRate(3000, 3000 - realTimeBeforeHit * 0.75, scrollSpeed, receptor, down, 0.75);
                Near(nmY, dtY, $"DT visual scroll position matches NM ({(down ? "down" : "up")})");
                Near(nmY, htY, $"HT visual scroll position matches NM ({(down ? "down" : "up")})");
            }
        }

        private static void CheckOsuManiaScrollSpeedEquivalence()
        {
            // Fórmula exacta de osu!lazer (DrawableManiaRuleset.ComputeScrollTime = 11485 / scrollSpeed)
            Near(11485.0 / 28.0, DrawableManiaHitObject.CalculateScrollTime(28, 1.0), "ScrollSpeed 28 matches osu!mania TimeRange (410.18ms)");
            Near(11485.0 / 20.0, DrawableManiaHitObject.CalculateScrollTime(20, 1.0), "ScrollSpeed 20 matches osu!mania TimeRange (574.25ms)");
            Near(11485.0 / 40.0, DrawableManiaHitObject.CalculateScrollTime(40, 1.0), "ScrollSpeed 40 matches osu!mania TimeRange (287.125ms)");

            // Velocidad física constante en píxeles/ms ante cambios de HitPosition (como updateTimeRange de osu!lazer)
            var note = new LongNote(3000, 3500, 0);
            var probe = new ProjectionProbe(note);
            const double speed = 28.0;
            const double dtMs = 200.0;
            int yDefaultHitPos = probe.ProjectAtRate(3000, 3000 - dtMs, speed, 603, true, 1.0); // 402/480 * 720 = 603
            int yHighHitPos = probe.ProjectAtRate(3000, 3000 - dtMs, speed, 540, true, 1.0);    // 360/480 * 720 = 540
            int distDefault = 603 - yDefaultHitPos;
            int distHigh = 540 - yHighHitPos;
            if (Math.Abs(distDefault - distHigh) > 1)
                throw new InvalidOperationException($"Scroll physical speed must be invariant to HitPosition: default={distDefault}px vs high={distHigh}px");
        }

        private static TimingPoint Red(double time, double length) => new() { Offset = time, BeatLength = length, Uninherited = true };
        private static TimingPoint Green(double time, double length) => new() { Offset = time, BeatLength = length };

        private static void Near(double expected, double actual, string context)
        {
            if (!double.IsFinite(actual) || Math.Abs(expected - actual) > 1e-9)
                throw new InvalidOperationException($"{context}: expected {expected:R}, got {actual:R}");
        }

        private sealed class ProjectionProbe : DrawableLongNote
        {
            public ProjectionProbe(LongNote note) : base(note) { }

            public int Project(double noteTime, double now, int receptor, bool down)
            {
                PlaybackRate = 1.0;
                Update(now, 25, 0.8f, down, 720, receptor);
                return CalculateYPosition(noteTime, now, 25, receptor, down, 720);
            }

            public int ProjectAtRate(double noteTime, double now, double scrollSpeed, int receptor, bool down, double rate)
            {
                PlaybackRate = rate;
                Update(now, scrollSpeed, 0.8f, down, 720, receptor);
                return CalculateYPosition(noteTime, now, scrollSpeed, receptor, down, 720);
            }
        }
    }
}
#endif
