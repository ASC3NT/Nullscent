#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Nullscent.Core.PlayerData;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.Rulesets.Mania.UI;

namespace Nullscent.Core.Analytics
{
    /// <summary>
    /// Motor de analítica avanzada del jugador (Fase 5).
    /// Usa combinación exacta de momentos (algoritmo de Chan/Welford paralelo) para media y varianza combinadas,
    /// histogramas de timing, mapas de calor por columna y tramos temporales, análisis Tap/LN Head/LN Tail,
    /// comparación de intentos y exportación limpia CSV (RFC 4180) y JSON.
    /// </summary>
    public static class PlayerAnalyticsEngine
    {
        private struct ChanAccumulator
        {
            public long Count;
            public double Mean;
            public double M2;

            public void AddSample(double value)
            {
                Count++;
                double delta = value - Mean;
                Mean += delta / Count;
                double delta2 = value - Mean;
                M2 += delta * delta2;
            }

            /// <summary>
            /// Combina exactamente un subgrupo resumido (n, mean, stdDev) usando la fórmula paralela de Chan.
            /// </summary>
            public void MergeGroup(long groupCount, double groupMean, double groupStdDev)
            {
                if (groupCount <= 0 || !double.IsFinite(groupMean) || !double.IsFinite(groupStdDev))
                    return;

                double groupM2 = groupCount * groupStdDev * groupStdDev;
                if (Count == 0)
                {
                    Count = groupCount;
                    Mean = groupMean;
                    M2 = groupM2;
                    return;
                }

                long total = Count + groupCount;
                double delta = groupMean - Mean;
                Mean += delta * (groupCount / (double)total);
                M2 += groupM2 + delta * delta * (Count * (double)groupCount / total);
                Count = total;
            }

            public double StdDev => Count > 0 ? Math.Sqrt(Math.Max(0.0, M2 / Count)) : 0.0;
        }

