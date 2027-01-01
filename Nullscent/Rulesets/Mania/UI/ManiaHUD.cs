#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Rulesets.Mania.Configuration;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.UI;
using Nullscent.Skin;
using System;
using System.Globalization;

namespace Nullscent.Rulesets.Mania.UI
{
    public class ManiaHUD : IDisposable
    {
        private readonly GraphicsDevice _graphicsDevice;
        private readonly SpriteBatch _spriteBatch;
        private readonly TrueTypeFontRenderer _fontRenderer;
        private readonly ManiaConfig _config;
        private readonly Texture2D _pixel;

        public ManiaHUD(GraphicsDevice graphicsDevice, SpriteBatch spriteBatch, TrueTypeFontRenderer fontRenderer, ManiaConfig config)
        {
            _graphicsDevice = graphicsDevice;
            _spriteBatch = spriteBatch;
            _fontRenderer = fontRenderer;
            _config = config;

            _pixel = new Texture2D(graphicsDevice, 1, 1);
            _pixel.SetData(new[] { Color.White });
        }

        internal void Draw(ManiaScoreProcessor scoreProcessor, ComboCounterPresentation combo, double currentTime,
            SkinManager? skinManager, Rectangle? stage = null, bool downScroll = true)
        {
            int screenWidth = _graphicsDevice.Viewport.Width;
            int screenHeight = _graphicsDevice.Viewport.Height;

            _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            float hudScale = Math.Clamp(screenHeight / ManiaLayoutEngine.DesignHeight, 0.72f, 1.0f);
            _fontRenderer.SetFontSize(Math.Max(16, (int)MathF.Round(24f * hudScale)));
            bool legacyHud = skinManager?.CurrentDefinition.UsesStableLegacyUnits == true;
            string scorePrefix = skinManager?.GetScorePrefix() ?? "score";
            float scoreOverlap = skinManager?.GetScoreOverlap() ?? 0;
            int rightEdge = screenWidth - (int)MathF.Round(20f * hudScale);

            if (_config.ShowScore)
            {
                string scoreStr = scoreProcessor.Score.ToString("D8", CultureInfo.InvariantCulture);
                float scoreNumScale = 0.75f * hudScale;
                bool drawn = skinManager != null && skinManager.DrawNumber(_spriteBatch, scoreStr, new Vector2(rightEdge, 30f * hudScale),
                    scorePrefix, scoreNumScale, 1f, spacing: -scoreOverlap * scoreNumScale, rightAligned: true);
                if (!drawn)
                {
                    _fontRenderer.DrawTextRight(legacyHud ? scoreStr : $"Score: {scoreProcessor.Score:N0}", rightEdge, (int)MathF.Round(20f * hudScale), Color.White, 1.0f);
                }
            }

            if (_config.ShowAccuracy)
            {
                string accStr = scoreProcessor.AccuracyPercent.ToString("F2", CultureInfo.InvariantCulture) + "%";
                bool useTextPercent = skinManager != null && !skinManager.HasGlyph(scorePrefix, '%');
                _fontRenderer.SetFontSize(Math.Max(12, (int)MathF.Round(16f * hudScale)));
                float percentWidth = useTextPercent ? _fontRenderer.MeasureText("%").X : 0;
                float accNumScale = 0.6f * hudScale;
                bool drawn = skinManager != null && skinManager.DrawNumber(_spriteBatch, useTextPercent ? accStr[..^1] : accStr,
                    new Vector2(rightEdge - percentWidth, 60f * hudScale), scorePrefix, accNumScale, 1f,
                    spacing: -scoreOverlap * accNumScale, rightAligned: true);
                if (drawn && useTextPercent)
                    _fontRenderer.DrawTextRight("%", rightEdge, (int)MathF.Round(52f * hudScale), Color.White);
                if (!drawn)
                {
                    _fontRenderer.DrawTextRight(legacyHud ? accStr : $"Accuracy: {accStr}", rightEdge, (int)MathF.Round(50f * hudScale),
                        legacyHud ? Color.White : Color.Cyan);
                }
            }

            if (_config.ShowCombo && !legacyHud)
            {
                _fontRenderer.SetFontSize(Math.Max(16, (int)MathF.Round(24f * hudScale)));
                float comboNumScale = 0.6f * hudScale;
                bool drawn = skinManager != null && skinManager.DrawNumber(_spriteBatch, combo.TextWithSuffix, new Vector2(rightEdge, 90f * hudScale),
                    scorePrefix, comboNumScale, 1f, spacing: -scoreOverlap * comboNumScale, rightAligned: true, verticalStretch: combo.Stretch);
                if (!drawn)
                {
                    string text = "Combo: " + combo.TextWithSuffix;
                    Vector2 size = _fontRenderer.MeasureText(text);
                    _fontRenderer.DrawTextCentered(text, new Vector2(rightEdge - size.X / 2f, 80f * hudScale + size.Y / 2f),
                        Color.Yellow, new Vector2(1f, combo.Stretch));
                }
            }

            if (_config.ShowHealthBar)
            {
                DrawHealthBar(screenWidth, screenHeight, scoreProcessor.Health, currentTime, skinManager,
                    legacyHud && skinManager!.CurrentDefinition.UseHorizontalManiaScorebar == false ? stage : null, downScroll);
            }

            _spriteBatch.End();
        }

