#nullable enable

using System;
using System.Collections.Generic;
using Nullscent.Config;
using Nullscent.Core.PlayerData;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.Rulesets.Mania.UI;

namespace Nullscent.Core.Analytics
{
    /// <summary>
    /// Filtros combinables para el motor de analítica del jugador (Fase 5).
    /// </summary>
    public sealed class AnalyticsFilter
    {
        public int? KeyCount { get; set; }
        public ManiaGameplayRuleset? Ruleset { get; set; }
        public PlaySessionKind? SessionKind { get; set; }
        public PracticeAttemptOutcome? Outcome { get; set; }
        public string? BeatmapKey { get; set; }
        public DateTimeOffset? DateFromUtc { get; set; }
        public DateTimeOffset? DateToUtc { get; set; }
        public double? MinRate { get; set; }
        public double? MaxRate { get; set; }
        public string? SearchQuery { get; set; }
        public bool ExcludeNonPlayer { get; set; } = true;

        public AnalyticsFilter Clone() => new()
        {
            KeyCount = KeyCount,
            Ruleset = Ruleset,
            SessionKind = SessionKind,
            Outcome = Outcome,
            BeatmapKey = BeatmapKey,
            DateFromUtc = DateFromUtc,
            DateToUtc = DateToUtc,
            MinRate = MinRate,
            MaxRate = MaxRate,
            SearchQuery = SearchQuery,
            ExcludeNonPlayer = ExcludeNonPlayer
        };

        public string BuildCacheKey() =>
            $"{KeyCount}|{Ruleset}|{SessionKind}|{Outcome}|{BeatmapKey}|{DateFromUtc?.ToUnixTimeSeconds()}|{DateToUtc?.ToUnixTimeSeconds()}|{MinRate:F2}|{MaxRate:F2}|{SearchQuery}|{ExcludeNonPlayer}";
    }

    public readonly record struct TrendPoint(
        DateTimeOffset TimestampUtc,
        double Accuracy,
        double? UnstableRate,
        double? MeanOffsetMs,
        int MissCount,
        double Rate,
        Guid AttemptId);

    public sealed class PlayerDashboardSummary
    {
        public int TotalAttempts { get; init; }
        public int CompletedAttempts { get; init; }
        public int FailedAttempts { get; init; }
        public int AbandonedAttempts { get; init; }
        public int UniqueBeatmaps { get; init; }
        public double TotalEffectivePracticeMs { get; init; }
        public double WeightedMeanAccuracy { get; init; }
        public double MeanAccuracyPerAttempt { get; init; }
        public double BestAccuracy { get; init; }
        public double? CombinedUnstableRate { get; init; }
        public double? CombinedMeanOffsetMs { get; init; }
        public long TotalJudgements { get; init; }
        public long TotalPerfect { get; init; }
        public long TotalGreat { get; init; }
        public long TotalGood { get; init; }
        public long TotalOk { get; init; }
        public long TotalMeh { get; init; }
        public long TotalMiss { get; init; }
        public double? MaPaRatio { get; init; }
        public long TotalEarly { get; init; }
        public long TotalLate { get; init; }
        public int PeakKps { get; init; }
        public List<TrendPoint> RecentTrend { get; init; } = new();
    }

    public sealed class BeatmapAnalyticsSummary
    {
        public string BeatmapKey { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Artist { get; init; } = string.Empty;
        public string DifficultyName { get; init; } = string.Empty;
        public int KeyCount { get; init; }
        public int AttemptCount { get; init; }
        public int CompletedCount { get; init; }
        public int FailedCount { get; init; }
        public double TotalEffectivePracticeMs { get; init; }
        public double BestAccuracy { get; init; }
        public double MeanAccuracy { get; init; }
        public int BestScore { get; init; }
        public double? BestUnstableRate { get; init; }
        public double? CombinedUnstableRate { get; init; }
        public DateTimeOffset LastPlayedUtc { get; init; }
    }

    public sealed class SessionAnalyticsSummary
    {
        public Guid SessionId { get; init; }
        public DateTimeOffset StartUtc { get; init; }
        public DateTimeOffset EndUtc { get; init; }
        public int AttemptCount { get; init; }
        public int CompletedCount { get; init; }
        public double TotalEffectivePracticeMs { get; init; }
        public double MeanAccuracy { get; init; }
        public double? CombinedUnstableRate { get; init; }
        public int TotalMisses { get; init; }
    }

