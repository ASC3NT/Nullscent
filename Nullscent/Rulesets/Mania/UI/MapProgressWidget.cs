#nullable enable

using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Config;
using Nullscent.UI;

namespace Nullscent.Rulesets.Mania.UI
{
    internal readonly record struct MapProgressState(
        double PlayableFraction,
        double AudioFraction,
        double ElapsedMs,
        double RemainingMs,
        double TotalMs,
        bool IsLeadIn,
        bool IsOutro);

    /// <summary>
    /// Cálculo puro y determinista de progreso y tiempos del mapa usando exclusivamente
    /// el reloj autorizado de gameplay. Diferencia lead-in, contenido jugable, audio total y rate.
    /// </summary>
    internal static class MapProgressCalculator
    {
        public static MapProgressState Compute(
            double currentTimeMs,
            double firstNoteTimeMs,
            double lastObjectEndTimeMs,
            double audioLengthMs,
            double playbackRate,
            bool useRealTime)
        {
            double rate = useRealTime ? Math.Clamp(playbackRate, 0.25, 4.0) : 1.0;
            double playableStart = Math.Max(0.0, firstNoteTimeMs);
            double playableEnd = Math.Max(playableStart + 1.0, lastObjectEndTimeMs);
            double totalEnd = Math.Max(playableEnd, audioLengthMs);

            bool isLeadIn = currentTimeMs < playableStart;
            bool isOutro = currentTimeMs > playableEnd;

            double playableFraction = isLeadIn
                ? 0.0
                : Math.Clamp((currentTimeMs - playableStart) / (playableEnd - playableStart), 0.0, 1.0);
            double audioFraction = totalEnd > 0.0
                ? Math.Clamp(currentTimeMs / totalEnd, 0.0, 1.0)
                : playableFraction;

            double rawElapsed = Math.Clamp(currentTimeMs, 0.0, playableEnd);
            double rawRemaining = Math.Max(0.0, playableEnd - Math.Max(0.0, currentTimeMs));

            return new MapProgressState(
                PlayableFraction: playableFraction,
                AudioFraction: audioFraction,
                ElapsedMs: rawElapsed / rate,
                RemainingMs: rawRemaining / rate,
                TotalMs: playableEnd / rate,
                IsLeadIn: isLeadIn,
                IsOutro: isOutro);
        }

        public static string FormatMinutesSeconds(double milliseconds)
        {
            int totalSec = Math.Max(0, (int)Math.Floor(milliseconds / 1000.0));
            int min = totalSec / 60;
            int sec = totalSec % 60;
            return $"{min}:{sec:D2}";
        }
    }

    /// <summary>
    /// Indicador dinámico de duración y progreso del mapa (Fase 1D).
    /// Modos: HorizontalBar (osu!lazer), Circular (osu!stable), VerticalBar, TextOnly, BarWithText.
    /// Cachea el texto por segundo entero para evitar asignaciones de string por frame.
    /// </summary>
    internal sealed class MapProgressWidget : IHudWidget
    {
        public string Id => "map-progress";
        public int RenderOrder => 10;

        private int _cachedElapsedSec = -1;
        private int _cachedRemainingSec = -1;
        private int _cachedTotalSec = -1;
        private int _cachedPercent = -1;
        private MapProgressTimeMode _cachedMode;
        private string _cachedLabel = string.Empty;

        public bool IsEnabled(GameSettings settings, KeyOverlayInputSource source) =>
            settings.MapProgressStyle != MapProgressStyle.Off;

        public void Draw(SpriteBatch spriteBatch, Texture2D pixel, TrueTypeFontRenderer font, in GameplayHudSnapshot snapshot, GameSettings settings)
        {
            var style = settings.MapProgressStyle;
            if (style == MapProgressStyle.Off)
                return;

            var state = MapProgressCalculator.Compute(
                snapshot.CurrentTimeMs,
                snapshot.FirstNoteTimeMs,
                snapshot.LastObjectEndTimeMs,
                snapshot.AudioLengthMs,
                snapshot.PlaybackRate,
                settings.MapProgressUseRealTime);

            var palette = UiTheme.Current.Colors;
            float scale = Math.Clamp(snapshot.ScreenHeight / 768f, 0.70f, 1.35f) * Math.Clamp(settings.MapProgressScale, 0.5f, 1.5f);
            float opacity = Math.Clamp(settings.MapProgressOpacity, 0.2f, 1.0f);
            Color fillCol = (state.IsLeadIn ? palette.Muted : palette.Accent) * opacity;
            Color trackCol = palette.Panel * (0.72f * opacity);
            Color borderCol = palette.Outline * (0.75f * opacity);

            string label = GetCachedTimeLabel(state, settings.MapProgressTimeMode);

            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            switch (style)
            {
                case MapProgressStyle.HorizontalBar:
                case MapProgressStyle.BarWithText:
                    DrawHorizontalBar(spriteBatch, pixel, font, snapshot.ScreenWidth, scale, state.PlayableFraction, fillCol, trackCol, borderCol,
                        style == MapProgressStyle.BarWithText ? label : null, palette.Text * opacity);
                    break;

                case MapProgressStyle.VerticalBar:
                    DrawVerticalBar(spriteBatch, pixel, snapshot.ScreenWidth, snapshot.ScreenHeight, scale, state.PlayableFraction, fillCol, trackCol, borderCol);
                    break;

                case MapProgressStyle.Circular:
                    DrawCircular(spriteBatch, pixel, font, snapshot.ScreenWidth, scale, state.PlayableFraction, fillCol, trackCol, label, palette.Text * opacity);
                    break;

                case MapProgressStyle.TextOnly:
                    int fontSize = Math.Max(12, (int)MathF.Round(15f * scale));
                    font.SetFontSize(fontSize);
                    font.DrawTextCentered(label, snapshot.ScreenWidth / 2, (int)MathF.Round(16f * scale), palette.Text * opacity);
                    break;
            }

            spriteBatch.End();
        }