        private void DrawHealthBar(int screenWidth, int screenHeight, double health, double currentTime,
            SkinManager? skinManager, Rectangle? legacyStage, bool downScroll)
        {
            Texture2D? bgTex = skinManager?.GetScorebarBg();
            Texture2D? colTex = skinManager?.GetScorebarColour(currentTime, Core.SettingsService.Instance.UseReducedGameplayEffects);

            if (bgTex != null && colTex != null)
            {
                float scale = legacyStage is Rectangle stage ? stage.Height / ManiaLayoutEngine.DesignHeight * 0.7f : 1f;
                Vector2 anchor = legacyStage is Rectangle bounds
                    ? new Vector2(bounds.Right, downScroll ? bounds.Bottom : bounds.Top)
                    : new Vector2(20, 20);
                float rotation = legacyStage.HasValue ? (downScroll ? -MathHelper.PiOver2 : MathHelper.PiOver2) : 0;
                DrawPiece(bgTex, Vector2.Zero);
                Texture2D? marker = skinManager!.GetTexture("scorebar-marker");
                bool modernMarker = marker != null;
                Vector2 fillOffset = modernMarker ? new Vector2(12, 12) : new Vector2(5, 16);
                float fill = (float)Math.Clamp(health, 0, 1);
                int fillWidth = (int)(colTex.Width * fill);
                if (fillWidth > 0)
                    DrawPiece(colTex, fillOffset, new Rectangle(0, 0, fillWidth, colTex.Height));
                marker ??= skinManager.GetTexture(health < 0.2 ? "scorebar-kidanger2" : health < 0.5 ? "scorebar-kidanger" : "scorebar-ki");
                if (marker != null)
                {
                    Vector2 logicalFill = skinManager.GetLogicalSize(colTex);
                    Vector2 offset = fillOffset + new Vector2(logicalFill.X * fill, modernMarker ? logicalFill.Y / 2 : 0);
                    DrawPiece(marker, offset - skinManager.GetLogicalSize(marker) / 2);
                }

                void DrawPiece(Texture2D texture, Vector2 offset, Rectangle? source = null)
                {
                    Vector2 logical = skinManager!.GetLogicalSize(texture);
                    Vector2 ratio = logical / new Vector2(texture.Width, texture.Height) * scale;
                    SpriteEffects flip = SpriteEffects.None;
                    if (legacyStage.HasValue)
                    {
                        flip = downScroll ? SpriteEffects.None : SpriteEffects.FlipVertically;
                        offset = downScroll ? new Vector2(offset.Y, -offset.X) : new Vector2(offset.Y + logical.Y, offset.X);
                    }
                    _spriteBatch.Draw(texture, anchor + offset * scale, source, Color.White, rotation, Vector2.Zero, ratio, flip, 0f);
                }
            }
            else
            {
                float hudScale = Math.Clamp(screenHeight / ManiaLayoutEngine.DesignHeight, 0.72f, 1.25f);
                int barWidth = Math.Max(140, (int)MathF.Round(200f * hudScale));
                int barHeight = Math.Max(12, (int)MathF.Round(18f * hudScale));
                int marginX = (int)MathF.Round(20f * hudScale);
                int marginY = (int)MathF.Round(20f * hudScale);
                int x = screenWidth - barWidth - marginX;
                int y = screenHeight - barHeight - marginY;

                var bgRect = new Rectangle(x, y, barWidth, barHeight);
                _spriteBatch.Draw(_pixel, bgRect, new Color(40, 40, 40));

                var healthRect = new Rectangle(x, y, (int)(barWidth * Math.Clamp(health, 0.0, 1.0)), barHeight);
                Color healthColor = health > 0.5 ? Color.Green : (health > 0.2 ? Color.Yellow : Color.Red);
                _spriteBatch.Draw(_pixel, healthRect, healthColor);
            }
        }

        public void Dispose()
        {
            _pixel?.Dispose();
        }
    }
}