        public static List<PlayAttemptRecord> FilterAttempts(
            IReadOnlyList<PlayAttemptRecord> records,
            AnalyticsFilter? filter)
        {
            if (records == null || records.Count == 0)
                return new List<PlayAttemptRecord>();

            if (filter == null)
                return new List<PlayAttemptRecord>(records);

            string? query = string.IsNullOrWhiteSpace(filter.SearchQuery) ? null : filter.SearchQuery.Trim();
            string? beatmapKey = string.IsNullOrWhiteSpace(filter.BeatmapKey) ? null : filter.BeatmapKey.Trim().ToLowerInvariant();
            var result = new List<PlayAttemptRecord>(Math.Min(records.Count, 256));

            for (int i = 0; i < records.Count; i++)
            {
                var r = records[i];
                if (filter.ExcludeNonPlayer &&
                    (r.SessionKind == PlaySessionKind.Replay || r.SessionKind == PlaySessionKind.Autoplay))
                    continue;
                if (filter.KeyCount.HasValue && r.KeyCount != filter.KeyCount.Value)
                    continue;
                if (filter.Ruleset.HasValue && r.Ruleset != filter.Ruleset.Value)
                    continue;
                if (filter.SessionKind.HasValue && r.SessionKind != filter.SessionKind.Value)
                    continue;
                if (filter.Outcome.HasValue && r.Outcome != filter.Outcome.Value)
                    continue;
                if (beatmapKey != null && !string.Equals(r.BeatmapIndexKey, beatmapKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (filter.DateFromUtc.HasValue && r.TimestampUtc < filter.DateFromUtc.Value)
                    continue;
                if (filter.DateToUtc.HasValue && r.TimestampUtc > filter.DateToUtc.Value)
                    continue;
                if (filter.MinRate.HasValue && r.FinalRate < filter.MinRate.Value - 0.001)
                    continue;
                if (filter.MaxRate.HasValue && r.FinalRate > filter.MaxRate.Value + 0.001)
                    continue;
                if (query != null &&
                    !r.Title.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !r.Artist.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !r.DifficultyName.Contains(query, StringComparison.OrdinalIgnoreCase))
                    continue;

                result.Add(r);
            }

            return result;
        }

        public static PlayerDashboardSummary ComputeDashboard(
            IReadOnlyList<PlayAttemptRecord> allRecords,
            AnalyticsFilter? filter = null,
            int maxTrendPoints = 60)
        {
            var filtered = FilterAttempts(allRecords, filter);
            if (filtered.Count == 0)
                return new PlayerDashboardSummary();

            var uniqueBeatmaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var timingAcc = new ChanAccumulator();

            int completed = 0, failed = 0, abandoned = 0, peakKps = 0;
            double totalPracticeMs = 0, accWeightedSum = 0, accSimpleSum = 0, bestAcc = 0;
            long accWeight = 0;
            long totalPerf = 0, totalGreat = 0, totalGood = 0, totalOk = 0, totalMeh = 0, totalMiss = 0;
            long totalEarly = 0, totalLate = 0;

            for (int i = 0; i < filtered.Count; i++)
            {
                var r = filtered[i];
                if (!string.IsNullOrEmpty(r.BeatmapIndexKey))
                    uniqueBeatmaps.Add(r.BeatmapIndexKey);

                if (r.Outcome == PracticeAttemptOutcome.Completed) completed++;
                else if (r.Outcome == PracticeAttemptOutcome.Failed) failed++;
                else abandoned++;

                totalPracticeMs += Math.Max(0.0, r.EffectivePracticeMs);
                if (r.Accuracy > bestAcc) bestAcc = r.Accuracy;
                if (r.PeakKps > peakKps) peakKps = r.PeakKps;

                long hits = Math.Max(0, r.TotalJudgements - r.MissCount);
                long w = Math.Max(1, r.TotalJudgements);
                accWeightedSum += r.Accuracy * w;
                accWeight += w;
                accSimpleSum += r.Accuracy;

                totalPerf += r.PerfectCount;
                totalGreat += r.GreatCount;
                totalGood += r.GoodCount;
                totalOk += r.OkCount;
                totalMeh += r.MehCount;
                totalMiss += r.MissCount;
                totalEarly += r.EarlyCount;
                totalLate += r.LateCount;

                if (hits > 0 && r.MeanOffsetMs.HasValue && r.UnstableRate.HasValue &&
                    double.IsFinite(r.MeanOffsetMs.Value) && double.IsFinite(r.UnstableRate.Value))
                {
                    timingAcc.MergeGroup(hits, r.MeanOffsetMs.Value, r.UnstableRate.Value / 10.0);
                }
            }

            // Tendencia cronológica (últimos maxTrendPoints intentos ordenados por fecha)
            var trend = filtered
                .OrderBy(r => r.TimestampUtc)
                .TakeLast(Math.Max(1, maxTrendPoints))
                .Select(r => new TrendPoint(r.TimestampUtc, r.Accuracy, r.UnstableRate, r.MeanOffsetMs, r.MissCount, r.FinalRate, r.AttemptId))
                .ToList();

            return new PlayerDashboardSummary
            {
                TotalAttempts = filtered.Count,
                CompletedAttempts = completed,
                FailedAttempts = failed,
                AbandonedAttempts = abandoned,
                UniqueBeatmaps = uniqueBeatmaps.Count,
                TotalEffectivePracticeMs = totalPracticeMs,
                WeightedMeanAccuracy = accWeight > 0 ? accWeightedSum / accWeight : 0.0,
                MeanAccuracyPerAttempt = filtered.Count > 0 ? accSimpleSum / filtered.Count : 0.0,
                BestAccuracy = bestAcc,
                CombinedUnstableRate = timingAcc.Count > 0 ? timingAcc.StdDev * 10.0 : null,
                CombinedMeanOffsetMs = timingAcc.Count > 0 ? timingAcc.Mean : null,
                TotalJudgements = totalPerf + totalGreat + totalGood + totalOk + totalMeh + totalMiss,
                TotalPerfect = totalPerf,
                TotalGreat = totalGreat,
                TotalGood = totalGood,
                TotalOk = totalOk,
                TotalMeh = totalMeh,
                TotalMiss = totalMiss,
                MaPaRatio = totalGreat > 0 ? totalPerf / (double)totalGreat : null,
                TotalEarly = totalEarly,
                TotalLate = totalLate,
                PeakKps = peakKps,
                RecentTrend = trend
            };
        }

        public static List<BeatmapAnalyticsSummary> ComputeBeatmapSummaries(
            IReadOnlyList<PlayAttemptRecord> allRecords,
            AnalyticsFilter? filter = null)
        {
            var filtered = FilterAttempts(allRecords, filter);
            var groups = new Dictionary<string, (PlayAttemptRecord Meta, int Attempts, int Completed, int Failed, double PracticeMs, double BestAcc, double AccSum, int BestScore, double? BestUr, ChanAccumulator Timing, DateTimeOffset Last)>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < filtered.Count; i++)
            {
                var r = filtered[i];
                string key = r.BeatmapIndexKey;
                if (string.IsNullOrEmpty(key)) continue;

                groups.TryGetValue(key, out var g);
                if (g.Attempts == 0) g.Meta = r;
                g.Attempts++;
                if (r.Outcome == PracticeAttemptOutcome.Completed) g.Completed++;
                else if (r.Outcome == PracticeAttemptOutcome.Failed) g.Failed++;
                g.PracticeMs += Math.Max(0.0, r.EffectivePracticeMs);
                if (r.Accuracy > g.BestAcc) g.BestAcc = r.Accuracy;
                g.AccSum += r.Accuracy;
                if (r.Score > g.BestScore) g.BestScore = r.Score;
                if (r.UnstableRate.HasValue && (!g.BestUr.HasValue || r.UnstableRate.Value < g.BestUr.Value))
                    g.BestUr = r.UnstableRate.Value;
                long hits = Math.Max(0, r.TotalJudgements - r.MissCount);
                if (hits > 0 && r.MeanOffsetMs.HasValue && r.UnstableRate.HasValue)
                    g.Timing.MergeGroup(hits, r.MeanOffsetMs.Value, r.UnstableRate.Value / 10.0);
                if (r.TimestampUtc > g.Last) g.Last = r.TimestampUtc;
                groups[key] = g;
            }

            return groups.Select(kv => new BeatmapAnalyticsSummary
            {
                BeatmapKey = kv.Key,
                Title = kv.Value.Meta.Title,
                Artist = kv.Value.Meta.Artist,
                DifficultyName = kv.Value.Meta.DifficultyName,
                KeyCount = kv.Value.Meta.KeyCount,
                AttemptCount = kv.Value.Attempts,
                CompletedCount = kv.Value.Completed,
                FailedCount = kv.Value.Failed,
                TotalEffectivePracticeMs = kv.Value.PracticeMs,
                BestAccuracy = kv.Value.BestAcc,
                MeanAccuracy = kv.Value.Attempts > 0 ? kv.Value.AccSum / kv.Value.Attempts : 0.0,
                BestScore = kv.Value.BestScore,
                BestUnstableRate = kv.Value.BestUr,
                CombinedUnstableRate = kv.Value.Timing.Count > 0 ? kv.Value.Timing.StdDev * 10.0 : null,
                LastPlayedUtc = kv.Value.Last
            }).OrderByDescending(b => b.LastPlayedUtc).ToList();
        }

        public static List<SessionAnalyticsSummary> ComputeSessionSummaries(
            IReadOnlyList<PlayAttemptRecord> allRecords,
            AnalyticsFilter? filter = null)
        {
            var filtered = FilterAttempts(allRecords, filter);
            var groups = new Dictionary<Guid, (DateTimeOffset Start, DateTimeOffset End, int Attempts, int Completed, double PracticeMs, double AccSum, int Misses, ChanAccumulator Timing)>();

            for (int i = 0; i < filtered.Count; i++)
            {
                var r = filtered[i];
                if (!groups.TryGetValue(r.SessionId, out var g))
                {
                    g.Start = r.TimestampUtc;
                    g.End = r.TimestampUtc;
                }
                if (r.TimestampUtc < g.Start) g.Start = r.TimestampUtc;
                if (r.TimestampUtc > g.End) g.End = r.TimestampUtc;
                g.Attempts++;
                if (r.Outcome == PracticeAttemptOutcome.Completed) g.Completed++;
                g.PracticeMs += Math.Max(0.0, r.EffectivePracticeMs);
                g.AccSum += r.Accuracy;
                g.Misses += r.MissCount;
                long hits = Math.Max(0, r.TotalJudgements - r.MissCount);
                if (hits > 0 && r.MeanOffsetMs.HasValue && r.UnstableRate.HasValue)
                    g.Timing.MergeGroup(hits, r.MeanOffsetMs.Value, r.UnstableRate.Value / 10.0);
                groups[r.SessionId] = g;
            }

            return groups.Select(kv => new SessionAnalyticsSummary
            {
                SessionId = kv.Key,
                StartUtc = kv.Value.Start,
                EndUtc = kv.Value.End,
                AttemptCount = kv.Value.Attempts,
                CompletedCount = kv.Value.Completed,
                TotalEffectivePracticeMs = kv.Value.PracticeMs,
                MeanAccuracy = kv.Value.Attempts > 0 ? kv.Value.AccSum / kv.Value.Attempts : 0.0,
                CombinedUnstableRate = kv.Value.Timing.Count > 0 ? kv.Value.Timing.StdDev * 10.0 : null,
                TotalMisses = kv.Value.Misses
            }).OrderByDescending(s => s.StartUtc).ToList();
        }

        public static List<ColumnAnalyticsSummary> ComputeColumnSummaries(
            IReadOnlyList<PlayAttemptRecord> allRecords,
            AnalyticsFilter? filter = null)
        {
            var filtered = FilterAttempts(allRecords, filter);
            var accs = new Dictionary<int, (ChanAccumulator Timing, long Misses, long Taps, long Heads, long Tails)>();

            for (int i = 0; i < filtered.Count; i++)
            {
                var cols = filtered[i].ColumnSummaries;
                if (cols == null) continue;
                for (int c = 0; c < cols.Count; c++)
                {
                    var cs = cols[c];
                    accs.TryGetValue(cs.Column, out var entry);
                    if (cs.HitCount > 0)
                        entry.Timing.MergeGroup(cs.HitCount, cs.MeanOffsetMs, cs.StdDevMs);
                    entry.Misses += cs.MissCount;
                    entry.Taps += cs.TapCount;
                    entry.Heads += cs.LnHeadCount;
                    entry.Tails += cs.LnTailCount;
                    accs[cs.Column] = entry;
                }
            }

            return accs.OrderBy(kv => kv.Key).Select(kv => new ColumnAnalyticsSummary
            {
                Column = kv.Key,
                HitCount = kv.Value.Timing.Count,
                MissCount = kv.Value.Misses,
                MeanOffsetMs = kv.Value.Timing.Count > 0 ? kv.Value.Timing.Mean : 0.0,
                StdDevMs = kv.Value.Timing.StdDev,
                TapCount = kv.Value.Taps,
                LnHeadCount = kv.Value.Heads,
                LnTailCount = kv.Value.Tails
            }).ToList();
        }

        public static List<ColumnAnalyticsSummary> ComputeColumnSummariesFromSamples(
            IReadOnlyList<HitErrorSample> samples, int keyCount, double rate = 1.0)
        {
            var result = new List<ColumnAnalyticsSummary>(Math.Max(1, keyCount));
            if (samples == null || samples.Count == 0 || keyCount <= 0)
                return result;

            double safeRate = double.IsFinite(rate) && rate > 0 ? rate : 1.0;
            var hits = new long[keyCount];
            var misses = new long[keyCount];
            var taps = new long[keyCount];
            var heads = new long[keyCount];
            var tails = new long[keyCount];
            var sum = new double[keyCount];
            var sumSq = new double[keyCount];

            for (int i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                if ((uint)s.Column >= (uint)keyCount) continue;
                int c = s.Column;
                if (s.NoteKind == HitNoteKind.Tap) taps[c]++;
                else if (s.NoteKind == HitNoteKind.LongNoteHead) heads[c]++;
                else if (s.NoteKind == HitNoteKind.LongNoteTail) tails[c]++;

                if (s.Result == Rulesets.Mania.Judgements.HitResult.Miss || !double.IsFinite(s.OffsetMs))
                {
                    misses[c]++;
                    continue;
                }

                double normOff = s.OffsetMs / safeRate;
                hits[c]++;
                sum[c] += normOff;
                sumSq[c] += normOff * normOff;
            }

            for (int c = 0; c < keyCount; c++)
            {
                double mean = hits[c] > 0 ? sum[c] / hits[c] : 0.0;
                double variance = hits[c] > 1 ? Math.Max(0.0, (sumSq[c] / hits[c]) - mean * mean) : 0.0;
                result.Add(new ColumnAnalyticsSummary
                {
                    Column = c,
                    HitCount = hits[c],
                    MissCount = misses[c],
                    MeanOffsetMs = mean,
                    StdDevMs = Math.Sqrt(variance),
                    TapCount = taps[c],
                    LnHeadCount = heads[c],
                    LnTailCount = tails[c]
                });
            }
            return result;
        }

        public static TimingHistogram ComputeTimingHistogram(
            IReadOnlyList<HitErrorSample>? samples,
            double rate = 1.0,
            double rangeMs = 150.0,
            double binWidthMs = 5.0)
        {
            double safeRate = double.IsFinite(rate) && rate > 0.0 ? rate : 1.0;
            double safeRange = Math.Max(10.0, rangeMs);
            double safeBin = Math.Max(1.0, binWidthMs);
            int binCount = Math.Max(2, (int)Math.Ceiling((safeRange * 2.0) / safeBin));
            var counts = new int[binCount];
            int total = 0, outEarly = 0, outLate = 0, maxBin = 0;

            if (samples != null)
            {
                for (int i = 0; i < samples.Count; i++)
                {
                    var s = samples[i];
                    if (s.Result == HitResult.Miss || !double.IsFinite(s.OffsetMs))
                        continue;
                    double normalized = s.OffsetMs / safeRate;
                    total++;
                    if (normalized < -safeRange) { outEarly++; continue; }
                    if (normalized > safeRange) { outLate++; continue; }
                    int idx = Math.Clamp((int)Math.Floor((normalized + safeRange) / safeBin), 0, binCount - 1);
                    counts[idx]++;
                    if (counts[idx] > maxBin) maxBin = counts[idx];
                }
            }

            return new TimingHistogram
            {
                RangeMs = safeRange,
                BinWidthMs = safeBin,
                Counts = counts,
                MaxBinCount = maxBin,
                TotalSamples = total,
                OutOfRangeEarly = outEarly,
                OutOfRangeLate = outLate
            };
        }

        public static ErrorHeatmapGrid ComputeErrorHeatmap(
            IReadOnlyList<HitErrorSample>? samples,
            int keyCount,
            double rate = 1.0,
            int timeBuckets = 12)
        {
            int cols = Math.Max(1, keyCount);
            int buckets = Math.Max(1, timeBuckets);
            var intensity = new float[cols, buckets];
            var misses = new int[cols, buckets];
            var meanAbs = new double[cols, buckets];

            if (samples == null || samples.Count == 0)
                return new ErrorHeatmapGrid { KeyCount = cols, BucketCount = buckets, Intensity = intensity, MissCounts = misses, MeanAbsErrorMs = meanAbs };

            double safeRate = double.IsFinite(rate) && rate > 0.0 ? rate : 1.0;
            double minT = double.MaxValue, maxT = double.MinValue;
            for (int i = 0; i < samples.Count; i++)
            {
                if (samples[i].TimeMs < minT) minT = samples[i].TimeMs;
                if (samples[i].TimeMs > maxT) maxT = samples[i].TimeMs;
            }
            double span = Math.Max(1.0, maxT - minT);

            var absSum = new double[cols, buckets];
            var hitCounts = new int[cols, buckets];

            for (int i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                if ((uint)s.Column >= (uint)cols) continue;
                int b = Math.Clamp((int)Math.Floor(((s.TimeMs - minT) / span) * buckets), 0, buckets - 1);
                if (s.Result == HitResult.Miss)
                    misses[s.Column, b]++;
                else if (double.IsFinite(s.OffsetMs))
                {
                    absSum[s.Column, b] += Math.Abs(s.OffsetMs / safeRate);
                    hitCounts[s.Column, b]++;
                }
            }

            for (int c = 0; c < cols; c++)
            {
                for (int b = 0; b < buckets; b++)
                {
                    double avgAbs = hitCounts[c, b] > 0 ? absSum[c, b] / hitCounts[c, b] : 0.0;
                    meanAbs[c, b] = avgAbs;
                    double missPenalty = misses[c, b] * 0.35;
                    double timingPenalty = Math.Min(1.0, avgAbs / 80.0) * 0.75;
                    intensity[c, b] = (float)Math.Clamp(timingPenalty + missPenalty, 0.0, 1.0);
                }
            }

            return new ErrorHeatmapGrid
            {
                KeyCount = cols,
                BucketCount = buckets,
                Intensity = intensity,
                MissCounts = misses,
                MeanAbsErrorMs = meanAbs
            };
        }

        public static NoteKindTimingBreakdown ComputeNoteKindBreakdown(
            IReadOnlyList<HitErrorSample>? samples,
            double rate = 1.0)
        {
            double safeRate = double.IsFinite(rate) && rate > 0.0 ? rate : 1.0;
            ChanAccumulator tapAcc = default, headAcc = default, tailAcc = default;
            int tapMiss = 0, headMiss = 0, tailMiss = 0;
            int tapEarly = 0, tapLate = 0, headEarly = 0, headLate = 0, tailEarly = 0, tailLate = 0;

            if (samples != null)
            {
                for (int i = 0; i < samples.Count; i++)
                {
                    var s = samples[i];
                    if (s.NoteKind == HitNoteKind.Tap)
                    {
                        if (s.Result == HitResult.Miss) tapMiss++;
                        else if (double.IsFinite(s.OffsetMs))
                        {
                            double norm = s.OffsetMs / safeRate;
                            tapAcc.AddSample(norm);
                            if (norm < -0.5) tapEarly++; else if (norm > 0.5) tapLate++;
                        }
                    }
                    else if (s.NoteKind == HitNoteKind.LongNoteHead)
                    {
                        if (s.Result == HitResult.Miss) headMiss++;
                        else if (double.IsFinite(s.OffsetMs))
                        {
                            double norm = s.OffsetMs / safeRate;
                            headAcc.AddSample(norm);
                            if (norm < -0.5) headEarly++; else if (norm > 0.5) headLate++;
                        }
                    }
                    else if (s.NoteKind == HitNoteKind.LongNoteTail)
                    {
                        if (s.Result == HitResult.Miss) tailMiss++;
                        else if (double.IsFinite(s.OffsetMs))
                        {
                            double norm = s.OffsetMs / safeRate;
                            tailAcc.AddSample(norm);
                            if (norm < -0.5) tailEarly++; else if (norm > 0.5) tailLate++;
                        }
                    }
                }
            }

            return new NoteKindTimingBreakdown
            {
                Tap = new NoteKindTimingEntry
                {
                    Kind = HitNoteKind.Tap, HitCount = (int)tapAcc.Count, MissCount = tapMiss,
                    MeanOffsetMs = tapAcc.Count > 0 ? tapAcc.Mean : 0.0, StdDevMs = tapAcc.StdDev,
                    EarlyCount = tapEarly, LateCount = tapLate
                },
                LongNoteHead = new NoteKindTimingEntry
                {
                    Kind = HitNoteKind.LongNoteHead, HitCount = (int)headAcc.Count, MissCount = headMiss,
                    MeanOffsetMs = headAcc.Count > 0 ? headAcc.Mean : 0.0, StdDevMs = headAcc.StdDev,
                    EarlyCount = headEarly, LateCount = headLate
                },
                LongNoteTail = new NoteKindTimingEntry
                {
                    Kind = HitNoteKind.LongNoteTail, HitCount = (int)tailAcc.Count, MissCount = tailMiss,
                    MeanOffsetMs = tailAcc.Count > 0 ? tailAcc.Mean : 0.0, StdDevMs = tailAcc.StdDev,
                    EarlyCount = tailEarly, LateCount = tailLate
                }
            };
        }

        public static AttemptComparison CompareAttempts(PlayAttemptRecord baseline, PlayAttemptRecord candidate)
        {
            var deltas = new List<ColumnComparisonDelta>();
            if (baseline.ColumnSummaries != null && candidate.ColumnSummaries != null)
            {
                var baseMap = baseline.ColumnSummaries.ToDictionary(c => c.Column);
                foreach (var c in candidate.ColumnSummaries.OrderBy(x => x.Column))
                {
                    if (baseMap.TryGetValue(c.Column, out var b))
                    {
                        deltas.Add(new ColumnComparisonDelta
                        {
                            Column = c.Column,
                            DeltaMeanOffsetMs = c.MeanOffsetMs - b.MeanOffsetMs,
                            DeltaStdDevMs = c.StdDevMs - b.StdDevMs,
                            DeltaMissCount = c.MissCount - b.MissCount
                        });
                    }
                }
            }

            return new AttemptComparison
            {
                BaselineAttemptId = baseline.AttemptId,
                CandidateAttemptId = candidate.AttemptId,
                DeltaAccuracy = candidate.Accuracy - baseline.Accuracy,
                DeltaScore = candidate.Score - baseline.Score,
                DeltaMaxCombo = candidate.MaxCombo - baseline.MaxCombo,
                DeltaMissCount = candidate.MissCount - baseline.MissCount,
                DeltaUnstableRate = baseline.UnstableRate.HasValue && candidate.UnstableRate.HasValue
                    ? candidate.UnstableRate.Value - baseline.UnstableRate.Value : null,
                DeltaMeanOffsetMs = baseline.MeanOffsetMs.HasValue && candidate.MeanOffsetMs.HasValue
                    ? candidate.MeanOffsetMs.Value - baseline.MeanOffsetMs.Value : null,
                ColumnDeltas = deltas
            };
        }
    }

