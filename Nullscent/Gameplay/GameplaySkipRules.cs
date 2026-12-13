#nullable enable

using Nullscent.Beatmap;
using System;
using System.Collections.Generic;

namespace Nullscent.Gameplay
{
    internal readonly record struct SkipWindow(double TargetTime, double WindowStart, double WindowEnd, bool IsBreak);

    /// <summary>
    /// Determines skippable intro and mid-map break windows in osu!mania gameplay.
    /// Follows osu!lazer's MasterGameplayClockContainer.MINIMUM_SKIP_TIME and BreakPeriod semantics.
    /// </summary>
    internal static class GameplaySkipRules
    {
        public const double MinimumRealTimeLeadMs = 2000.0;
        public const double MinimumSkippableRealTimeMs = 500.0;

        /// <summary>
        /// Returns an active skip window if the player can currently skip forward
        /// (either during a long intro before the first note, or during an authored [Events] break).
        /// </summary>
        public static SkipWindow? FindActiveSkip(
            double currentTime,
            double firstNoteTime,
            IReadOnlyList<BreakPeriod> breaks,
            IReadOnlyList<double> noteStartTimes,
            double scrollTimeMs,
            double playbackRate)
        {
            double rate = double.IsFinite(playbackRate) && playbackRate > 0 ? playbackRate : 1.0;
            double safeScroll = double.IsFinite(scrollTimeMs) && scrollTimeMs > 0 ? scrollTimeMs : 1000.0;
            // Guarantee at least 2 real seconds and full note scroll preempt before the next note arrives.
            double landingBuffer = Math.Max(MinimumRealTimeLeadMs * rate, safeScroll + 800.0 * rate);
            double minGain = MinimumSkippableRealTimeMs * rate;

            // 1. Intro skip (before first hit object)
            double introTarget = firstNoteTime - landingBuffer;
            if (currentTime < introTarget - minGain)
            {
                return new SkipWindow(
                    TargetTime: Math.Max(0.0, introTarget),
                    WindowStart: Math.Min(0.0, currentTime),
                    WindowEnd: introTarget,
                    IsBreak: false);
            }

            // 2. Authored mid-map break skip ([Events] BreakPeriod)
            for (int i = 0; i < breaks.Count; i++)
            {
                var br = breaks[i];
                if (!br.HasEffect) continue;
                if (currentTime < br.StartTime) break;
                if (currentTime >= br.EndTime) continue;

                double nextNoteTime = FindNextNoteTime(noteStartTimes, br.StartTime);
                if (double.IsPositiveInfinity(nextNoteTime))
                    return null; // Never skip past the end of the map

                double target = Math.Min(br.EndTime - 500.0 * rate, nextNoteTime - landingBuffer);
                if (target <= br.StartTime || currentTime >= target - minGain)
                    return null;

                return new SkipWindow(
                    TargetTime: target,
                    WindowStart: br.StartTime,
                    WindowEnd: target,
                    IsBreak: true);
            }

            return null;
        }

        private static double FindNextNoteTime(IReadOnlyList<double> sortedStarts, double afterTime)
        {
            int low = 0;
            int high = sortedStarts.Count;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (sortedStarts[mid] <= afterTime)
                    low = mid + 1;
                else
                    high = mid;
            }
            return low < sortedStarts.Count ? sortedStarts[low] : double.PositiveInfinity;
        }
    }

    /// <summary>
    /// Determines beatmap completion timing based on mapped hit objects (not trailing audio length),
    /// matching osu!lazer's ScoreProcessor.HasCompleted + RESULTS_DISPLAY_DELAY (1000 ms) plus a smooth fade-out.
    /// </summary>
    internal static class GameplayCompletionRules
    {
        public const double GraceDelayMs = 1000.0;
        public const double FadeOutDurationMs = 550.0;
        public const double TotalOutroMs = GraceDelayMs + FadeOutDurationMs;

        public static bool ShouldComplete(
            int totalJudgements,
            int totalHitObjects,
            double currentTime,
            double lastObjectEndTime,
            bool audioFinished)
        {
            if (totalHitObjects <= 0) return false;
            if (totalJudgements < totalHitObjects) return false;
            return currentTime >= lastObjectEndTime || audioFinished;
        }

        public static double ComputeOutroFade(double elapsedSinceCompletionMs)
        {
            if (elapsedSinceCompletionMs <= GraceDelayMs) return 0.0;
            double t = Math.Clamp((elapsedSinceCompletionMs - GraceDelayMs) / FadeOutDurationMs, 0.0, 1.0);
            return t * t * (3.0 - 2.0 * t); // smoothstep
        }
    }
}
