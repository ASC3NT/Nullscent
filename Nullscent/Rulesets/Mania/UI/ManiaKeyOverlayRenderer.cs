#nullable enable

using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Config;
using Nullscent.UI;

namespace Nullscent.Rulesets.Mania.UI
{
    /// <summary>
    /// Renderizador modular del overlay de teclas en gameplay/replays.
    /// Soporta modo Compacto y modo Flujo temporal, KPS instantáneo + pico,
    /// posición configurable (Izquierda/Derecha), escala configurable y 1K–18K sin asignaciones en Draw.
    /// </summary>
    internal sealed class ManiaKeyOverlayRenderer : IDisposable
    {
        private readonly SpriteBatch _spriteBatch;
        private readonly TrueTypeFontRenderer _fontRenderer;
        private readonly Texture2D _pixel;
        private readonly KeyOverlayNormalizedSpan[] _spanScratch = new KeyOverlayNormalizedSpan[KeyOverlayTracker.SpanCapacityPerColumn];
        private bool _disposed;

        public ManiaKeyOverlayRenderer(GraphicsDevice graphicsDevice, SpriteBatch spriteBatch, TrueTypeFontRenderer fontRenderer)
        {
            _spriteBatch = spriteBatch;
            _fontRenderer = fontRenderer;
            _pixel = new Texture2D(graphicsDevice, 1, 1);
            _pixel.SetData(new[] { Color.White });
        }

