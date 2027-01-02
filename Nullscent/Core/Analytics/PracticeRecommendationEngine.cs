#nullable enable

using Nullscent.Core.PlayerData;
using Nullscent.Core.Scores;
using Nullscent.UI;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nullscent.Core.Analytics
{
    public enum RecommendationKind
    {
        IncreaseRateSlightly = 0,
        ReduceRate = 1,
        RepeatProblemSection = 2,
        PracticeSpecificColumn = 3,
        PracticeLnReleases = 4,
        WorkAccuracyBeforeDifficulty = 5,
        TrySimilarDifficulty = 6,
        TryLocalBeatmap = 7
    }

    public sealed record PracticeRecommendation(
        string Id,
        RecommendationKind Kind,
        string Title,
        string WhyGenerated,
        string DataUsed,
        string ExpectedBenefit,
        double? SuggestedRate = null,
        int? TargetColumnIndex = null,
        string? SuggestedBeatmapPath = null,
        string? SuggestedBeatmapLabel = null);

    public sealed record PracticeRecommendationContext(
        string BeatmapKey,
        string BeatmapName,
        int KeyCount,
        double? SelectedStarRating,
        double? LongNoteRatioPercent,
        double CurrentRate,
        IReadOnlyList<UnifiedScoreEntry> BeatmapScores,
        IReadOnlyList<PlayAttemptRecord>? RecentAttempts = null,
        IReadOnlyList<BeatmapDifficulty>? LocalLibraryCandidates = null,
        int ObjectCount = 0,
        int LengthMs = 0);

    /// <summary>
    /// Motor local y determinista de recomendaciones inteligentes de práctica (Fase 9N-H).
    /// - 100% local: sin IA remota, sin red, sin telemetría.
    /// - Nunca modifica configuraciones ni inicia partidas automáticamente.
    /// - Requiere muestra mínima suficiente; nunca recomienda subir dificultad por una sola jugada aislada.
    /// - Todas las recomendaciones son opcionales, descartables y desactivables.
    /// </summary>
    public sealed class PracticeRecommendationEngine
    {
        public const int MinAttemptsForProgression = 3;
        public const int MinAttemptsForAnyRecommendation = 2;

        private readonly HashSet<string> _dismissedIds = new(StringComparer.OrdinalIgnoreCase);

        public void Dismiss(string recommendationId)
        {
            if (!string.IsNullOrWhiteSpace(recommendationId))
                _dismissedIds.Add(recommendationId);
        }

        public void ClearDismissed() => _dismissedIds.Clear();

        public bool IsDismissed(string id) => _dismissedIds.Contains(id);

        public IReadOnlyList<PracticeRecommendation> Generate(PracticeRecommendationContext ctx, bool enabled = true)
        {
            if (!enabled || ctx == null)
                return Array.Empty<PracticeRecommendation>();

            // Combinar intentos reales no-auto con puntuaciones del beatmap
            var humanScores = (ctx.BeatmapScores ?? Array.Empty<UnifiedScoreEntry>())
                .Where(s => !s.IsAutoplay)
                .OrderByDescending(s => s.PlayedAtUtc)
                .ToList();

            var attempts = (ctx.RecentAttempts ?? Array.Empty<PlayAttemptRecord>())
                .Where(a => a.SessionKind is PlaySessionKind.NormalGameplay or PlaySessionKind.ModifiedPractice or PlaySessionKind.SegmentPractice or PlaySessionKind.ProgressiveRate)
                .OrderByDescending(a => a.TimestampUtc)
                .ToList();

            int sampleCount = Math.Max(humanScores.Count, attempts.Count);
            if (sampleCount < MinAttemptsForAnyRecommendation)
                return Array.Empty<PracticeRecommendation>();

            var recs = new List<PracticeRecommendation>(6);

            // Métricas recientes (ventana de hasta 5 jugadas)
            int window = Math.Min(5, humanScores.Count);
            double avgAcc = window > 0
                ? humanScores.Take(window).Average(s => s.OriginalAccuracy)
                : attempts.Take(Math.Min(5, attempts.Count)).Average(a => a.Accuracy);

            double avgMisses = window > 0
                ? humanScores.Take(window).Average(s => s.CountMiss)
                : attempts.Take(Math.Min(5, attempts.Count)).Average(a => a.MissCount);

            var urSamples = humanScores.Take(window)
                .Where(s => !s.HasFidelityDiscrepancy) // No basar conclusiones en reconstrucciones con divergencia de fidelidad (Sección M)
                .Select(s => s.EffectiveUnstableRate)
                .Where(u => u.HasValue && u.Value > 0)
                .Select(u => u!.Value)
                .ToList();
            if (urSamples.Count == 0 && attempts.Count > 0)
            {
                urSamples.AddRange(attempts.Take(5)
                    .Where(a => a.UnstableRate.HasValue && a.UnstableRate.Value > 0)
                    .Select(a => a.UnstableRate!.Value));
            }
            double? avgUr = urSamples.Count > 0 ? urSamples.Average() : null;

            double avgRate = window > 0
                ? humanScores.Take(window).Average(s => s.EffectiveRate)
                : Math.Max(0.5, ctx.CurrentRate);

            // Tendencia de mejora o deterioro (últimos 2 vs anteriores 2)
            double? accTrend = null;
            if (humanScores.Count >= 4)
            {
                double recent2 = (humanScores[0].OriginalAccuracy + humanScores[1].OriginalAccuracy) * 0.5;
                double prev2 = (humanScores[2].OriginalAccuracy + humanScores[3].OriginalAccuracy) * 0.5;
                accTrend = recent2 - prev2;
            }

            // Normalizar tasa de fallos por cantidad real de objetos y duración del mapa
            int inferredFromScores = window > 0
                ? (int)Math.Round(humanScores.Take(window).Average(s =>
                    s.CountPerfect + s.CountGreat + s.CountGood + s.CountOk + s.CountMeh + s.CountMiss))
                : 0;
            int effectiveObjects = ctx.ObjectCount > 0
                ? ctx.ObjectCount
                : (inferredFromScores >= 10 ? inferredFromScores : 500);
            double missRatePercent = (avgMisses / Math.Max(1, effectiveObjects)) * 100.0;
            double lengthMinutes = ctx.LengthMs > 0 ? ctx.LengthMs / 60000.0 : 2.0;
            bool isMarathon = ctx.LengthMs >= 300_000 || effectiveObjects >= 4000;

            // 1. Incrementar ligeramente el rate (SOLO si >= 3 intentos consistentes, jamás por 1 jugada aislada)
            if (sampleCount >= MinAttemptsForProgression && avgAcc >= 97.5 && missRatePercent <= 0.60 && (!avgUr.HasValue || avgUr.Value <= 135.0))
            {
                double nextRate = Math.Round(Math.Min(2.0, avgRate + 0.05), 2);
                if (nextRate > avgRate + 0.01)
                {
                    AddIfNotDismissed(recs, new PracticeRecommendation(
                        $"rate-up:{ctx.BeatmapKey}",
                        RecommendationKind.IncreaseRateSlightly,
                        $"Subir velocidad ligeramente a {nextRate:0.00}x",
                        $"Mantienes alta precisión ({avgAcc:F2}%) con tasa de fallos muy baja ({missRatePercent:F2}%, {avgMisses:F1}/{effectiveObjects} obj).",
                        $"{sampleCount} intentos recientes" + (avgUr.HasValue ? $", UR media {avgUr.Value:F0}" : ""),
                        "Aumenta la velocidad de lectura y resistencia manteniendo el control sin dar un salto brusco.",
                        SuggestedRate: nextRate));
                }
            }

            // 2. Reducir el rate SOLO cuando hay baja precisión real o alta tasa RELATIVA de misses (nunca por misses absolutos en maratones con 98-99%)
            if (avgAcc < 91.5 || (missRatePercent >= 3.0 && avgAcc < 95.0))
            {
                double slowerRate = Math.Round(Math.Max(0.65, avgRate - 0.10), 2);
                AddIfNotDismissed(recs, new PracticeRecommendation(
                    $"rate-down:{ctx.BeatmapKey}",
                    RecommendationKind.ReduceRate,
                    $"Practicar más lento a {slowerRate:0.00}x (o Velocidad Progresiva)",
                    $"La precisión reciente es {avgAcc:F2}% con {missRatePercent:F1}% de fallos ({avgMisses:F1}/{effectiveObjects} obj)" + (accTrend.HasValue && accTrend.Value < -1.0 ? " y tendencia a la baja." : "."),
                    $"{sampleCount} intentos recientes a ~{avgRate:0.00}x",
                    "Permite consolidar lectura y coordinación antes de volver a 1.00x con Velocidad Progresiva.",
                    SuggestedRate: slowerRate));
            }

            // 3. Trabajar precisión antes de subir dificultad (diferenciando observación preliminar vs tendencia)
            if (avgAcc >= 92.0 && avgAcc < 96.5 && avgUr.HasValue && avgUr.Value > 155.0)
            {
                string confidence = urSamples.Count == 1
                    ? "Observación preliminar (solo hay 1 partida con datos de timing)"
                    : urSamples.Count == 2
                        ? "Observación inicial (2 partidas con datos de timing)"
                        : $"Tendencia consistente ({urSamples.Count} partidas con datos de timing)";
                AddIfNotDismissed(recs, new PracticeRecommendation(
                    $"acc-focus:{ctx.BeatmapKey}",
                    RecommendationKind.WorkAccuracyBeforeDifficulty,
                    urSamples.Count == 1 ? "Observación preliminar: pulir precisión de timing" : "Consolidar precisión antes de subir dificultad",
                    $"Tus pulsaciones varían demasiado respecto al momento correcto de cada nota (UR {avgUr.Value:F0} con {avgAcc:F2}% de precisión).",
                    $"{confidence} · {sampleCount} jugadas totales en este mapa",
                    "Reducir la variación de tus golpes mejora el ratio MAX:300 y hace más sólida la lectura antes de subir estrellas."));
            }

            // 4. Práctica de liberaciones de LN si el mapa tiene alta proporción LN y precisión/tasa de fallos mejorables
            if (ctx.LongNoteRatioPercent.HasValue && ctx.LongNoteRatioPercent.Value >= 45.0 && (avgAcc < 96.5 || missRatePercent >= 1.0))
            {
                AddIfNotDismissed(recs, new PracticeRecommendation(
                    $"ln-practice:{ctx.BeatmapKey}",
                    RecommendationKind.PracticeLnReleases,
                    "Entrenar control y liberaciones de Long Notes (LN)",
                    $"Este mapa tiene {ctx.LongNoteRatioPercent.Value:0.#}% de LN y muestra margen de mejora ({avgAcc:F2}%, {missRatePercent:F2}% fallos).",
                    $"Composición del mapa ({ctx.LongNoteRatioPercent.Value:0.#}% LN) + {sampleCount} intentos",
                    "Practicar secciones LN en A/B Loop mejora la sincronización de suelta (LN Tail) sin fatigar las manos."));
            }

            // 5. Repetir sección problemática / resistencia (diferenciando maratones de mapas cortos)
            if (avgAcc >= 94.0 && missRatePercent >= 0.45 && missRatePercent < 3.0)
            {
                string title = isMarathon
                    ? "Aislar tramos exigentes de resistencia con A/B Loop (F8/F9)"
                    : "Aislar sección problemática con A/B Loop (F8/F9)";
                string why = isMarathon
                    ? $"Tu precisión global es sólida ({avgAcc:F2}% en {lengthMinutes:F0} min, {missRatePercent:F2}% fallos), ideal para pulir picos de resistencia sin repetir toda la maratón."
                    : $"Tu precisión general es sólida ({avgAcc:F2}%), con {missRatePercent:F2}% de fallos concentrados ({avgMisses:F1}/{effectiveObjects} obj).";
                AddIfNotDismissed(recs, new PracticeRecommendation(
                    $"ab-section:{ctx.BeatmapKey}",
                    RecommendationKind.RepeatProblemSection,
                    title,
                    why,
                    $"{sampleCount} intentos recientes ({effectiveObjects:N0} objetos)",
                    "Evita repetir todo el mapa y concentra el entrenamiento exactamente en el tramo que rompe el combo."));
            }

            // 6. Recomendar un beatmap local similar (multi-criterio: KeyCount, Estrellas, Duración, Tap/LN; muestra nombre completo)
            if (ctx.SelectedStarRating.HasValue && ctx.LocalLibraryCandidates != null && ctx.LocalLibraryCandidates.Count > 0)
            {
                double targetSr = avgAcc >= 96.5 && sampleCount >= MinAttemptsForProgression
                    ? ctx.SelectedStarRating.Value + 0.15
                    : ctx.SelectedStarRating.Value;

                double ScoreCandidate(BeatmapDifficulty d)
                {
                    double srDiff = Math.Abs(d.StarRatings!.Value.AtRate(1.0) - targetSr) * 3.0;
                    double lenDiff = ctx.LengthMs > 0 && d.Length > 0
                        ? Math.Min(2.0, Math.Abs(d.Length - ctx.LengthMs) / 180_000.0)
                        : 0.5;
                    double lnDiff = ctx.LongNoteRatioPercent.HasValue && d.LongNoteRatio.HasValue
                        ? Math.Abs(d.LongNoteRatio.Value - ctx.LongNoteRatioPercent.Value) / 25.0
                        : 0.4;
                    return srDiff + lenDiff + lnDiff;
                }

                bool currentHasSignificantLn = ctx.LongNoteRatioPercent.HasValue && ctx.LongNoteRatioPercent.Value >= 20.0;
                var candidate = ctx.LocalLibraryCandidates
                    .Where(d => d.KeyCount == ctx.KeyCount
                        && !string.Equals(d.Hash, ctx.BeatmapKey, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(d.DifficultyName, ctx.BeatmapName, StringComparison.OrdinalIgnoreCase)
                        && d.StarRatings.HasValue
                        && Math.Abs(d.StarRatings.Value.AtRate(1.0) - targetSr) <= 0.45
                        && (!currentHasSignificantLn || !d.LongNoteRatio.HasValue || d.LongNoteRatio.Value >= 10.0))
                    .OrderBy(ScoreCandidate)
                    .FirstOrDefault();

                if (candidate != null)
                {
                    double candSr = candidate.StarRatings!.Value.AtRate(1.0);
                    string mapName = System.IO.Path.GetFileNameWithoutExtension(candidate.FilePath);
                    if (string.IsNullOrWhiteSpace(mapName)) mapName = candidate.DifficultyName;
                    string lnInfo = candidate.LongNoteRatio.HasValue ? $", {candidate.LongNoteRatio.Value:0.#}% LN" : "";
                    string lenInfo = candidate.Length > 0 ? $", {candidate.Length / 60000}:{(candidate.Length / 1000) % 60:D2}" : "";
                    string label = $"{mapName} ({candSr:F2}★)";
                    AddIfNotDismissed(recs, new PracticeRecommendation(
                        $"similar-map:{candidate.Hash}",
                        RecommendationKind.TryLocalBeatmap,
                        $"Probar mapa similar: {mapName}",
                        $"Alternar con un mapa cercano en dificultad y estilo ({candSr:F2}★, BPM {candidate.BPM:F0}{lenInfo}{lnInfo}) evita memorizar siempre el mismo patrón.",
                        $"Biblioteca local ({ctx.KeyCount}K, {candSr:F2}★ frente a tu mapa actual de {ctx.SelectedStarRating.Value:F2}★)",
                        "Refuerza la lectura en patrones nuevos manteniendo un nivel de exigencia equivalente.",
                        SuggestedBeatmapPath: candidate.FilePath,
                        SuggestedBeatmapLabel: label));
                }
            }

            return recs;
        }

        private void AddIfNotDismissed(List<PracticeRecommendation> list, PracticeRecommendation rec)
        {
            if (!_dismissedIds.Contains(rec.Id))
                list.Add(rec);
        }
    }
}
