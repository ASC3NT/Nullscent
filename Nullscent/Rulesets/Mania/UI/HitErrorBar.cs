#nullable enable

using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Config;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.UI;

namespace Nullscent.Rulesets.Mania.UI
{
    /// <summary>
    /// Two views of the same signed timing samples. The display does not judge hits.
    /// </summary>
    public sealed class HitErrorBar
    {
        private const double ModernLifetime = 5100;
        private const double LegacyLifetime = 10000;
        private const double LegacyIdleFade = 500;
        private const int ModernMarkerLimit = 50;
        private const double PointerAnimationTime = 800;

        private static readonly HitResult[] ModernInnerBands =
            { HitResult.Ok, HitResult.Good, HitResult.Great, HitResult.Perfect };
        // Public Stable mania captures show three bands, not the five in
        // Lazer's LegacyBarHitErrorMeter (ppy/osu#38535).
        private static readonly HitResult[] LegacyBands = { HitResult.Meh, HitResult.Ok, HitResult.Great };

        private readonly Queue<Sample> _samples = new();
        private readonly ManiaHitWindows _windows;
        private readonly double _maxWindow;
        private double _time = double.NegativeInfinity;
        private double _lastHitTime = double.NegativeInfinity;
        private Pointer _modernPointer;
        private Pointer _legacyPointer;

        public HitErrorBar(ManiaHitWindows windows)
        {
            _windows = windows;
            _maxWindow = Math.Max(1, windows.WindowFor(HitResult.Meh));
        }

        public void RecordHit(double offset, HitResult result, double? eventTime = null)
        {
            if (result <= HitResult.Miss || result > HitResult.Perfect || !double.IsFinite(offset) || !double.IsFinite(_time))
                return;

            double time = eventTime is double timestamp && double.IsFinite(timestamp) ? Math.Min(timestamp, _time) : _time;
            time = Math.Max(time, _lastHitTime);
            _samples.Enqueue(new Sample(NormalizeOffset(offset), result, time));
            _lastHitTime = time;
            _modernPointer = _modernPointer.MoveTo(offset, 0.1, time, legacy: false);
            _legacyPointer = _legacyPointer.MoveTo(NormalizeOffset(offset), 0.2, time, legacy: true);
        }

        public void Update(double time)
        {
            if (time < _time)
            {
                _samples.Clear();
                _modernPointer = default;
                _legacyPointer = default;
                _lastHitTime = double.NegativeInfinity;
            }

            _time = time;
            while (_samples.TryPeek(out Sample sample) && time - sample.Time >= LegacyLifetime)
                _samples.Dequeue();
        }

        internal float NormalizeOffset(double offset) => (float)Math.Clamp(offset / _maxWindow, -1, 1);

        internal float ModernAverage => NormalizeOffset(_modernPointer.PositionAt(_time, legacy: false));
        internal float LegacyAverage => (float)_legacyPointer.PositionAt(_time, legacy: true);
        internal int SampleCount => _samples.Count;
        internal float LegacyVisibility => (float)Math.Clamp(1 - (_time - _lastHitTime - LegacyLifetime) / LegacyIdleFade, 0, 1);
        internal float LegacyHalfWidth(float scale) => (float)_maxWindow * 0.8f * scale;

        internal static float LayoutScale(int width, int height, float userScale) =>
            Math.Min(width / 1024f, height / 768f) * Math.Clamp(userScale, 0.5f, 3f);

        public void Draw(SpriteBatch batch, Texture2D pixel, TrueTypeFontRenderer? font, HitErrorBarStyle style,
            float meterScale, int width, int height)
        {
            if (width <= 0 || height <= 0) return;
            float scale = LayoutScale(width, height, meterScale);
            if (style == HitErrorBarStyle.Legacy)
            {
                float visibility = LegacyVisibility;
                if (visibility > 0)
                    DrawLegacy(batch, pixel, width, height, scale, visibility);
                return;
            }

            scale = Math.Min(scale, height / 248f);
            float y = height / 2f;
            DrawModern(batch, pixel, font, new Vector2(19 * scale, y), scale, 1);
            DrawModern(batch, pixel, font, new Vector2(width - 19 * scale, y), scale, -1);
        }

