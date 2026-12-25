#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using Nullscent.Rulesets.Mania.Judgements;

namespace Nullscent.Rulesets.Mania.Scoring
{
    public readonly record struct HitErrorSample(double TimeMs, double OffsetMs, HitResult Result);

    public readonly record struct HitTimingStats(
        int SampleCount,
        double MeanMs,
        double StdDevMs,
        double UnstableRate)
    {
        public bool HasData => SampleCount > 0;

        /// <summary>
        /// Computes real-time mean offset (negative = early, positive = late), standard deviation,
        /// and osu!-standard Unstable Rate (10 * stddev) excluding misses.
        /// </summary>
        public static HitTimingStats Compute(IReadOnlyList<HitErrorSample>? samples, double rate = 1.0)
        {
            if (samples == null || samples.Count == 0)
                return default;

            double safeRate = double.IsFinite(rate) && rate > 0.0 ? rate : 1.0;
            int count = 0;
            double sum = 0.0;
            for (int i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                if (s.Result == HitResult.Miss || !double.IsFinite(s.OffsetMs))
                    continue;
                sum += s.OffsetMs / safeRate;
                count++;
            }

            if (count == 0)
                return default;

            double mean = sum / count;
            double sumSq = 0.0;
            for (int i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                if (s.Result == HitResult.Miss || !double.IsFinite(s.OffsetMs))
                    continue;
                double diff = (s.OffsetMs / safeRate) - mean;
                sumSq += diff * diff;
            }

            double stdDev = Math.Sqrt(sumSq / count);
            return new HitTimingStats(count, mean, stdDev, stdDev * 10.0);
        }

        public static string FormatMaPaRatio(int perfectCount, int greatCount)
        {
            if (greatCount <= 0)
                return perfectCount > 0 ? $"{perfectCount}:0" : "—";
            return string.Format(CultureInfo.InvariantCulture, "{0:F2}:1", perfectCount / (double)greatCount);
        }
    }
}