    /// <summary>
    /// Exportación limpia CSV (RFC 4180 con neutralización de fórmulas) y JSON versionado (sin rutas privadas).
    /// </summary>
    public static class AnalyticsExportService
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        public static string BuildAttemptsCsv(IReadOnlyList<PlayAttemptRecord> attempts)
        {
            var sb = new StringBuilder(Math.Max(256, attempts.Count * 96));
            sb.Append("AttemptId,TimestampUtc,Title,Artist,Difficulty,KeyCount,Ruleset,SessionKind,Outcome,Rate,Score,Accuracy,MaxCombo,Grade,Perfect,Great,Good,Ok,Meh,Miss,UnstableRate,MeanOffsetMs,EffectivePracticeMs\r\n");

            for (int i = 0; i < attempts.Count; i++)
            {
                var r = attempts[i];
                sb.Append(EscapeCsv(r.AttemptId.ToString())).Append(',')
                  .Append(EscapeCsv(r.TimestampUtc.ToString("O", CultureInfo.InvariantCulture))).Append(',')
                  .Append(EscapeCsv(r.Title)).Append(',')
                  .Append(EscapeCsv(r.Artist)).Append(',')
                  .Append(EscapeCsv(r.DifficultyName)).Append(',')
                  .Append(r.KeyCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(r.Ruleset).Append(',')
                  .Append(r.SessionKind).Append(',')
                  .Append(r.Outcome).Append(',')
                  .Append(r.FinalRate.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                  .Append(r.Score.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(r.Accuracy.ToString("F4", CultureInfo.InvariantCulture)).Append(',')
                  .Append(r.MaxCombo.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(EscapeCsv(r.Grade)).Append(',')
                  .Append(r.PerfectCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(r.GreatCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(r.GoodCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(r.OkCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(r.MehCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(r.MissCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(r.UnstableRate?.ToString("F2", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                  .Append(r.MeanOffsetMs?.ToString("F3", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                  .Append(r.EffectivePracticeMs.ToString("F1", CultureInfo.InvariantCulture)).Append("\r\n");
            }

            return sb.ToString();
        }

        public static void ExportCsvAtomic(string targetPath, IReadOnlyList<PlayAttemptRecord> attempts)
        {
            WriteAtomic(targetPath, BuildAttemptsCsv(attempts));
        }

        public static void ExportJsonAtomic(string targetPath, IReadOnlyList<PlayAttemptRecord> allRecords, AnalyticsFilter? filter = null)
        {
            var envelope = new AnalyticsExportEnvelope
            {
                ExportedAtUtc = DateTimeOffset.UtcNow,
                Dashboard = PlayerAnalyticsEngine.ComputeDashboard(allRecords, filter),
                Beatmaps = PlayerAnalyticsEngine.ComputeBeatmapSummaries(allRecords, filter),
                Columns = PlayerAnalyticsEngine.ComputeColumnSummaries(allRecords, filter)
            };
            WriteAtomic(targetPath, JsonSerializer.Serialize(envelope, JsonOptions));
        }

        internal static string EscapeCsv(string? value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            string s = value;
            // Protección contra CSV formula injection al abrir en hojas de cálculo
            if (s[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
                s = "'" + s;
            bool needsQuotes = s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0;
            if (!needsQuotes) return s;
            return "\"" + s.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }

        private static void WriteAtomic(string path, string content)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string temp = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }

    /// <summary>
    /// Servicio asíncrono con caché e invalidación incremental para consultas de analítica sin bloquear la UI.
    /// </summary>
    public sealed class AnalyticsQueryService
    {
        private readonly IPlayerHistoryStore _store;
        private readonly string? _historyFilePath;
        private readonly object _cacheGate = new();
        private List<PlayAttemptRecord>? _cachedRecords;
        private long _cachedFileLength = -1;
        private DateTime _cachedFileWriteUtc = DateTime.MinValue;
        private long _generation;
        private readonly Dictionary<string, PlayerDashboardSummary> _dashboardCache = new(StringComparer.Ordinal);

        public long CacheGeneration => Interlocked.Read(ref _generation);
        public int CacheHits { get; private set; }
        public int CacheMisses { get; private set; }

        public AnalyticsQueryService(IPlayerHistoryStore store, string? historyFilePath = null)
        {
            _store = store;
            _historyFilePath = historyFilePath;
            _store.AttemptPersisted += OnAttemptPersisted;
        }

        private void OnAttemptPersisted(PlayAttemptRecord _) => Invalidate();

        public void Invalidate()
        {
            lock (_cacheGate)
            {
                _cachedRecords = null;
                _dashboardCache.Clear();
                Interlocked.Increment(ref _generation);
            }
        }

        public Task<(PlayerDashboardSummary Dashboard, List<BeatmapAnalyticsSummary> Beatmaps, List<SessionAnalyticsSummary> Sessions, List<ColumnAnalyticsSummary> Columns, List<PlayAttemptRecord> Filtered)>
            QueryFullSnapshotAsync(AnalyticsFilter? filter, CancellationToken ct = default)
        {
            var filterCopy = filter?.Clone();
            return Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var records = GetOrReloadRecords();
                ct.ThrowIfCancellationRequested();

                string key = filterCopy?.BuildCacheKey() ?? "__all__";
                PlayerDashboardSummary dashboard;
                lock (_cacheGate)
                {
                    if (_dashboardCache.TryGetValue(key, out var cachedDash))
                    {
                        CacheHits++;
                        dashboard = cachedDash;
                    }
                    else
                    {
                        CacheMisses++;
                        dashboard = PlayerAnalyticsEngine.ComputeDashboard(records, filterCopy);
                        _dashboardCache[key] = dashboard;
                    }
                }

                ct.ThrowIfCancellationRequested();
                var filtered = PlayerAnalyticsEngine.FilterAttempts(records, filterCopy);
                var beatmaps = PlayerAnalyticsEngine.ComputeBeatmapSummaries(filtered, null);
                var sessions = PlayerAnalyticsEngine.ComputeSessionSummaries(filtered, null);
                var columns = PlayerAnalyticsEngine.ComputeColumnSummaries(filtered, null);
                return (dashboard, beatmaps, sessions, columns, filtered);
            }, ct);
        }

        private List<PlayAttemptRecord> GetOrReloadRecords()
        {
            // Garantizar que los intentos encolados en segundo plano ya estén escritos antes de leer el JSONL
            if (_store.PendingCount > 0)
                _store.Flush(500);

            lock (_cacheGate)
            {
                bool fileChanged = false;
                if (!string.IsNullOrEmpty(_historyFilePath) && File.Exists(_historyFilePath))
                {
                    var fi = new FileInfo(_historyFilePath);
                    if (fi.Length != _cachedFileLength || fi.LastWriteTimeUtc != _cachedFileWriteUtc)
                    {
                        fileChanged = true;
                        _cachedFileLength = fi.Length;
                        _cachedFileWriteUtc = fi.LastWriteTimeUtc;
                    }
                }

                if (_cachedRecords == null || fileChanged)
                {
                    _cachedRecords = _store.ReadAll(out _);
                    _dashboardCache.Clear();
                    Interlocked.Increment(ref _generation);
                }

                return _cachedRecords;
            }
        }
    }
}
