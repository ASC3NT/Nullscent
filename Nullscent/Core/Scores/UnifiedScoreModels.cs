#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Nullscent.Core.Scores
{
    public enum ScoreOrigin
    {
        Nullscent = 0,
        OsuStable = 1,
        OsuLazer = 2,
        ExternalReplay = 3
    }

    public enum ScoreSystemKind
    {
        Unknown = 0,
        ScoreV1 = 1,
        ScoreV2 = 2,
        LazerStandardised = 3,
        Classic = 4
    }

    public enum MetricProvenance
    {
        Unavailable = 0,
        Original = 1,
        Reconstructed = 2
    }

    public enum AttemptCompletionKind
    {
        Unknown = 0,
        Cleared = 1,
        Failed = 2,
        PracticeModified = 3
    }

    public enum ReplayResolutionStatus
    {
        NotFound = 0,
        FoundPendingValidation = 1,
        FoundCompatible = 2,
        FoundIncompatibleFormat = 3,
        Corrupt = 4,
        BeatmapUnavailable = 5,
        BeatmapIncompatible = 6
    }

    public enum ScoreSortField
    {
        Score = 0,
        Accuracy = 1,
        Date = 2,
        MaxCombo = 3,
        UnstableRate = 4,
        Rate = 5
    }

    public sealed record UnifiedScoreFilter(
        ScoreOrigin? Origin = null,
        ScoreSystemKind? ScoreSystem = null,
        string? ModContains = null,
        AttemptCompletionKind? Completion = null,
        bool? OnlyWithReplay = null,
        string? SearchText = null);

    /// <summary>
    /// Entrada unificada e inmutable de puntuación procedente de Nullscent, osu!stable, osu!lazer o replays .osr/.nsr.
    /// Preserva siempre los datos originales del cliente de origen y separa explícitamente los datos reconstruidos.
    /// </summary>
    public sealed class UnifiedScoreEntry
    {
        /// <summary>Identificador determinista para deduplicación sin fusionar jugadas distintas con mismos números.</summary>
        public string StableId { get; init; } = string.Empty;

        public string BeatmapHash { get; init; } = string.Empty;
        public string BeatmapFileName { get; init; } = string.Empty;

        public ScoreOrigin Origin { get; init; }
        public string ExternalId { get; init; } = string.Empty;
        public DateTime PlayedAtUtc { get; init; }

        /// <summary>Ruleset (siempre "osu!mania" para entradas aceptadas).</summary>
        public string Ruleset { get; init; } = "osu!mania";
        public ScoreSystemKind ScoreSystem { get; init; }

        /// <summary>Nombre de jugador opcional; nunca se incluye en diagnósticos ni exportaciones anónimas.</summary>
        public string PlayerName { get; init; } = string.Empty;

        // --- Datos originales (nunca sobrescritos por reconstrucción) ---
        public long OriginalScore { get; init; }
        public double OriginalAccuracy { get; init; }
        public string Grade { get; init; } = "D";
        public int MaxCombo { get; init; }
        public bool IsPerfectCombo { get; init; }

        public int CountPerfect { get; init; } // MAX / Geki / 300g
        public int CountGreat { get; init; }   // 300
        public int CountGood { get; init; }    // 200 / Katu
        public int CountOk { get; init; }      // 100
        public int CountMeh { get; init; }     // 50
        public int CountMiss { get; init; }    // Miss

        public string Mods { get; init; } = "None";
        public double EffectiveRate { get; init; } = 1.0;
        public bool IsAutoplay { get; init; }
        public AttemptCompletionKind Completion { get; init; } = AttemptCompletionKind.Cleared;

        // --- Disponibilidad de replay y compatibilidad con reconstrucción ---
        public bool HasReplay { get; set; }
        public string? ReplayPath { get; set; }
        public string ReplayHash { get; set; } = string.Empty;
        public bool CanReconstruct { get; set; }
        public ReplayResolutionStatus ReplayStatus { get; set; } = ReplayResolutionStatus.NotFound;
        public string? AnalysisLimitationNote { get; set; }

        // --- Métricas analíticas y procedencia explícita ---
        public double? UnstableRate { get; init; }
        public double? MeanOffsetMs { get; init; }
        public MetricProvenance TimingProvenance { get; init; } = MetricProvenance.Unavailable;

        // --- Datos reconstruidos separados (jamás sobrescriben OriginalScore/OriginalAccuracy) ---
        public long? ReconstructedScore { get; set; }
        public double? ReconstructedAccuracy { get; set; }
        public int? ReconstructedMaxCombo { get; set; }
        public int? ReconstructedCountPerfect { get; set; }
        public int? ReconstructedCountGreat { get; set; }
        public int? ReconstructedCountGood { get; set; }
        public int? ReconstructedCountOk { get; set; }
        public int? ReconstructedCountMeh { get; set; }
        public int? ReconstructedCountMiss { get; set; }
        public double? ReconstructedUnstableRate { get; set; }
        public double? ReconstructedMeanOffsetMs { get; set; }
        public double? ReconstructedMaPaRatio { get; set; }
        public int? ReconstructedEarlyCount { get; set; }
        public int? ReconstructedLateCount { get; set; }
        public int ReconstructionAlgorithmVersion { get; set; }
        public bool HasReconstruction => ReconstructedScore.HasValue || ReconstructedUnstableRate.HasValue;

        [JsonIgnore]
        public FidelityDiscrepancyFlags DiscrepancyFlags => EvaluateFidelityReport().Flags;

        [JsonIgnore]
        public ReconstructionFidelityKind FidelityKind => EvaluateFidelityReport().Kind;

        [JsonIgnore]
        public string FidelitySummary => EvaluateFidelityReport().Summary;

        [JsonIgnore]
        public bool HasFidelityDiscrepancy =>
            (DiscrepancyFlags & (FidelityDiscrepancyFlags.Miss | FidelityDiscrepancyFlags.Judgement |
                                 FidelityDiscrepancyFlags.Combo | FidelityDiscrepancyFlags.Scoring |
                                 FidelityDiscrepancyFlags.Accuracy | FidelityDiscrepancyFlags.UnsupportedMods)) != 0;

        public (ReconstructionFidelityKind Kind, string Summary) EvaluateFidelity()
        {
            var r = EvaluateFidelityReport();
            return (r.Kind, r.Summary);
        }

        /// <summary>
        /// Evaluación multidimensional honesta de fidelidad (Fase 9N, Sección Q).
        /// Permite que coexistan múltiples discrepancias (ej. Miss + Combo + Score) sin ocultar ninguna,
        /// y nunca clasifica una diferencia entera de combo como RoundingDiscrepancy.
        /// </summary>
        public ReconstructionFidelityReport EvaluateFidelityReport()
        {
            var profileRes = Nullscent.Rulesets.Mania.Compatibility.ManiaCompatibilityResolver.ResolveForExternal(
                sourceFormat: Origin == ScoreOrigin.OsuStable ? "osr" : null,
                isScoreV1Flag: ScoreSystem is ScoreSystemKind.ScoreV1 or ScoreSystemKind.Classic,
                modsText: Mods,
                isLazerOrigin: Origin == ScoreOrigin.OsuLazer);

            if (!HasReconstruction || !ReconstructedScore.HasValue || !ReconstructedAccuracy.HasValue)
                return new ReconstructionFidelityReport(ReconstructionFidelityKind.Indeterminate, FidelityDiscrepancyFlags.None, "Sin reconstrucción disponible.");

            var flags = FidelityDiscrepancyFlags.None;
            var details = new List<string>(5);

            if (profileRes.HasUnsupportedReplayMods)
            {
                flags |= FidelityDiscrepancyFlags.UnsupportedMods;
                details.Add(profileRes.CompatibilityWarning ?? "Mod no soportado en reconstrucción");
            }
            if (profileRes.Profile == Nullscent.Rulesets.Mania.Compatibility.ManiaCompatibilityProfile.OsuLazerClassic)
                flags |= FidelityDiscrepancyFlags.UnsupportedProfile;

            int origTotal = CountPerfect + CountGreat + CountGood + CountOk + CountMeh + CountMiss;
            bool hasOrigCounts = origTotal > 0;
            bool hasRecCounts = ReconstructedCountMiss.HasValue && ReconstructedCountPerfect.HasValue;

            if (hasOrigCounts && hasRecCounts)
            {
                int dMiss = ReconstructedCountMiss!.Value - CountMiss;
                if (dMiss != 0)
                {
                    flags |= FidelityDiscrepancyFlags.Miss | FidelityDiscrepancyFlags.Judgement;
                    details.Add($"Miss {CountMiss}→{ReconstructedCountMiss.Value} ({dMiss:+#;-#;0})");
                }
                int dMax = ReconstructedCountPerfect!.Value - CountPerfect;
                int d300 = (ReconstructedCountGreat ?? 0) - CountGreat;
                int d200 = (ReconstructedCountGood ?? 0) - CountGood;
                int d100 = (ReconstructedCountOk ?? 0) - CountOk;
                int d50 = (ReconstructedCountMeh ?? 0) - CountMeh;
                if (dMax != 0 || d300 != 0 || d200 != 0 || d100 != 0 || d50 != 0)
                {
                    flags |= FidelityDiscrepancyFlags.Judgement;
                    details.Add($"Juicios Δ(MAX {dMax:+#;-#;0}, 300 {d300:+#;-#;0}, 200 {d200:+#;-#;0}, 100 {d100:+#;-#;0}, 50 {d50:+#;-#;0})");
                }
            }

            if (OriginalScore <= 0 && MaxCombo <= 0 && !hasOrigCounts)
                return new ReconstructionFidelityReport(ReconstructionFidelityKind.Indeterminate, flags, "Fidelidad indeterminada (sin métricas originales).");

            if (MaxCombo > 0 && ReconstructedMaxCombo.HasValue)
            {
                int dCombo = ReconstructedMaxCombo.Value - MaxCombo;
                if (dCombo != 0)
                {
                    flags |= FidelityDiscrepancyFlags.Combo;
                    details.Add($"Combo {MaxCombo}x→{ReconstructedMaxCombo.Value}x ({dCombo:+#;-#;0})");
                }
            }

            double dAcc = ReconstructedAccuracy.Value - OriginalAccuracy;
            if (Math.Abs(dAcc) >= 0.01)
            {
                flags |= FidelityDiscrepancyFlags.Accuracy;
                details.Add($"Acc {dAcc:+0.00;-0.00;0.00}%");
            }

            if (OriginalScore > 0)
            {
                long dScore = ReconstructedScore.Value - OriginalScore;
                if (dScore != 0)
                {
                    double relPct = 100.0 * dScore / OriginalScore;
                    flags |= FidelityDiscrepancyFlags.Scoring;
                    details.Add($"Score {dScore:+#,0;-#,0;0} ({relPct:+0.000;-0.000;0.000}%)");
                }
            }

            if (flags == FidelityDiscrepancyFlags.None)
                return new ReconstructionFidelityReport(ReconstructionFidelityKind.AggregateMatch, flags, "Coincidencia agregada exacta (Score, Acc, Combo y 6 contadores).");

            ReconstructionFidelityKind primaryKind =
                (flags & (FidelityDiscrepancyFlags.Miss | FidelityDiscrepancyFlags.Judgement)) != 0 ? ReconstructionFidelityKind.JudgementDiscrepancy :
                (flags & FidelityDiscrepancyFlags.Combo) != 0 ? ReconstructionFidelityKind.ComboDiscrepancy :
                (flags & (FidelityDiscrepancyFlags.Scoring | FidelityDiscrepancyFlags.Accuracy)) != 0 ? ReconstructionFidelityKind.ScoringDiscrepancy :
                ReconstructionFidelityKind.RoundingDiscrepancy;

            return new ReconstructionFidelityReport(primaryKind, flags, string.Join(" · ", details));
        }

        [JsonIgnore]
        public double? EffectiveUnstableRate => UnstableRate ?? ReconstructedUnstableRate;

        [JsonIgnore]
        public double? EffectiveMeanOffsetMs => MeanOffsetMs ?? ReconstructedMeanOffsetMs;

        [JsonIgnore]
        public string OriginShortTag => Origin switch
        {
            ScoreOrigin.Nullscent => "NS",
            ScoreOrigin.OsuStable => "STABLE",
            ScoreOrigin.OsuLazer => "LAZER",
            ScoreOrigin.ExternalReplay => "OSR",
            _ => "EXT"
        };

        [JsonIgnore]
        public string ScoreSystemLabel => ScoreSystem switch
        {
            ScoreSystemKind.ScoreV1 => "ScoreV1",
            ScoreSystemKind.ScoreV2 => "ScoreV2",
            ScoreSystemKind.LazerStandardised => "Lazer",
            ScoreSystemKind.Classic => "Classic",
            _ => "Desconocido"
        };

        [JsonIgnore]
        public string ReplayStatusLabel => ReplayStatus switch
        {
            ReplayResolutionStatus.FoundCompatible => "Replay listo",
            ReplayResolutionStatus.FoundPendingValidation => "Replay pendiente de validar",
            ReplayResolutionStatus.FoundIncompatibleFormat => "Replay formato incompatible",
            ReplayResolutionStatus.Corrupt => "Replay corrupto",
            ReplayResolutionStatus.BeatmapUnavailable => "Beatmap no disponible",
            ReplayResolutionStatus.BeatmapIncompatible => "Beatmap incompatible",
            _ => "Sin replay (timing N/A)"
        };

        /// <summary>
        /// Ratio MA:PA calculado exclusivamente a partir de los conteos ORIGINALES (jamás mezclado con reconstrucción).
        /// </summary>
        public double? ComputeOriginalMaPaRatio()
        {
            if (CountPerfect <= 0 && CountGreat <= 0) return null;
            if (CountGreat <= 0) return CountPerfect;
            return (double)CountPerfect / CountGreat;
        }

        public double? ComputeMaPaRatio() => ComputeOriginalMaPaRatio();
    }

    public enum ReconstructionFidelityKind
    {
        Indeterminate = 0,
        AggregateMatch = 1,
        RoundingDiscrepancy = 2,
        JudgementDiscrepancy = 3,
        ComboDiscrepancy = 4,
        ScoringDiscrepancy = 5
    }

    [Flags]
    public enum FidelityDiscrepancyFlags
    {
        None = 0,
        Miss = 1 << 0,
        Judgement = 1 << 1,
        Combo = 1 << 2,
        Scoring = 1 << 3,
        Accuracy = 1 << 4,
        Grade = 1 << 5,
        UnsupportedMods = 1 << 6,
        UnsupportedProfile = 1 << 7
    }

    public readonly record struct ReconstructionFidelityReport(
        ReconstructionFidelityKind Kind,
        FidelityDiscrepancyFlags Flags,
        string Summary);

    public sealed class UnifiedScoreCacheDocument
    {
        public const int CurrentAlgorithmVersion = 6;
        public int SchemaVersion { get; set; } = 7;
        public int AlgorithmVersion { get; set; } = CurrentAlgorithmVersion;
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
        public string StableScoresDbPath { get; set; } = string.Empty;
        public long StableScoresDbLength { get; set; }
        public long StableScoresDbWriteTicks { get; set; }
        public List<UnifiedScoreEntry> ExternalScores { get; set; } = new();
    }

    public readonly record struct ScoreSyncStatus(
        bool IsSyncing,
        DateTime? LastSyncUtc,
        int NullscentCount,
        int StableCount,
        int LazerCount,
        int ExternalReplayCount,
        int MatchedReplayCount,
        string StatusMessage,
        string? LastError);

    public interface IScoreProvider
    {
        ScoreOrigin Origin { get; }
        string DisplayName { get; }
        IReadOnlyList<UnifiedScoreEntry> LoadScores(System.Threading.CancellationToken ct = default);
    }

    internal static class ScoreSafetyLimits
    {
        public const int MaxScoresDbSizeBytes = 256 * 1024 * 1024;   // 256 MiB
        public const int MaxBeatmapEntries = 2_000_000;
        public const int MaxScoresPerBeatmap = 100_000;
        public const int MaxOsuStringBytes = 64 * 1024;
        public const int MaxOsrFileBytes = 32 * 1024 * 1024;         // 32 MiB
        public const int MaxCompressedBlockBytes = 16 * 1024 * 1024; // 16 MiB
        public const int MaxDecompressedBytes = 32 * 1024 * 1024;    // Protección contra zip-bomb LZMA
    }
}
