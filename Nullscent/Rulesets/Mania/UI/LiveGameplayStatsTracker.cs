#nullable enable

using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Config;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.UI;

namespace Nullscent.Rulesets.Mania.UI
{
    /// <summary>
    /// Acumulador estadístico incremental en tiempo real (Fase 1F).
    /// - Algoritmo de Welford O(1) para Mean, StdDev y Unstable Rate acumulados.
    /// - Ventana deslizante fija (sin asignaciones) para Mean y UR recientes.
    /// - NPS (densidad de notas del beatmap) claramente separado de KPS (pulsaciones del jugador).
    /// - Accuracy y rango máximos alcanzables calculados según ruleset (Classic vs Lazer).
    /// </summary>
    internal sealed class LiveGameplayStatsTracker
    {
        internal const int DefaultRecentWindow = 32;
        private const double ExactToleranceMs = 0.5;

        private readonly double[] _recentOffsets;
        private int _recentHead;
        private int _recentCount;

        // Acumuladores Welford O(1)
        private int _sampleCount;
        private double _meanMs;
        private double _m2;

        // NPS del beatmap (timestamps ordenados en ms de mapa; chords cuentan cada nota; LN cuenta 1 en StartTime)
        private readonly double[] _noteStartTimes;
        private int _npsStartIdx;
        private int _npsEndIdx;
        private double _peakNps;

        public int SampleCount => _sampleCount;
        public int EarlyCount { get; private set; }
        public int LateCount { get; private set; }
        public int ExactCount { get; private set; }
        public double AccumulatedMeanMs => _sampleCount > 0 ? _meanMs : 0.0;
        public double AccumulatedStdDevMs => _sampleCount > 1 ? Math.Sqrt(_m2 / _sampleCount) : 0.0;
        public double PeakNps => _peakNps;
        public double CurrentNps { get; private set; }

        public LiveGameplayStatsTracker(double[]? sortedNoteStartTimes = null, int recentWindow = DefaultRecentWindow)
        {
            _recentOffsets = new double[Math.Max(4, recentWindow)];
            _noteStartTimes = sortedNoteStartTimes ?? Array.Empty<double>();
        }

        public void RecordHitOffset(double offsetMs)
        {
            if (!double.IsFinite(offsetMs))
                return;

            // Welford incremental O(1)
            _sampleCount++;
            double delta = offsetMs - _meanMs;
            _meanMs += delta / _sampleCount;
            double delta2 = offsetMs - _meanMs;
            _m2 += delta * delta2;

            if (offsetMs < -ExactToleranceMs)
                EarlyCount++;
            else if (offsetMs > ExactToleranceMs)
                LateCount++;
            else
                ExactCount++;

            _recentOffsets[_recentHead] = offsetMs;
            _recentHead = (_recentHead + 1) % _recentOffsets.Length;
            if (_recentCount < _recentOffsets.Length)
                _recentCount++;
        }

        public double GetAccumulatedUnstableRate(double playbackRate)
        {
            double rate = Math.Clamp(playbackRate, 0.25, 4.0);
            return (AccumulatedStdDevMs * 10.0) / rate;
        }

        public (double RecentMeanMs, double RecentUr) ComputeRecentStats(double playbackRate)
        {
            if (_recentCount == 0)
                return (0.0, 0.0);

            double sum = 0.0;
            for (int i = 0; i < _recentCount; i++)
                sum += _recentOffsets[i];
            double mean = sum / _recentCount;

            if (_recentCount == 1)
                return (mean, 0.0);

            double sq = 0.0;
            for (int i = 0; i < _recentCount; i++)
            {
                double d = _recentOffsets[i] - mean;
                sq += d * d;
            }
            double stdDev = Math.Sqrt(sq / _recentCount);
            double rate = Math.Clamp(playbackRate, 0.25, 4.0);
            return (mean, (stdDev * 10.0) / rate);
        }

