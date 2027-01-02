#nullable enable

using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Core.Analytics;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.UI;

namespace Nullscent.Rulesets.Mania.Replays
{
    /// <summary>
    /// Genera automáticamente marcadores de línea de tiempo (ReplayTimelineMarkerContract)
    /// agrupando clusters de misses y grandes desvíos de timing.
    /// </summary>
    internal static class ReplayMarkerBuilder
    {
        public static List<ReplayTimelineMarkerContract> BuildFromSamples(
            IReadOnlyList<HitErrorSample>? samples,
            double rate = 1.0,
            double clusterWindowMs = 1500.0,
            double largeErrorThresholdMs = 65.0,
            int maxMarkers = 64)
        {
            var result = new List<ReplayTimelineMarkerContract>();
            if (samples == null || samples.Count == 0)
                return result;

            double safeRate = double.IsFinite(rate) && rate > 0.0 ? rate : 1.0;
            double lastMissClusterStart = double.NegativeInfinity;
            int missClusterCount = 0;
            double lastLargeErrTime = double.NegativeInfinity;

            void FlushMissCluster()
            {
                if (missClusterCount <= 0) return;
                string label = missClusterCount == 1 ? "Miss" : $"{missClusterCount} misses";
                result.Add(new ReplayTimelineMarkerContract(lastMissClusterStart, label, "miss_cluster"));
                missClusterCount = 0;
            }

            for (int i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                if (s.Result == HitResult.Miss)
                {
                    if (s.TimeMs - lastMissClusterStart <= clusterWindowMs)
                    {
                        missClusterCount++;
                    }
                    else
                    {
                        FlushMissCluster();
                        lastMissClusterStart = s.TimeMs;
                        missClusterCount = 1;
                    }
                }
                else if (double.IsFinite(s.OffsetMs))
                {
                    double absRealMs = Math.Abs(s.OffsetMs / safeRate);
                    if (absRealMs >= largeErrorThresholdMs && s.TimeMs - lastLargeErrTime > clusterWindowMs)
                    {
                        lastLargeErrTime = s.TimeMs;
                        string dir = s.OffsetMs < 0 ? "Early" : "Late";
                        result.Add(new ReplayTimelineMarkerContract(s.TimeMs, $"{dir} {absRealMs:F0}ms", "large_error"));
                    }
                }
            }
            FlushMissCluster();

            result.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
            if (result.Count > maxMarkers)
                result.RemoveRange(maxMarkers, result.Count - maxMarkers);
            return result;
        }
    }

    /// <summary>
    /// Controlador de reproducción de Replay System 2.0: velocidad 0.25x..2.00x, pausa/reanudar,
    /// paso cuadro a cuadro, seek adelante/atrás y navegación entre marcadores.
    /// </summary>
    internal sealed class ReplayPlaybackController
    {
        public const double MinSpeed = 0.25;
        public const double MaxSpeed = 2.00;
        public const double DefaultStepMs = 50.0;
        private static readonly double[] SpeedSteps =
        {
            0.25, 0.50, 0.60, 0.70, 0.80, 0.90, 1.00,
            1.10, 1.20, 1.30, 1.40, 1.50, 1.60, 1.70, 1.80, 1.90, 2.00
        };

        private readonly IReadOnlyList<ReplayTimelineMarkerContract> _markers;
        public double DurationMs { get; }
        public double PlaybackSpeed { get; private set; }
        public bool IsPaused { get; private set; }
        public IReadOnlyList<ReplayTimelineMarkerContract> Markers => _markers;

        public ReplayPlaybackController(ManiaReplay replay, double durationMs, double initialSpeed = 1.0)
        {
            DurationMs = Math.Max(1.0, durationMs);
            PlaybackSpeed = Math.Clamp(double.IsFinite(initialSpeed) ? initialSpeed : 1.0, MinSpeed, MaxSpeed);
            _markers = replay.Markers ?? new List<ReplayTimelineMarkerContract>();
        }

        public double AdjustSpeed(double delta)
        {
            if (delta < 0)
            {
                for (int i = SpeedSteps.Length - 1; i >= 0; i--)
                {
                    if (SpeedSteps[i] < PlaybackSpeed - 0.005)
                    {
                        PlaybackSpeed = SpeedSteps[i];
                        return PlaybackSpeed;
                    }
                }
                PlaybackSpeed = SpeedSteps[0];
                return PlaybackSpeed;
            }
            if (delta > 0)
            {
                for (int i = 0; i < SpeedSteps.Length; i++)
                {
                    if (SpeedSteps[i] > PlaybackSpeed + 0.005)
                    {
                        PlaybackSpeed = SpeedSteps[i];
                        return PlaybackSpeed;
                    }
                }
                PlaybackSpeed = SpeedSteps[^1];
                return PlaybackSpeed;
            }
            return PlaybackSpeed;
        }

