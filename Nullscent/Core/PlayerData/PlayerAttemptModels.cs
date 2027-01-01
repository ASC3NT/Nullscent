#nullable enable

using System;
using System.Collections.Generic;
using Nullscent.Config;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.Rulesets.Mania.UI;

namespace Nullscent.Core.PlayerData
{
    public enum PlaySessionKind
    {
        NormalGameplay,
        SegmentPractice,
        ProgressiveRate,
        ModifiedPractice,
        Replay,
        Autoplay
    }

    /// <summary>
    /// Registro persistente versionado de un intento de práctica/gameplay (Fase 2).
    /// Independiente de scores.json (rankings top-50) y compartido por Analytics (Fase 5),
    /// Library System (Fase 6), Replay System 2.0 (Fase 7) y Advanced Practice (Fase 10).
    /// </summary>
    public sealed class PlayAttemptRecord
    {
        public const int CurrentSchemaVersion = 1;
        public const string OriginLive = "live";
        public const string OriginImportedLegacyScores = "imported_legacy_scores";

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public Guid AttemptId { get; set; } = Guid.NewGuid();
        public Guid SessionId { get; set; } = Guid.NewGuid();
        public int AttemptNumberInSession { get; set; } = 1;
        public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;

        // Identidad del beatmap
        public int BeatmapId { get; set; }
        public string BeatmapHash { get; set; } = string.Empty;
        public string BeatmapFileName { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string DifficultyName { get; set; } = string.Empty;
        public int KeyCount { get; set; } = 4;

        // Contexto de ejecución
        public ManiaGameplayRuleset Ruleset { get; set; } = ManiaGameplayRuleset.Stable;
        public PlaySessionKind SessionKind { get; set; } = PlaySessionKind.NormalGameplay;
        public PracticeAttemptOutcome Outcome { get; set; } = PracticeAttemptOutcome.Completed;
        public string Mods { get; set; } = "None";
        public double InitialRate { get; set; } = 1.0;
        public double FinalRate { get; set; } = 1.0;
        public string? SegmentId { get; set; }
        public string? ObjectiveId { get; set; }

        // Contadores de práctica (reutilizados desde PracticeSessionCounters)
        public double EffectivePracticeMs { get; set; }
        public double AccumulatedPauseMs { get; set; }
        public int VoluntaryPauseCount { get; set; }
        public int FocusLossPauseCount { get; set; }

        // Resultados y métricas
        public int Score { get; set; }
        public double Accuracy { get; set; }
        public int MaxCombo { get; set; }
        public string Grade { get; set; } = "D";
        public int ComboBreaks { get; set; }
        public int PeakKps { get; set; }

        public int PerfectCount { get; set; }
        public int GreatCount { get; set; }
        public int GoodCount { get; set; }
        public int OkCount { get; set; }
        public int MehCount { get; set; }
        public int MissCount { get; set; }

        public double? UnstableRate { get; set; }
        public double? MeanOffsetMs { get; set; }
        public double? MaPaRatio { get; set; }
        public int EarlyCount { get; set; }
        public int LateCount { get; set; }

        // Agregado compacto por columna (keyCount entradas en lugar de miles de muestras crudas)
        public List<ColumnTimingSummary>? ColumnSummaries { get; set; }

        // Referencias opcionales y trazabilidad de origen
        public string? ReplayFile { get; set; }
        public string? AnalysisRef { get; set; }
        public string DataOrigin { get; set; } = OriginLive;

        public int TotalJudgements => PerfectCount + GreatCount + GoodCount + OkCount + MehCount + MissCount;

        public string BeatmapIndexKey =>
            !string.IsNullOrWhiteSpace(BeatmapHash)
                ? BeatmapHash.Trim().ToLowerInvariant()
                : BeatmapFileName.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Agregado compacto por beatmap reutilizable en Song Select (Fase 6) y Analytics (Fase 5)
    /// sin escanear el historial completo por cada tarjeta visible.
    /// </summary>
    public sealed class BeatmapPracticeAggregate
    {
        public string BeatmapKey { get; init; } = string.Empty;
        public int AttemptCount { get; set; }
        public int CompletedCount { get; set; }
        public int FailedCount { get; set; }
        public double TotalEffectivePracticeMs { get; set; }
        public double BestAccuracy { get; set; }
        public int BestScore { get; set; }
        public double? BestUnstableRate { get; set; }
        public DateTimeOffset LastPlayedUtc { get; set; }
        public bool HasReplay { get; set; }
    }

    public readonly record struct PlayerHistoryReadReport(
        int TotalLinesRead,
        int ValidRecordsLoaded,
        int CorruptedLinesSkipped,
        int DuplicateIdsSkipped,
        int MigratedRecords,
        int FutureSchemaRecords = 0);

    internal static class PlayerAttemptPolicy
    {
        public const int MinJudgementsForAbortedAttempt = 3;
        public const double MinEffectiveMsForAbortedAttempt = 2000.0;
        public const int MinJudgementsForAbortedSegment = 1;
        public const double MinEffectiveMsForAbortedSegment = 1000.0;

        /// <summary>
        /// Regla determinista de admisión al historial del jugador:
        /// - Excluye siempre Replay y Autoplay.
        /// - Conserva siempre Completed y Failed.
        /// - Para SegmentPractice, admite cualquier intento con >=1 juicio o >=1 s para no perder segmentos cortos.
        /// - Para NormalGameplay/ModifiedPractice, evita reinicios/abandonos accidentales triviales (&lt;3 juicios y &lt;2 s).
        /// </summary>
        public static bool ShouldRecord(PlayAttemptRecord? record)
        {
            if (record == null || record.AttemptId == Guid.Empty)
                return false;

            if (record.SessionKind == PlaySessionKind.Replay || record.SessionKind == PlaySessionKind.Autoplay)
                return false;

            if (record.Outcome == PracticeAttemptOutcome.InProgress)
                return false;

            if (record.Outcome == PracticeAttemptOutcome.Completed || record.Outcome == PracticeAttemptOutcome.Failed)
                return true;

            if (record.SessionKind == PlaySessionKind.SegmentPractice)
            {
                return record.TotalJudgements >= MinJudgementsForAbortedSegment ||
                       record.EffectivePracticeMs >= MinEffectiveMsForAbortedSegment;
            }

            return record.TotalJudgements >= MinJudgementsForAbortedAttempt ||
                   record.EffectivePracticeMs >= MinEffectiveMsForAbortedAttempt;
        }

        public static bool IsEligibleForNormalRankings(PlaySessionKind kind) =>
            kind == PlaySessionKind.NormalGameplay;
    }
}
