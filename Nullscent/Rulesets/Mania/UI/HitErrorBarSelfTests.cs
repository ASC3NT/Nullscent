#nullable enable
#if DEBUG
using System;
using System.Text.Json;
using Nullscent.Config;
using Nullscent.Rulesets.Mania.Judgements;

namespace Nullscent.Rulesets.Mania.UI
{
    internal static class HitErrorBarSelfTests
    {
        public static void RunAll()
        {
            TestSettings();
            TestTimingAndAverage();
            TestExpirationAndRewind();
            TestRenderScaleAndEventTimestamp();
            Console.WriteLine("[HitErrorTests] 4 deterministic timing meter checks passed.");
        }

        private static void TestSettings()
        {
            var previous = JsonSerializer.Deserialize<GameSettings>("""{"ShowHitErrorBar":false,"ScrollSpeed":27}""")!;
            Require(previous.HitErrorBarStyle == HitErrorBarStyle.Lazer && !previous.ShowHitErrorBar && previous.ScrollSpeed == 27,
                "Old settings must retain visibility and preferences, defaulting only the new style.");

            previous.ShowHitErrorBar = true;
            previous.HitErrorBarStyle = HitErrorBarStyle.Legacy;
            var loaded = JsonSerializer.Deserialize<GameSettings>(JsonSerializer.Serialize(previous))!;
            Require(loaded.HitErrorBarStyle == HitErrorBarStyle.Legacy && loaded.ShowHitErrorBar,
                "Legacy must survive a settings round trip.");
            loaded.ResetToDefaults();
            Require(loaded.HitErrorBarStyle == HitErrorBarStyle.Lazer && loaded.ShowHitErrorBar,
                "Reset must restore the default meter.");
        }

        private static void TestTimingAndAverage()
        {
            var od5Windows = new ScoreV2HitWindows(5);
            var bar = new HitErrorBar(od5Windows);
            var harder = new HitErrorBar(new ScoreV2HitWindows(10));
            Require(bar.LegacyHalfWidth(1) > harder.LegacyHalfWidth(1), "Legacy width must shrink as OD increases.");
            double halfMeh = od5Windows.WindowFor(HitResult.Meh) / 2.0;
            Require(Math.Abs(bar.NormalizeOffset(-halfMeh) + 0.5f) < 0.001f
                && Math.Abs(bar.NormalizeOffset(halfMeh) - 0.5f) < 0.001f
                && bar.NormalizeOffset(500) == 1,
                "Signed offsets must share the scale of the active hit windows, clamped at the ends.");
            Require(HitErrorBar.LegacyColour(HitResult.Perfect) == HitErrorBar.LegacyColour(HitResult.Great)
                && HitErrorBar.LegacyColour(HitResult.Good) == HitErrorBar.LegacyColour(HitResult.Ok)
                && HitErrorBar.LegacyColour(HitResult.Meh) != HitErrorBar.LegacyColour(HitResult.Ok),
                "Legacy mania groups successful hits into three colour bands.");

            bar.Update(1000);
            bar.RecordHit(68, HitResult.Miss);
            bar.RecordHit(double.NaN, HitResult.Perfect);
            Require(bar.SampleCount == 0 && bar.LegacyVisibility == 0, "Misses and invalid offsets cannot wake or move the meter.");
            bar.RecordHit(-halfMeh, HitResult.Good);
            bar.RecordHit(-halfMeh, HitResult.Good);
            Require(bar.SampleCount == 2 && bar.ModernAverage == 0 && bar.LegacyAverage == 0,
                "Simultaneous hits each contribute without snapping the pointer.");
            bar.Update(1400);
            Require(bar.ModernAverage is < 0 and > -0.095f && bar.LegacyAverage is < 0 and > -0.18f,
                "Both pointers must interpolate toward the early side.");
            bar.Update(1800);
            Require(Math.Abs(bar.ModernAverage - -0.095f) < 0.0001f && Math.Abs(bar.LegacyAverage - -0.18f) < 0.0001f,
                "The two styles must retain their distinct 90/10 and 80/20 weighting.");
        }

        private static void TestExpirationAndRewind()
        {
            var bar = new HitErrorBar(new ScoreV2HitWindows(5));
            bar.Update(300);
            bar.RecordHit(75, HitResult.Good);
            bar.Update(10300);
            Require(bar.SampleCount == 0 && bar.LegacyAverage > 0, "Expired ticks must not erase the moving average.");
            bar.Update(10550);
            Require(bar.LegacyVisibility is > 0 and < 1, "The idle legacy strip must fade out.");
            bar.Update(10800);
            Require(bar.LegacyVisibility == 0, "The idle legacy strip must disappear.");
            bar.Update(250);
            Require(bar.SampleCount == 0 && bar.LegacyAverage == 0 && bar.ModernAverage == 0 && bar.LegacyVisibility == 0,
                "Going backward must not leave future samples or pointer state.");
        }

        private static void TestRenderScaleAndEventTimestamp()
        {
            var settings = new GameSettings { ScoreMeterScale = 3 };
            settings.Validate();
            Require(settings.ScoreMeterScale == 3 && HitErrorBar.LayoutScale(1024, 768, 3) == 3,
                "both styles accept a saved 3x scale");
            Require(HitErrorBar.LayoutScale(1920, 1080, 1) == HitErrorBar.LayoutScale(1440, 1080, 1),
                "equivalent render heights in widescreen and 4:3 have the same scale");
            var bar = new HitErrorBar(new ScoreV2HitWindows(5));
            bar.Update(1200);
            bar.RecordHit(-50, HitResult.Great, eventTime: 900);
            Require(bar.ModernAverage < 0, "raw input events use their actual time even on a late frame");
            bar.Update(10900);
            Require(bar.SampleCount == 0, "an old hit expires relative to event time, not the late frame");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
#endif