        /// <summary>
        /// Actualiza el NPS real del beatmap en la ventana de 1 segundo real ([nowMs - 1000*rate, nowMs])
        /// en tiempo O(1) amortizado usando dos punteros sobre los timestamps ordenados.
        /// </summary>
        public void UpdateBeatmapNps(double currentMapTimeMs, double playbackRate)
        {
            if (_noteStartTimes.Length == 0 || !double.IsFinite(currentMapTimeMs))
            {
                CurrentNps = 0.0;
                return;
            }

            double rate = Math.Clamp(playbackRate, 0.25, 4.0);
            double windowMapMs = 1000.0 * rate;
            double windowStart = currentMapTimeMs - windowMapMs;

            // Si hubo seek hacia atrás, reiniciar punteros
            if (_npsEndIdx > 0 && _noteStartTimes[_npsEndIdx - 1] > currentMapTimeMs)
            {
                _npsStartIdx = 0;
                _npsEndIdx = 0;
            }

            while (_npsEndIdx < _noteStartTimes.Length && _noteStartTimes[_npsEndIdx] <= currentMapTimeMs)
                _npsEndIdx++;
            while (_npsStartIdx < _npsEndIdx && _noteStartTimes[_npsStartIdx] < windowStart)
                _npsStartIdx++;

            CurrentNps = _npsEndIdx - _npsStartIdx;
            if (CurrentNps > _peakNps)
                _peakNps = CurrentNps;
        }

        /// <summary>
        /// Formatea el ratio MA:PA (Perfect:Great) con semántica explícita ante denominador cero.
        /// </summary>
        public static string FormatMaPaRatio(int perfectCount, int greatCount)
        {
            if (perfectCount <= 0 && greatCount <= 0)
                return "—";
            if (greatCount <= 0)
                return "∞:1";
            return $"{((double)perfectCount / greatCount).ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}:1";
        }

        /// <summary>
        /// Calcula la precisión máxima alcanzable (%) asumiendo Perfect en todas las notas restantes,
        /// respetando los pesos de Classic (ScoreV1: 300g=300, 300=300) vs Lazer (ScoreV2: 300g=305, 300=300).
        /// </summary>
        public static double ComputeMaxAchievableAccuracy(
            int perfect, int great, int good, int ok, int meh, int miss,
            int totalObjects, ManiaGameplayRuleset ruleset)
        {
            int judged = perfect + great + good + ok + meh + miss;
            int effectiveTotal = Math.Max(judged, totalObjects);
            if (effectiveTotal <= 0)
                return 100.0;

            int remaining = effectiveTotal - judged;
            double perfectWeight = ruleset == ManiaGameplayRuleset.Lazer ? 305.0 : 300.0;
            double achieved =
                (perfect + remaining) * perfectWeight +
                great * 300.0 +
                good * 200.0 +
                ok * 100.0 +
                meh * 50.0;

            return Math.Clamp((achieved / (effectiveTotal * perfectWeight)) * 100.0, 0.0, 100.0);
        }

        /// <summary>
        /// Replica exactamente las reglas de rango de ManiaScoreProcessor.CalculateRank():
        /// SS (X/XH) cuando no hay Good/Ok/Meh/Miss (todos Perfect o Great, tanto en Classic como en Lazer),
        /// S >= 95%, A >= 90%, B >= 80%, C >= 70%, D en caso contrario.
        /// </summary>
        public static string ComputeGradeFromAccuracy(
            double accuracyPercent, int goodCount, int okCount, int mehCount, int missCount, int totalJudgements = 1)
        {
            if (totalJudgements > 0 && goodCount == 0 && okCount == 0 && mehCount == 0 && missCount == 0)
                return "SS";
            if (accuracyPercent >= 95.0) return "S";
            if (accuracyPercent >= 90.0) return "A";
            if (accuracyPercent >= 80.0) return "B";
            if (accuracyPercent >= 70.0) return "C";
            return "D";
        }

        public void Reset()
        {
            _recentHead = 0;
            _recentCount = 0;
            _sampleCount = 0;
            _meanMs = 0.0;
            _m2 = 0.0;
            EarlyCount = 0;
            LateCount = 0;
            ExactCount = 0;
            _npsStartIdx = 0;
            _npsEndIdx = 0;
            CurrentNps = 0.0;
            _peakNps = 0.0;
        }
    }

    /// <summary>
    /// Widget HUD modular de estadísticas en tiempo real (Fase 1F).
    /// Actualiza textos con frecuencia controlada (~100 ms) para evitar trabajo innecesario por frame.
    /// </summary>
    internal sealed class LiveStatsWidget : IHudWidget
    {
        public string Id => "live-stats";
        public int RenderOrder => 30;

        private double _lastFormatTimeMs = double.NegativeInfinity;
        private string _lineAccuracy = string.Empty;
        private string _lineTiming = string.Empty;
        private string _lineDensity = string.Empty;
        private string _lineMap = string.Empty;

        public bool IsEnabled(GameSettings settings, KeyOverlayInputSource source) =>
            settings.ShowLiveStatsHud;

