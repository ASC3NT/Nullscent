#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using Nullscent.Rulesets.Mania.Judgements;

namespace Nullscent.Rulesets.Mania.Scoring
{
    public enum HitNoteKind : byte
    {
        Unknown = 0,
        Tap = 1,
        LongNoteHead = 2,
        LongNoteTail = 3
    }

    public readonly record struct HitErrorSample(
        double TimeMs,
        double OffsetMs,
        HitResult Result,
        int Column = -1,
        HitNoteKind NoteKind = HitNoteKind.Unknown);

    public sealed class ColumnTimingSummary
    {
        public int Column { get; set; }
        public int HitCount { get; set; }
        public int MissCount { get; set; }
        public double MeanOffsetMs { get; set; }
        public double StdDevMs { get; set; }
        public int TapCount { get; set; }
        public int LnHeadCount { get; set; }
        public int LnTailCount { get; set; }
    }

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

        /// <summary>
        /// Calcula agregados compactos por columna (media, desviación estándar, misses y desglose Tap/LN)
        /// evitando persistir miles de muestras crudas por intento.
        /// </summary>
        public static List<ColumnTimingSummary> ComputeColumnSummaries(
            IReadOnlyList<HitErrorSample>? samples, int keyCount, double rate = 1.0)
        {
            int cols = Math.Max(0, keyCount);
            var result = new List<ColumnTimingSummary>(cols);
            if (cols == 0 || samples == null || samples.Count == 0)
                return result;

            double safeRate = double.IsFinite(rate) && rate > 0.0 ? rate : 1.0;
            var sums = new double[cols];
            var counts = new int[cols];
            var misses = new int[cols];
            var taps = new int[cols];
            var heads = new int[cols];
            var tails = new int[cols];

            for (int i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                if ((uint)s.Column >= (uint)cols)
                    continue;

                if (s.NoteKind == HitNoteKind.Tap) taps[s.Column]++;
                else if (s.NoteKind == HitNoteKind.LongNoteHead) heads[s.Column]++;
                else if (s.NoteKind == HitNoteKind.LongNoteTail) tails[s.Column]++;

                if (s.Result == HitResult.Miss)
                {
                    misses[s.Column]++;
                    continue;
                }
                if (!double.IsFinite(s.OffsetMs))
                    continue;

                sums[s.Column] += s.OffsetMs / safeRate;
                counts[s.Column]++;
            }

            var means = new double[cols];
            var sqSums = new double[cols];
            for (int c = 0; c < cols; c++)
                means[c] = counts[c] > 0 ? sums[c] / counts[c] : 0.0;

            for (int i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                if ((uint)s.Column >= (uint)cols || s.Result == HitResult.Miss || !double.IsFinite(s.OffsetMs))
                    continue;
                double diff = (s.OffsetMs / safeRate) - means[s.Column];
                sqSums[s.Column] += diff * diff;
            }

            for (int c = 0; c < cols; c++)
            {
                result.Add(new ColumnTimingSummary
                {
                    Column = c,
                    HitCount = counts[c],
                    MissCount = misses[c],
                    MeanOffsetMs = Math.Round(means[c], 3),
                    StdDevMs = counts[c] > 1 ? Math.Round(Math.Sqrt(sqSums[c] / counts[c]), 3) : 0.0,
                    TapCount = taps[c],
                    LnHeadCount = heads[c],
                    LnTailCount = tails[c]
                });
            }

            return result;
        }
    }
}