    public sealed class ColumnAnalyticsSummary
    {
        public int Column { get; init; }
        public long HitCount { get; init; }
        public long MissCount { get; init; }
        public double MeanOffsetMs { get; init; }
        public double StdDevMs { get; init; }
        public double UnstableRate => StdDevMs * 10.0;
        public long TapCount { get; init; }
        public long LnHeadCount { get; init; }
        public long LnTailCount { get; init; }
        public double MissRate => (HitCount + MissCount) > 0 ? MissCount / (double)(HitCount + MissCount) : 0.0;
    }

    public sealed class NoteKindTimingEntry
    {
        public HitNoteKind Kind { get; init; }
        public int HitCount { get; init; }
        public int MissCount { get; init; }
        public double MeanOffsetMs { get; init; }
        public double StdDevMs { get; init; }
        public double UnstableRate => StdDevMs * 10.0;
        public int EarlyCount { get; init; }
        public int LateCount { get; init; }
    }

    public sealed class NoteKindTimingBreakdown
    {
        public NoteKindTimingEntry Tap { get; init; } = new() { Kind = HitNoteKind.Tap };
        public NoteKindTimingEntry LongNoteHead { get; init; } = new() { Kind = HitNoteKind.LongNoteHead };
        public NoteKindTimingEntry LongNoteTail { get; init; } = new() { Kind = HitNoteKind.LongNoteTail };
    }

    public sealed class TimingHistogram
    {
        public double RangeMs { get; init; }
        public double BinWidthMs { get; init; }
        public int[] Counts { get; init; } = Array.Empty<int>();
        public int MaxBinCount { get; init; }
        public int TotalSamples { get; init; }
        public int OutOfRangeEarly { get; init; }
        public int OutOfRangeLate { get; init; }
    }

    public sealed class ErrorHeatmapGrid
    {
        public int KeyCount { get; init; }
        public int BucketCount { get; init; }
        /// <summary>Intensidad normalizada [0..1] en [column, bucket] combinando error temporal y misses.</summary>
        public float[,] Intensity { get; init; } = new float[0, 0];
        public int[,] MissCounts { get; init; } = new int[0, 0];
        public double[,] MeanAbsErrorMs { get; init; } = new double[0, 0];
    }

    public sealed class ColumnComparisonDelta
    {
        public int Column { get; init; }
        public double DeltaMeanOffsetMs { get; init; }
        public double DeltaStdDevMs { get; init; }
        public int DeltaMissCount { get; init; }
    }

    public sealed class AttemptComparison
    {
        public Guid BaselineAttemptId { get; init; }
        public Guid CandidateAttemptId { get; init; }
        public double DeltaAccuracy { get; init; }
        public int DeltaScore { get; init; }
        public int DeltaMaxCombo { get; init; }
        public int DeltaMissCount { get; init; }
        public double? DeltaUnstableRate { get; init; }
        public double? DeltaMeanOffsetMs { get; init; }
        public List<ColumnComparisonDelta> ColumnDeltas { get; init; } = new();
    }

    /// <summary>
    /// Persistencia compacta y versionada de histograma + breakdown por tipo de nota para un intento.
    /// </summary>
    public sealed class CompactTimingSnapshot
    {
        public const int CurrentSchemaVersion = 1;
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public Guid AttemptId { get; set; }
        public string BeatmapIndexKey { get; set; } = string.Empty;
        public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
        public double RangeMs { get; set; } = 150.0;
        public double BinWidthMs { get; set; } = 5.0;
        public int[] HistogramBins { get; set; } = Array.Empty<int>();
        public int TotalSamples { get; set; }
        public int OutOfRangeEarly { get; set; }
        public int OutOfRangeLate { get; set; }
        public NoteKindTimingBreakdown? NoteKinds { get; set; }
        public int HeatmapKeyCount { get; set; }
        public int HeatmapBucketCount { get; set; }
        public float[] HeatmapIntensityFlat { get; set; } = Array.Empty<float>();