        private void DrawLegacy(SpriteBatch batch, Texture2D pixel, int width, int height, float scale, float visibility)
        {
            float halfWidth = Math.Min(width * 0.45f, LegacyHalfWidth(scale));
            float x = width / 2f;
            float barHeight = 19 * scale;
            float y = height - barHeight / 2;
            batch.Begin();
            Fill(batch, pixel, x, y, 2 * halfWidth, barHeight, Color.Black * (0.6f * visibility));
            foreach (HitResult band in LegacyBands)
                Fill(batch, pixel, x, y, 2 * halfWidth * NormalizeOffset(_windows.WindowFor(band)), 5 * scale,
                    LegacyColour(band) * visibility);
            Fill(batch, pixel, x, y, 2 * scale, barHeight, Color.White * visibility);
            batch.End();

            batch.Begin(SpriteSortMode.Deferred, BlendState.Additive);
            foreach (Sample sample in _samples)
            {
                float alpha = (float)(1 - (_time - sample.Time) / LegacyLifetime) * 0.4f * visibility;
                // Keep ticks readable regardless of the width of the timing window.
                Fill(batch, pixel, x + sample.Position * halfWidth, y, Math.Max(1, 3 * scale), barHeight, Additive(LegacyColour(sample.Result), alpha));
            }
            batch.End();

            batch.Begin();
            float arrowX = x + LegacyAverage * halfWidth;
            int arrowHeight = Math.Max(1, (int)MathF.Round(5 * scale));
            // Down-pointing tip meets the top of the bar.
            for (int row = 0; row < arrowHeight; row++)
            {
                Fill(batch, pixel, arrowX, height - barHeight - arrowHeight + row + 0.5f,
                    Math.Max(1, 10 * scale * (1 - (float)row / arrowHeight)), 1, Color.White * visibility);
            }
            batch.End();
        }

        private void DrawModern(SpriteBatch batch, Texture2D pixel, TrueTypeFontRenderer? font, Vector2 centre, float scale, int inward)
        {
            float halfHeight = 100 * scale;
            batch.Begin();
            // Fade only the outer ends of the guide; inner bands can cover it.
            const int fadeSteps = 12;
            Color outer = ModernColour(HitResult.Meh);
            for (int step = 0; step < fadeSteps; step++)
            {
                float from = 0.8f + 0.2f * step / fadeSteps;
                float to = 0.8f + 0.2f * (step + 1) / fadeSteps;
                float offset = halfHeight * (from + to) / 2;
                float length = halfHeight * (to - from);
                Color colour = outer * (1 - (step + 0.5f) / fadeSteps);
                Fill(batch, pixel, centre.X, centre.Y - offset, 2 * scale, length, colour);
                Fill(batch, pixel, centre.X, centre.Y + offset, 2 * scale, length, colour);
            }
            Fill(batch, pixel, centre.X, centre.Y, 2 * scale, 1.6f * halfHeight, outer);
            foreach (HitResult band in ModernInnerBands)
                Fill(batch, pixel, centre.X, centre.Y, 2 * scale, 2 * halfHeight * NormalizeOffset(_windows.WindowFor(band)), ModernColour(band));

            if (font != null)
            {
                font.SetFontSize(Math.Max(9, (int)(12 * scale)));
                float labelX = centre.X + inward * 7 * scale;
                font.DrawTextCentered("Early", new Vector2(labelX, centre.Y - halfHeight - 11 * scale), Color.White * 0.8f);
                font.DrawTextCentered("Late", new Vector2(labelX, centre.Y + halfHeight + 11 * scale), Color.White * 0.8f);
            }
            batch.End();

            batch.Begin(SpriteSortMode.Deferred, BlendState.Additive);
            int index = 0;
            foreach (Sample sample in _samples)
            {
                double age = _time - sample.Time;
                if (index++ < _samples.Count - ModernMarkerLimit || age >= ModernLifetime)
                    continue;

                float grow = 1 - MathF.Pow(1 - (float)Math.Min(age / 100, 1), 5);
                float fade = (float)Math.Clamp((age - 100) / (ModernLifetime - 100), 0, 1);
                Fill(batch, pixel, centre.X, centre.Y + sample.Position * halfHeight,
                    14 * scale * grow * (1 - MathF.Pow(fade, 5)), 4 * scale,
                    Additive(ModernColour(sample.Result), 0.6f * grow * (1 - fade)));
            }
            batch.End();

            batch.Begin();
            Color centreColour = ModernColour(HitResult.Perfect);
            Disc(batch, pixel, centre, 4 * scale, centreColour);
            Disc(batch, pixel, centre, 2 * scale, Color.Lerp(centreColour, Color.Black, 0.35f));

            float y = centre.Y + ModernAverage * halfHeight;
            var tip = new Vector2(centre.X - inward * 6 * scale, y);
            float baseX = tip.X - inward * 4 * scale;
            Line(batch, pixel, new Vector2(baseX, y - 3 * scale), tip, 1.8f * scale, Color.White);
            Line(batch, pixel, tip, new Vector2(baseX, y + 3 * scale), 1.8f * scale, Color.White);
            batch.End();
        }

