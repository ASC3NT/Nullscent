#nullable enable

using Nullscent.Core.Analytics;
using Nullscent.Core.Scores;
using System;
using System.Collections.Generic;

namespace Nullscent.UI.SongSelect
{
    /// <summary>
    /// Estado de interfaz desacoplado del panel izquierdo de Song Select (Fase 9N-B).
    /// Separa el estado visual, filtros, ordenamiento, virtualización de scroll y caché de consultas
    /// de la lógica de renderizado y de SongSelectScreen.
    /// </summary>
    internal sealed class SongSelectLeftPanelState
    {
        public ScoreOrigin? OriginFilter { get; set; }
        public ScoreSortField SortBy { get; set; } = ScoreSortField.Score;
        public bool SortDescending { get; set; } = true;
        public bool OnlyWithReplay { get; set; }

        public int ScoreScrollOffset { get; set; }
        public int FocusedScoreIndex { get; set; } = -1;

        public string CachedBeatmapHash { get; private set; } = string.Empty;
        public string CachedBeatmapPath { get; private set; } = string.Empty;
        public int CachedServiceVersion { get; private set; } = -1;
        public bool Dirty { get; private set; } = true;

        public List<UnifiedScoreEntry> Scores { get; private set; } = new();
        public IReadOnlyList<PracticeRecommendation> Recommendations { get; private set; } = Array.Empty<PracticeRecommendation>();

        public void Invalidate() => Dirty = true;

        public void CycleOriginFilter()
        {
            OriginFilter = OriginFilter switch
            {
                null => ScoreOrigin.Nullscent,
                ScoreOrigin.Nullscent => ScoreOrigin.OsuStable,
                ScoreOrigin.OsuStable => ScoreOrigin.OsuLazer,
                ScoreOrigin.OsuLazer => ScoreOrigin.ExternalReplay,
                _ => null
            };
            ScoreScrollOffset = 0;
            FocusedScoreIndex = -1;
            Dirty = true;
        }

        public void CycleSortField()
        {
            SortBy = SortBy switch
            {
                ScoreSortField.Score => ScoreSortField.Accuracy,
                ScoreSortField.Accuracy => ScoreSortField.Date,
                ScoreSortField.Date => ScoreSortField.UnstableRate,
                ScoreSortField.UnstableRate => ScoreSortField.MaxCombo,
                ScoreSortField.MaxCombo => ScoreSortField.Rate,
                _ => ScoreSortField.Score
            };
            ScoreScrollOffset = 0;
            Dirty = true;
        }

        public void ToggleOnlyWithReplay()
        {
            OnlyWithReplay = !OnlyWithReplay;
            ScoreScrollOffset = 0;
            Dirty = true;
        }

        public string OriginFilterLabel => OriginFilter switch
        {
            null => "Todos",
            ScoreOrigin.Nullscent => "Nullscent",
            ScoreOrigin.OsuStable => "osu!stable",
            ScoreOrigin.OsuLazer => "osu!lazer",
            ScoreOrigin.ExternalReplay => "Replays",
            _ => "Todos"
        };

        public string SortFieldLabel => SortBy switch
        {
            ScoreSortField.Score => "Puntuación",
            ScoreSortField.Accuracy => "Precisión",
            ScoreSortField.Date => "Fecha",
            ScoreSortField.MaxCombo => "Combo",
            ScoreSortField.UnstableRate => "UR",
            ScoreSortField.Rate => "Rate",
            _ => "Puntuación"
        };

        public void EnsureUpdated(
            BeatmapDifficulty? selectedDiff,
            double currentRate,
            bool recommendationsEnabled,
            PracticeRecommendationEngine recEngine,
            IReadOnlyList<BeatmapDifficulty>? libraryCandidates)
        {
            if (selectedDiff == null)
            {
                if (Scores.Count > 0 || Recommendations.Count > 0)
                {
                    Scores = new List<UnifiedScoreEntry>();
                    Recommendations = Array.Empty<PracticeRecommendation>();
                }
                CachedBeatmapHash = string.Empty;
                CachedBeatmapPath = string.Empty;
                Dirty = false;
                return;
            }

            int svcVer = UnifiedScoreLibraryService.Instance.DataVersion;
            bool sameMap = string.Equals(CachedBeatmapHash, selectedDiff.Hash, StringComparison.OrdinalIgnoreCase)
                && string.Equals(CachedBeatmapPath, selectedDiff.FilePath, StringComparison.OrdinalIgnoreCase);

            if (!Dirty && sameMap && CachedServiceVersion == svcVer)
                return;

            var filter = new UnifiedScoreFilter(
                Origin: OriginFilter,
                OnlyWithReplay: OnlyWithReplay ? true : null);

            Scores = UnifiedScoreLibraryService.Instance.QueryForBeatmap(
                selectedDiff.FilePath,
                selectedDiff.Hash,
                filter,
                SortBy,
                SortDescending);

            if (!sameMap)
            {
                ScoreScrollOffset = 0;
                FocusedScoreIndex = -1;
            }
            else if (ScoreScrollOffset >= Scores.Count)
            {
                ScoreScrollOffset = Math.Max(0, Scores.Count - 1);
            }

            // Recomendaciones locales deterministas (normalizadas por objetos y duración)
            var recCtx = new PracticeRecommendationContext(
                selectedDiff.Hash ?? selectedDiff.FilePath,
                selectedDiff.DifficultyName,
                selectedDiff.KeyCount,
                selectedDiff.StarRatings?.AtRate(currentRate),
                selectedDiff.LongNoteRatio,
                currentRate,
                Scores,
                LocalLibraryCandidates: libraryCandidates,
                ObjectCount: selectedDiff.ObjectCount,
                LengthMs: selectedDiff.Length);

            Recommendations = recEngine.Generate(recCtx, recommendationsEnabled);

            CachedBeatmapHash = selectedDiff.Hash ?? string.Empty;
            CachedBeatmapPath = selectedDiff.FilePath ?? string.Empty;
            CachedServiceVersion = svcVer;
            Dirty = false;
        }
    }
}