        public void Draw(
            KeyOverlayTracker tracker,
            GameSettings settings,
            double currentTimeMs,
            int screenWidth,
            int screenHeight,
            Rectangle? stageBounds,
            double rateMultiplier)
        {
            if (_disposed || !KeyOverlayTracker.ShouldRender(settings.KeyOverlayVisibility, tracker.InputSource))
                return;

            var palette = UiTheme.Current.Colors;
            float baseScale = Math.Clamp(screenHeight / 768f, 0.70f, 1.35f) * Math.Clamp(settings.KeyOverlayScale, 0.5f, 1.5f);

            int keyCount = tracker.KeyCount;
            bool isFlow = settings.KeyOverlayStyle == KeyOverlayStyle.Flow;
            bool showKps = settings.KeyOverlayShowKps;
            bool showSourceBadge = tracker.InputSource != KeyOverlayInputSource.Player;

            int gap = Math.Max(3, (int)MathF.Round(4f * baseScale));
            int pad = Math.Max(6, (int)MathF.Round(8f * baseScale));

            // Ajustar ancho de celda si hay muchas columnas (7K/10K+) o pantallas estrechas (4:3 800x600)
            int maxAvailWidth = Math.Max(110, (int)(screenWidth * 0.28f));
            int idealCellW = keyCount <= 4 ? 36 : (keyCount <= 7 ? 30 : 24);
            int cellW = Math.Max(18, (int)MathF.Round(idealCellW * baseScale));
            int rawGroupW = keyCount * cellW + Math.Max(0, keyCount - 1) * gap + pad * 2;
            if (rawGroupW > maxAvailWidth)
            {
                cellW = Math.Max(16, (maxAvailWidth - pad * 2 - Math.Max(0, keyCount - 1) * gap) / Math.Max(1, keyCount));
                rawGroupW = keyCount * cellW + Math.Max(0, keyCount - 1) * gap + pad * 2;
            }

            int cellH = Math.Max(36, (int)MathF.Round(46f * baseScale));
            int flowH = isFlow ? Math.Max(70, (int)MathF.Round(120f * baseScale)) : 0;
            int headerH = (showKps || showSourceBadge) ? Math.Max(22, (int)MathF.Round(24f * baseScale)) : 0;
            int totalW = Math.Max(rawGroupW, showKps ? (int)MathF.Round(132f * baseScale) : rawGroupW);
            int totalH = pad * 2 + headerH + (headerH > 0 ? gap : 0) + flowH + (flowH > 0 ? gap : 0) + cellH;

            int margin = Math.Max(12, (int)MathF.Round(18f * baseScale));
            int anchorX;
            if (settings.KeyOverlayPosition == KeyOverlayPosition.Left)
            {
                anchorX = stageBounds.HasValue
                    ? Math.Max(margin, stageBounds.Value.Left - totalW - margin)
                    : margin;
            }
            else
            {
                anchorX = stageBounds.HasValue
                    ? Math.Min(screenWidth - totalW - margin, stageBounds.Value.Right + margin)
                    : screenWidth - totalW - margin;
            }
            anchorX = Math.Clamp(anchorX, 6, Math.Max(6, screenWidth - totalW - 6));

            // Centrar verticalmente en la zona media-baja para no tapar el HUD superior (Score/Accuracy) ni la barra de salud inferior
            int anchorY = Math.Clamp((int)MathF.Round(screenHeight * 0.52f) - totalH / 2, 110, Math.Max(110, screenHeight - totalH - 64));

            Color accentColor = tracker.InputSource switch
            {
                KeyOverlayInputSource.Autoplay => new Color(110, 200, 255),
                KeyOverlayInputSource.Replay => new Color(195, 140, 255),
                _ => palette.Accent
            };

            Color panelBg = palette.Panel * 0.82f;
            Color panelBorder = palette.Outline * 0.85f;
            Color keyIdleBg = palette.Control * 0.90f;
            Color keyActiveBg = accentColor * 0.92f;
            Color keyTextIdle = palette.Text;
            Color keyTextActive = palette.OnAccent;
            Color countTextIdle = palette.Muted;

            // Ajustar ventana de flujo suavemente con el rate para mantener velocidad visual coherente
            double safeRate = Math.Clamp(rateMultiplier, 0.5, 2.0);
            double flowWindowMs = KeyOverlayTracker.DefaultFlowWindowMs * safeRate;

            _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            // Contenedor principal
            var container = new Rectangle(anchorX, anchorY, totalW, totalH);
            _spriteBatch.Draw(_pixel, container, panelBg);
            DrawBorder(container, panelBorder);

            int cursorY = anchorY + pad;

            // Cabecera KPS + origen (Replay/Auto)
            if (headerH > 0)
            {
                int kpsFont = Math.Max(11, (int)MathF.Round(13f * baseScale));
                _fontRenderer.SetFontSize(kpsFont);
                int textY = cursorY + (headerH - kpsFont) / 2;

                if (showKps)
                {
                    _fontRenderer.DrawText(tracker.GetKpsText(), anchorX + pad, textY, palette.Text);
                    _fontRenderer.DrawTextRight(tracker.GetPeakKpsText(), anchorX + totalW - pad, textY, palette.Muted);
                }
                else if (showSourceBadge)
                {
                    string badge = tracker.InputSource == KeyOverlayInputSource.Autoplay ? "AUTOPLAY" : "REPLAY";
                    _fontRenderer.DrawTextCentered(badge, anchorX + totalW / 2, cursorY + headerH / 2, accentColor);
                }

                cursorY += headerH + gap;
            }

            int keysRowWidth = keyCount * cellW + Math.Max(0, keyCount - 1) * gap;
            int keysStartX = anchorX + (totalW - keysRowWidth) / 2;
            int flowTopY = cursorY;
            int keysTopY = isFlow ? (flowTopY + flowH + gap) : cursorY;

            // 1. Modo Flujo temporal (barras que crecen desde las teclas hacia arriba)
            if (isFlow)
            {
                for (int col = 0; col < keyCount; col++)
                {
                    int colX = keysStartX + col * (cellW + gap);
                    var trackRect = new Rectangle(colX, flowTopY, cellW, flowH);
                    _spriteBatch.Draw(_pixel, trackRect, palette.Canvas * 0.45f);

                    int count = tracker.CopyVisibleSpans(col, currentTimeMs, flowWindowMs, _spanScratch);
                    for (int s = 0; s < count; s++)
                    {
                        var span = _spanScratch[s];
                        int barBottom = flowTopY + flowH - (int)MathF.Round(span.Bottom01 * flowH);
                        int barTop = flowTopY + flowH - (int)MathF.Round(span.Top01 * flowH);
                        int barH = Math.Max(2, barBottom - barTop);
                        int barW = Math.Max(4, cellW - 4);

                        // Desvanecimiento suave cerca del borde superior
                        float fade = Math.Clamp(1.15f - span.Top01 * 0.85f, 0.20f, 1.0f);
                        Color barColor = (span.IsActive ? accentColor : accentColor * 0.78f) * fade;
                        _spriteBatch.Draw(_pixel, new Rectangle(colX + (cellW - barW) / 2, barTop, barW, barH), barColor);
                    }
                }
            }

            // 2. Casillas de teclas (estado presionado/liberado + etiqueta + contador)
            int keyFont = Math.Max(11, (int)MathF.Round((keyCount <= 7 ? 14f : 11f) * baseScale));
            int countFont = Math.Max(9, (int)MathF.Round((keyCount <= 7 ? 11f : 9f) * baseScale));

            for (int col = 0; col < keyCount; col++)
            {
                bool pressed = tracker.IsColumnPressed(col);
                int colX = keysStartX + col * (cellW + gap);
                var keyRect = new Rectangle(colX, keysTopY, cellW, cellH);

                _spriteBatch.Draw(_pixel, keyRect, pressed ? keyActiveBg : keyIdleBg);
                DrawBorder(keyRect, pressed ? accentColor : panelBorder);

                _fontRenderer.SetFontSize(keyFont);
                _fontRenderer.DrawTextCentered(
                    tracker.GetKeyLabel(col),
                    keyRect.Center.X,
                    keyRect.Top + (int)(cellH * 0.34f),
                    pressed ? keyTextActive : keyTextIdle);

                _fontRenderer.SetFontSize(countFont);
                _fontRenderer.DrawTextCentered(
                    tracker.GetColumnCountText(col),
                    keyRect.Center.X,
                    keyRect.Top + (int)(cellH * 0.74f),
                    pressed ? keyTextActive : countTextIdle);
            }

            // Badge compacto de origen bajo la cabecera si KPS también está visible
            if (showKps && showSourceBadge)
            {
                int badgeFont = Math.Max(9, (int)MathF.Round(10f * baseScale));
                _fontRenderer.SetFontSize(badgeFont);
                string badge = tracker.InputSource == KeyOverlayInputSource.Autoplay ? "AUTO" : "REPLAY";
                _fontRenderer.DrawTextCentered(badge, anchorX + totalW / 2, anchorY - badgeFont - 2, accentColor);
            }

            _spriteBatch.End();
        }

        private void DrawBorder(Rectangle r, Color color)
        {
            _spriteBatch.Draw(_pixel, new Rectangle(r.Left, r.Top, r.Width, 1), color);
            _spriteBatch.Draw(_pixel, new Rectangle(r.Left, r.Bottom - 1, r.Width, 1), color);
            _spriteBatch.Draw(_pixel, new Rectangle(r.Left, r.Top, 1, r.Height), color);
            _spriteBatch.Draw(_pixel, new Rectangle(r.Right - 1, r.Top, 1, r.Height), color);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _pixel.Dispose();
        }
    }
}