        public double SetSpeed(double speed)
        {
            PlaybackSpeed = Math.Clamp(Math.Round(speed, 2), MinSpeed, MaxSpeed);
            return PlaybackSpeed;
        }

        public bool TogglePause()
        {
            IsPaused = !IsPaused;
            return IsPaused;
        }

        public void SetPaused(bool paused) => IsPaused = paused;

        public double ComputeRelativeSeek(double currentTimeMs, double deltaMs) =>
            Math.Clamp(currentTimeMs + deltaMs, 0.0, DurationMs);

        public double ComputeFrameStep(double currentTimeMs, int direction) =>
            Math.Clamp(currentTimeMs + Math.Sign(direction) * DefaultStepMs, 0.0, DurationMs);

        public double? FindNextMarkerTime(double currentTimeMs, double minLeadMs = 150.0)
        {
            for (int i = 0; i < _markers.Count; i++)
            {
                if (_markers[i].TimeMs > currentTimeMs + minLeadMs)
                    return Math.Max(0.0, _markers[i].TimeMs - 1000.0); // 1s pre-roll antes del error
            }
            return null;
        }

        public double? FindPreviousMarkerTime(double currentTimeMs, double backMarginMs = 1500.0)
        {
            for (int i = _markers.Count - 1; i >= 0; i--)
            {
                if (_markers[i].TimeMs < currentTimeMs - backMarginMs)
                    return Math.Max(0.0, _markers[i].TimeMs - 1000.0);
            }
            return null;
        }
    }

    /// <summary>
    /// Barra interactiva de línea de tiempo para Replay 2.0 (0 coste durante gameplay normal).
    /// </summary>
    internal static class ReplayTimelineBar
    {
        public static Rectangle ComputeBarRect(int viewportWidth, int viewportHeight)
        {
            int marginX = Math.Clamp(viewportWidth / 20, 18, 80);
            int width = Math.Max(220, viewportWidth - marginX * 2);
            int height = 26;
            return new Rectangle(marginX, viewportHeight - height - 14, width, height);
        }

        public static bool TryHitSeek(Rectangle barRect, Point mousePos, double durationMs, out double targetTimeMs)
        {
            targetTimeMs = 0.0;
            if (!barRect.Contains(mousePos) || barRect.Width <= 4)
                return false;
            double frac = Math.Clamp((mousePos.X - barRect.X) / (double)barRect.Width, 0.0, 1.0);
            targetTimeMs = frac * Math.Max(1.0, durationMs);
            return true;
        }

        public static void Draw(
            UiContext ui,
            SpriteBatch sb,
            ReplayPlaybackController controller,
            double currentTimeMs,
            int viewportWidth,
            int viewportHeight)
        {
            var p = ui.Theme.Colors;
            var font = ui.Font;
            var bar = ComputeBarRect(viewportWidth, viewportHeight);

            font.DrawBox(bar, p.Canvas * 0.88f);
            font.DrawBoxBorder(bar, p.Outline * 0.85f, 1);

            double frac = Math.Clamp(currentTimeMs / Math.Max(1.0, controller.DurationMs), 0.0, 1.0);
            int fillW = Math.Max(0, (int)Math.Round((bar.Width - 2) * frac));
            if (fillW > 0)
                font.DrawBox(new Rectangle(bar.X + 1, bar.Y + 1, fillW, bar.Height - 2), p.Accent * 0.42f);

            // Marcadores de misses y errores grandes
            var markers = controller.Markers;
            for (int i = 0; i < markers.Count; i++)
            {
                double mf = Math.Clamp(markers[i].TimeMs / Math.Max(1.0, controller.DurationMs), 0.0, 1.0);
                int mx = bar.X + 1 + (int)Math.Round((bar.Width - 4) * mf);
                Color mc = markers[i].Kind == "miss_cluster" ? p.Error : p.AccentText;
                font.DrawBox(new Rectangle(mx, bar.Y + 2, 3, bar.Height - 4), mc * 0.9f);
            }

            // Cabezal actual
            int headX = bar.X + 1 + (int)Math.Round((bar.Width - 3) * frac);
            font.DrawBox(new Rectangle(headX, bar.Y, 2, bar.Height), p.Text);

            // Texto de estado compacto
            var cur = TimeSpan.FromMilliseconds(Math.Max(0.0, currentTimeMs));
            var tot = TimeSpan.FromMilliseconds(Math.Max(0.0, controller.DurationMs));
            string stateTag = controller.IsPaused ? "PAUSA" : "PLAY";
            string info = $"{stateTag}  {(int)cur.TotalMinutes}:{cur.Seconds:D2} / {(int)tot.TotalMinutes}:{tot.Seconds:D2}  ·  {controller.PlaybackSpeed:0.00}x  ·  Space:Pausa  ←/→:±5s  ,/.:Paso  N/P:Marcador";
            font.SetFontSize(11);
            font.DrawText(font.FitText(info, bar.Width - 14), new Vector2(bar.X + 7, bar.Y + 6), p.Text);
        }
    }
}