        public TimingHistogram ToHistogram()
        {
            int max = 0;
            for (int i = 0; i < HistogramBins.Length; i++)
                if (HistogramBins[i] > max) max = HistogramBins[i];
            return new TimingHistogram
            {
                RangeMs = RangeMs,
                BinWidthMs = BinWidthMs,
                Counts = HistogramBins,
                MaxBinCount = max,
                TotalSamples = TotalSamples,
                OutOfRangeEarly = OutOfRangeEarly,
                OutOfRangeLate = OutOfRangeLate
            };
        }

        public ErrorHeatmapGrid? ToHeatmap()
        {
            if (HeatmapKeyCount <= 0 || HeatmapBucketCount <= 0 ||
                HeatmapIntensityFlat.Length != HeatmapKeyCount * HeatmapBucketCount)
                return null;
            var intensity = new float[HeatmapKeyCount, HeatmapBucketCount];
            for (int c = 0; c < HeatmapKeyCount; c++)
                for (int b = 0; b < HeatmapBucketCount; b++)
                    intensity[c, b] = HeatmapIntensityFlat[c * HeatmapBucketCount + b];
            return new ErrorHeatmapGrid
            {
                KeyCount = HeatmapKeyCount,
                BucketCount = HeatmapBucketCount,
                Intensity = intensity,
                MissCounts = new int[HeatmapKeyCount, HeatmapBucketCount],
                MeanAbsErrorMs = new double[HeatmapKeyCount, HeatmapBucketCount]
            };
        }

        public static CompactTimingSnapshot FromSamples(
            Guid attemptId,
            string beatmapIndexKey,
            IReadOnlyList<HitErrorSample> samples,
            int keyCount,
            double rate,
            int heatmapBuckets = 24)
        {
            var hist = PlayerAnalyticsEngine.ComputeTimingHistogram(samples, rate);
            var heat = PlayerAnalyticsEngine.ComputeErrorHeatmap(samples, keyCount, rate, heatmapBuckets);
            var nk = PlayerAnalyticsEngine.ComputeNoteKindBreakdown(samples, rate);
            var flat = new float[heat.KeyCount * heat.BucketCount];
            for (int c = 0; c < heat.KeyCount; c++)
                for (int b = 0; b < heat.BucketCount; b++)
                    flat[c * heat.BucketCount + b] = heat.Intensity[c, b];

            return new CompactTimingSnapshot
            {
                SchemaVersion = CurrentSchemaVersion,
                AttemptId = attemptId,
                BeatmapIndexKey = beatmapIndexKey ?? string.Empty,
                TimestampUtc = DateTimeOffset.UtcNow,
                RangeMs = hist.RangeMs,
                BinWidthMs = hist.BinWidthMs,
                HistogramBins = hist.Counts,
                TotalSamples = hist.TotalSamples,
                OutOfRangeEarly = hist.OutOfRangeEarly,
                OutOfRangeLate = hist.OutOfRangeLate,
                NoteKinds = nk,
                HeatmapKeyCount = heat.KeyCount,
                HeatmapBucketCount = heat.BucketCount,
                HeatmapIntensityFlat = flat
            };
        }
    }

    /// <summary>
    /// Envoltorio versionado para exportación JSON limpia (sin rutas locales ni datos personales).
    /// </summary>
    public sealed class AnalyticsExportEnvelope
    {
        public const int CurrentSchemaVersion = 1;
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public DateTimeOffset ExportedAtUtc { get; set; } = DateTimeOffset.UtcNow;
        public string AppVersion { get; set; } = AppBuildInfo.Version;
        public PlayerDashboardSummary Dashboard { get; set; } = new();
        public List<BeatmapAnalyticsSummary> Beatmaps { get; set; } = new();
        public List<ColumnAnalyticsSummary> Columns { get; set; } = new();
    }

    // Contratos ligeros preparados para Fase 7 (Replay System 2.0) y Fase 10 (Advanced Practice System)
    public readonly record struct ReplayTimelineMarkerContract(double TimeMs, string Label, string Kind);
    public readonly record struct PracticeSegmentTargetContract(string SegmentId, double StartMs, double EndMs, double TargetAccuracy, int? MaxMisses);
}