        public void Draw(SpriteBatch spriteBatch, Texture2D pixel, TrueTypeFontRenderer font, in GameplayHudSnapshot snapshot, GameSettings settings)
        {
            var stats = snapshot.LiveStats;
            if (stats == null)
                return;

            // Refrescar cadenas formateadas a ~10 Hz (100 ms) para 0 asignaciones en la mayoría de frames
            if (Math.Abs(snapshot.CurrentTimeMs - _lastFormatTimeMs) >= 100.0 || _lineAccuracy.Length == 0)
            {
                _lastFormatTimeMs = snapshot.CurrentTimeMs;
                double maxAcc = LiveGameplayStatsTracker.ComputeMaxAchievableAccuracy(
                    snapshot.PerfectCount, snapshot.GreatCount, snapshot.GoodCount,
                    snapshot.OkCount, snapshot.MehCount, snapshot.MissCount,
                    snapshot.TotalObjects, snapshot.Ruleset);
                int judged = snapshot.PerfectCount + snapshot.GreatCount + snapshot.GoodCount +
                             snapshot.OkCount + snapshot.MehCount + snapshot.MissCount;
                string maxGrade = LiveGameplayStatsTracker.ComputeGradeFromAccuracy(
                    maxAcc, snapshot.GoodCount, snapshot.OkCount, snapshot.MehCount, snapshot.MissCount,
                    Math.Max(judged, snapshot.TotalObjects));
                string maPa = LiveGameplayStatsTracker.FormatMaPaRatio(snapshot.PerfectCount, snapshot.GreatCount);
                double ur = stats.GetAccumulatedUnstableRate(snapshot.PlaybackRate);
                var (_, recentUr) = stats.ComputeRecentStats(snapshot.PlaybackRate);
                double mean = stats.AccumulatedMeanMs / Math.Clamp(snapshot.PlaybackRate, 0.25, 4.0);

                // Comparación explícita contra el accuracy final del PB (NO comparación temporal sincronizada).
                string pbText = snapshot.PersonalBestAccuracy.HasValue && snapshot.InputSource == KeyOverlayInputSource.Player
                    ? $"vs PB Final {(snapshot.AccuracyPercent - snapshot.PersonalBestAccuracy.Value):+0.00;-0.00;0.00}%"
                    : "vs PB Final N/D";

                _lineAccuracy = $"Max {maxAcc:F2}% ({maxGrade})  ·  MA:PA {maPa}  ·  {pbText}";
                _lineTiming = $"UR {ur:F1} (rec {recentUr:F1})  ·  Med {mean:+0.0;-0.0;0.0}ms  ·  E:{stats.EarlyCount} L:{stats.LateCount}";
                int kps = snapshot.KeyOverlay?.CurrentKps ?? 0;
                _lineDensity = $"NPS {stats.CurrentNps:F0} (max {stats.PeakNps:F0})  ·  KPS {kps}  ·  Miss {snapshot.MissCount}";
                double effBpm = snapshot.CurrentBpm * snapshot.PlaybackRate;
                _lineMap = $"{snapshot.KeyCount}K {snapshot.Ruleset}  ·  {effBpm:F0} BPM  ·  {snapshot.PlaybackRate:F2}x  ·  SV {snapshot.CurrentSv:F2}x";
            }

            var palette = UiTheme.Current.Colors;
            float scale = Math.Clamp(snapshot.ScreenHeight / 768f, 0.70f, 1.20f);
            int fontSize = Math.Max(10, (int)MathF.Round(12f * scale));
            int lineH = (int)MathF.Round(16f * scale);
            int pad = (int)MathF.Round(8f * scale);
            int maxBoxW = Math.Max(180, (int)(snapshot.ScreenWidth * 0.34f));
            int boxW = Math.Min((int)MathF.Round(295f * scale), maxBoxW);
            int boxH = pad * 2 + lineH * 4;
            int x = (int)MathF.Round(14f * scale);
            int y = (int)MathF.Round(16f * scale);

            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
            var rect = new Rectangle(x, y, boxW, boxH);
            spriteBatch.Draw(pixel, rect, palette.Panel * 0.78f);
            spriteBatch.Draw(pixel, new Rectangle(x, y, boxW, 1), palette.Accent * 0.75f);
            font.SetFontSize(fontSize);
            font.DrawText(_lineAccuracy, x + pad, y + pad, palette.Text);
            font.DrawText(_lineTiming, x + pad, y + pad + lineH, palette.Text);
            font.DrawText(_lineDensity, x + pad, y + pad + lineH * 2, palette.Muted);
            font.DrawText(_lineMap, x + pad, y + pad + lineH * 3, palette.Muted);
            spriteBatch.End();
        }
    }
}