        private static void Fill(SpriteBatch batch, Texture2D pixel, float x, float y, float width, float height, Color color)
        {
            batch.Draw(pixel, new Vector2(x, y), null, color, 0, new Vector2(0.5f), new Vector2(width, height), SpriteEffects.None, 0);
        }

        private static void Disc(SpriteBatch batch, Texture2D pixel, Vector2 centre, float radius, Color color)
        {
            for (float row = -MathF.Floor(radius); row < radius; row++)
            {
                float dy = row + 0.5f;
                float width = 2 * MathF.Sqrt(Math.Max(0, radius * radius - dy * dy));
                Fill(batch, pixel, centre.X, centre.Y + dy, width, 1, color);
            }
        }

        private static void Line(SpriteBatch batch, Texture2D pixel, Vector2 start, Vector2 end, float thickness, Color color)
        {
            Vector2 direction = end - start;
            batch.Draw(pixel, start, null, color, MathF.Atan2(direction.Y, direction.X), new Vector2(0, 0.5f),
                new Vector2(direction.Length(), thickness), SpriteEffects.None, 0);
        }

        private static Color Additive(Color color, float alpha) => new(color.R, color.G, color.B, (byte)(255 * alpha));

        internal static Color LegacyColour(HitResult result) => result switch
        {
            >= HitResult.Great => new Color(50, 188, 231),
            >= HitResult.Ok => new Color(87, 227, 19),
            _ => new Color(218, 174, 70)
        };

        private static Color ModernColour(HitResult result) => result switch
        {
            HitResult.Perfect => new Color(159, 237, 251),
            HitResult.Great => new Color(97, 192, 251),
            HitResult.Good => new Color(177, 223, 101),
            HitResult.Ok => new Color(128, 179, 61),
            _ => new Color(251, 199, 78)
        };

        private readonly record struct Sample(float Position, HitResult Result, double Time);

        private readonly record struct Pointer(double From, double Target, double StartTime)
        {
            public Pointer MoveTo(double value, double weight, double time, bool legacy) =>
                new(PositionAt(time, legacy), Target + (value - Target) * weight, time);

            public double PositionAt(double time, bool legacy)
            {
                double remaining = 1 - Math.Clamp((time - StartTime) / PointerAnimationTime, 0, 1);
                return Target + (From - Target) * Math.Pow(remaining, legacy ? 2 : 5);
            }
        }
    }
}