        private static void DrawHorizontalBar(
            SpriteBatch sb, Texture2D pixel, TrueTypeFontRenderer font,
            int screenW, float scale, double progress,
            Color fill, Color track, Color border, string? label, Color textCol)
        {
            int barW = Math.Clamp((int)MathF.Round(screenW * 0.42f), 220, screenW - 40);
            int barH = Math.Max(5, (int)MathF.Round(7f * scale));
            int x = (screenW - barW) / 2;
            int y = (int)MathF.Round(10f * scale);

            var rect = new Rectangle(x, y, barW, barH);
            sb.Draw(pixel, rect, track);
            int fillW = (int)Math.Round(barW * Math.Clamp(progress, 0.0, 1.0));
            if (fillW > 0)
                sb.Draw(pixel, new Rectangle(x, y, fillW, barH), fill);
            sb.Draw(pixel, new Rectangle(x, y + barH - 1, barW, 1), border);

            if (!string.IsNullOrEmpty(label))
            {
                int fontSize = Math.Max(11, (int)MathF.Round(13f * scale));
                font.SetFontSize(fontSize);
                font.DrawTextCentered(label, screenW / 2, y + barH + (int)MathF.Round(10f * scale), textCol);
            }
        }

        private static void DrawVerticalBar(
            SpriteBatch sb, Texture2D pixel,
            int screenW, int screenH, float scale, double progress,
            Color fill, Color track, Color border)
        {
            int barW = Math.Max(5, (int)MathF.Round(7f * scale));
            int barH = Math.Clamp((int)MathF.Round(screenH * 0.55f), 180, screenH - 120);
            int x = screenW - barW - (int)MathF.Round(10f * scale);
            int y = (screenH - barH) / 2;

            sb.Draw(pixel, new Rectangle(x, y, barW, barH), track);
            int fillH = (int)Math.Round(barH * Math.Clamp(progress, 0.0, 1.0));
            if (fillH > 0)
                sb.Draw(pixel, new Rectangle(x, y + barH - fillH, barW, fillH), fill);
            sb.Draw(pixel, new Rectangle(x, y, 1, barH), border);
        }

        private static void DrawCircular(
            SpriteBatch sb, Texture2D pixel, TrueTypeFontRenderer font,
            int screenW, float scale, double progress,
            Color fill, Color track, string label, Color textCol)
        {
            // Anillo discreto estilo osu!stable compuesto por 32 segmentos radiales sin asignaciones
            int radius = Math.Max(14, (int)MathF.Round(18f * scale));
            int thickness = Math.Max(3, (int)MathF.Round(4f * scale));
            int cx = screenW - radius - (int)MathF.Round(175f * scale);
            int cy = radius + (int)MathF.Round(18f * scale);

            const int segments = 32;
            int filledSegments = (int)Math.Round(segments * Math.Clamp(progress, 0.0, 1.0));
            float segLen = MathF.Max(2f, (MathHelper.TwoPi * radius / segments) + 0.8f);

            for (int i = 0; i < segments; i++)
            {
                float angle = -MathHelper.PiOver2 + (i / (float)segments) * MathHelper.TwoPi;
                float px = cx + MathF.Cos(angle) * radius;
                float py = cy + MathF.Sin(angle) * radius;
                Color col = i < filledSegments ? fill : track;
                sb.Draw(pixel, new Vector2(px, py), null, col, angle + MathHelper.PiOver2,
                    new Vector2(0.5f, 0.5f), new Vector2(segLen, thickness), SpriteEffects.None, 0f);
            }

            int fontSize = Math.Max(10, (int)MathF.Round(11f * scale));
            font.SetFontSize(fontSize);
            font.DrawTextCentered(label, cx, cy + radius + (int)MathF.Round(11f * scale), textCol);
        }

        private string GetCachedTimeLabel(in MapProgressState state, MapProgressTimeMode mode)
        {
            int eSec = Math.Max(0, (int)Math.Floor(state.ElapsedMs / 1000.0));
            int rSec = Math.Max(0, (int)Math.Floor(state.RemainingMs / 1000.0));
            int tSec = Math.Max(0, (int)Math.Floor(state.TotalMs / 1000.0));
            int pct = Math.Clamp((int)Math.Round(state.PlayableFraction * 100.0), 0, 100);

            if (mode == _cachedMode && eSec == _cachedElapsedSec && rSec == _cachedRemainingSec &&
                tSec == _cachedTotalSec && pct == _cachedPercent && _cachedLabel.Length > 0)
                return _cachedLabel;

            _cachedMode = mode;
            _cachedElapsedSec = eSec;
            _cachedRemainingSec = rSec;
            _cachedTotalSec = tSec;
            _cachedPercent = pct;

            _cachedLabel = mode switch
            {
                MapProgressTimeMode.Remaining => $"-{rSec / 60}:{rSec % 60:D2}",
                MapProgressTimeMode.Percentage => $"{pct}%",
                MapProgressTimeMode.ElapsedRemainingPercent => $"{eSec / 60}:{eSec % 60:D2} / {tSec / 60}:{tSec % 60:D2} ({pct}%)",
                _ => $"{eSec / 60}:{eSec % 60:D2} / {tSec / 60}:{tSec % 60:D2}"
            };
            return _cachedLabel;
        }
    }
}
