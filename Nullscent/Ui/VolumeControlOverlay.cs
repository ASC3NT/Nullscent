#nullable enable

using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Core;

namespace Nullscent.UI
{
    /// <summary>
    /// Control rápido global de volumen con diseño original de Nullscent:
    /// consola vertical de 3 canales (General, Música, Efectos) acoplada al borde derecho,
    /// con respuesta al cursor, rueda del mouse, arrastre directo y silencio con restauración.
    /// </summary>
    public sealed class VolumeControlOverlay
    {
        public const int ChannelCount = 3;
        public const int ChannelMaster = 0;
        public const int ChannelMusic = 1;
        public const int ChannelHitsound = 2;

        internal const int DockWidth = 196;
        internal const int DockHeight = 228;
        internal const int RightMargin = 14;
        internal const int TabWidth = 14;
        internal const int TabHeight = 58;

        private const double AutoHideSeconds = 2.4;
        private const float StepNormal = 0.05f;
        private const float StepFine = 0.01f;

        private static readonly string[] ChannelShortLabels = { "MST", "MUS", "SFX" };
        private static readonly string[] ChannelTitles = { "General", "Música", "Efectos" };

        private float _visibility;
        private double _holdTimer;
        private int _focusedChannel = ChannelMaster;
        private int _draggingChannel = -1;
        private readonly float[] _savedBeforeMute = { 0.30f, 0.80f, 0.60f };

        private MouseState _prevMouse;
        private KeyboardState _prevKeyboard;
        private bool _hasPrevInput;

        public bool IsVisible => _visibility > 0.01f;
        public bool IsExpanded => _holdTimer > 0.0 || _draggingChannel >= 0;
        public int FocusedChannel => _focusedChannel;

        /// <summary>
        /// Calcula el rectángulo del dock en posición completamente desplegada.
        /// Se centra verticalmente por encima del rincón inferior derecho para no chocar con FPS ni notificaciones.
        /// </summary>
        internal static Rectangle GetDockBounds(int windowWidth, int windowHeight, float visibility = 1f)
        {
            float clamped = Math.Clamp(visibility, 0f, 1f);
            int targetX = Math.Max(8, windowWidth - DockWidth - RightMargin);
            int hiddenX = windowWidth + 10;
            int x = (int)MathF.Round(MathHelper.Lerp(hiddenX, targetX, clamped));
            int y = Math.Clamp((windowHeight - DockHeight) / 2 - 20, 48, Math.Max(48, windowHeight - DockHeight - 96));
            return new Rectangle(x, y, DockWidth, DockHeight);
        }

        /// <summary>
        /// Pestaña discreta en el borde derecho para abrir el mezclador con el cursor sin usar atajos.
        /// </summary>
        internal static Rectangle GetEdgeTabBounds(int windowWidth, int windowHeight)
        {
            var dock = GetDockBounds(windowWidth, windowHeight, 1f);
            int y = dock.Y + (dock.Height - TabHeight) / 2;
            return new Rectangle(Math.Max(0, windowWidth - TabWidth), y, TabWidth, TabHeight);
        }

        internal static Rectangle GetChannelBounds(Rectangle dock, int channel)
        {
            int innerX = dock.X + 10;
            int innerW = dock.Width - 20;
            const int gap = 6;
            int colW = (innerW - gap * (ChannelCount - 1)) / ChannelCount;
            return new Rectangle(innerX + channel * (colW + gap), dock.Y + 30, colW, dock.Height - 58);
        }

        internal static Rectangle GetTrackBounds(Rectangle channelRect)
        {
            int trackW = 14;
            int trackX = channelRect.X + (channelRect.Width - trackW) / 2;
            int top = channelRect.Y + 24;
            int bottom = channelRect.Bottom - 36;
            return new Rectangle(trackX, top, trackW, Math.Max(24, bottom - top));
        }

        internal static Rectangle GetMuteButtonBounds(Rectangle channelRect)
        {
            int btnW = Math.Min(36, channelRect.Width - 6);
            int btnH = 24;
            return new Rectangle(channelRect.X + (channelRect.Width - btnW) / 2, channelRect.Bottom - btnH - 4, btnW, btnH);
        }

        internal static float FractionFromTrackY(Rectangle track, int mouseY)
        {
            if (track.Height <= 1) return 0f;
            float t = (track.Bottom - mouseY) / (float)track.Height;
            return Math.Clamp(MathF.Round(t * 100f) / 100f, 0f, 1f);
        }

        internal static float StepVolume(float current, int direction, bool fine = false)
        {
            float step = fine ? StepFine : StepNormal;
            float next = current + Math.Sign(direction) * step;
            return Math.Clamp(MathF.Round(next * 100f) / 100f, 0f, 1f);
        }

        internal float ToggleMuteValue(int channel, float currentValue)
        {
            int idx = Math.Clamp(channel, 0, ChannelCount - 1);
            if (currentValue > 0.001f)
            {
                _savedBeforeMute[idx] = currentValue;
                return 0f;
            }
            return _savedBeforeMute[idx] > 0.001f ? _savedBeforeMute[idx] : 0.30f;
        }

        private static float GetChannelVolume(int channel) => channel switch
        {
            ChannelMaster => SettingsService.Instance.MasterVolume,
            ChannelMusic => SettingsService.Instance.MusicVolume,
            ChannelHitsound => SettingsService.Instance.HitsoundVolume,
            _ => SettingsService.Instance.MasterVolume
        };

        private static void SetChannelVolume(int channel, float value)
        {
            float clamped = Math.Clamp(value, 0f, 1f);
            switch (channel)
            {
                case ChannelMaster:
                    SettingsService.Instance.MasterVolume = clamped;
                    break;
                case ChannelMusic:
                    SettingsService.Instance.MusicVolume = clamped;
                    break;
                case ChannelHitsound:
                    SettingsService.Instance.HitsoundVolume = clamped;
                    break;
            }
        }

        /// <summary>
        /// Actualiza el overlay y devuelve (capturedPointer, capturedScroll) para evitar fugas de entrada.
        /// </summary>
        public (bool CapturedPointer, bool CapturedScroll) Update(
            double elapsedSeconds,
            MouseState mouse,
            KeyboardState keyboard,
            int windowWidth,
            int windowHeight,
            bool isActive,
            bool allowEdgeTab,
            Action requestDebouncedSave)
        {
            if (!_hasPrevInput)
            {
                _prevMouse = mouse;
                _prevKeyboard = keyboard;
                _hasPrevInput = true;
                return (false, false);
            }

            bool capturedPointer = false;
            bool capturedScroll = false;

            if (!isActive)
            {
                _draggingChannel = -1;
                _prevMouse = mouse;
                _prevKeyboard = keyboard;
                return (false, false);
            }

            bool altDown = keyboard.IsKeyDown(Keys.LeftAlt) || keyboard.IsKeyDown(Keys.RightAlt);
            bool shiftDown = keyboard.IsKeyDown(Keys.LeftShift) || keyboard.IsKeyDown(Keys.RightShift);
            int wheelDelta = mouse.ScrollWheelValue - _prevMouse.ScrollWheelValue;
            bool leftPressed = mouse.LeftButton == ButtonState.Pressed && _prevMouse.LeftButton == ButtonState.Released;
            bool rightPressed = mouse.RightButton == ButtonState.Pressed && _prevMouse.RightButton == ButtonState.Released;

            var dock = GetDockBounds(windowWidth, windowHeight, _visibility);
            bool mouseOverDock = IsVisible && dock.Contains(mouse.Position);
            var edgeTab = GetEdgeTabBounds(windowWidth, windowHeight);
            bool mouseOverEdgeTab = allowEdgeTab && !IsExpanded && edgeTab.Contains(mouse.Position);

            // Actualizar canal enfocado al pasar el cursor por encima
            int hoveredChannel = -1;
            if (mouseOverDock)
            {
                for (int c = 0; c < ChannelCount; c++)
                {
                    if (GetChannelBounds(dock, c).Contains(mouse.Position))
                    {
                        hoveredChannel = c;
                        _focusedChannel = c;
                        break;
                    }
                }
            }

            // 1. Abrir pasando el cursor sobre la pestaña discreta del borde derecho (solo en menús/pausa/settings)
            if (mouseOverEdgeTab)
            {
                _holdTimer = AutoHideSeconds;
                capturedPointer = true;
            }

            // 2. Atajos globales con Alt (funcionan siempre, incluso durante gameplay)
            if (altDown && wheelDelta != 0)
            {
                int targetChannel = hoveredChannel >= 0 ? hoveredChannel : _focusedChannel;
                float updated = StepVolume(GetChannelVolume(targetChannel), wheelDelta, shiftDown);
                SetChannelVolume(targetChannel, updated);
                _holdTimer = AutoHideSeconds;
                requestDebouncedSave();
                capturedScroll = true;
            }

            if (altDown && keyboard.IsKeyDown(Keys.Up) && _prevKeyboard.IsKeyUp(Keys.Up))
            {
                float updated = StepVolume(GetChannelVolume(_focusedChannel), +1, shiftDown);
                SetChannelVolume(_focusedChannel, updated);
                _holdTimer = AutoHideSeconds;
                requestDebouncedSave();
            }
            else if (altDown && keyboard.IsKeyDown(Keys.Down) && _prevKeyboard.IsKeyUp(Keys.Down))
            {
                float updated = StepVolume(GetChannelVolume(_focusedChannel), -1, shiftDown);
                SetChannelVolume(_focusedChannel, updated);
                _holdTimer = AutoHideSeconds;
                requestDebouncedSave();
            }
            else if (altDown && keyboard.IsKeyDown(Keys.M) && _prevKeyboard.IsKeyUp(Keys.M))
            {
                float updated = ToggleMuteValue(_focusedChannel, GetChannelVolume(_focusedChannel));
                SetChannelVolume(_focusedChannel, updated);
                _holdTimer = AutoHideSeconds;
                requestDebouncedSave();
            }

            // 3. Interacción directa con el cursor sobre el dock abierto
            if (mouseOverDock)
            {
                _holdTimer = Math.Max(_holdTimer, 0.85);
                capturedPointer = true;

                if (wheelDelta != 0 && !capturedScroll)
                {
                    int targetChannel = hoveredChannel >= 0 ? hoveredChannel : _focusedChannel;
                    float updated = StepVolume(GetChannelVolume(targetChannel), wheelDelta, shiftDown);
                    SetChannelVolume(targetChannel, updated);
                    _holdTimer = AutoHideSeconds;
                    requestDebouncedSave();
                    capturedScroll = true;
                }

                if (rightPressed && hoveredChannel >= 0)
                {
                    float updated = ToggleMuteValue(hoveredChannel, GetChannelVolume(hoveredChannel));
                    SetChannelVolume(hoveredChannel, updated);
                    _holdTimer = AutoHideSeconds;
                    requestDebouncedSave();
                }

                if (leftPressed && hoveredChannel >= 0)
                {
                    var chRect = GetChannelBounds(dock, hoveredChannel);
                    var muteRect = GetMuteButtonBounds(chRect);
                    var trackRect = GetTrackBounds(chRect);
                    var hitTrack = new Rectangle(chRect.X + 4, trackRect.Y - 6, chRect.Width - 8, trackRect.Height + 12);

                    if (muteRect.Contains(mouse.Position))
                    {
                        float updated = ToggleMuteValue(hoveredChannel, GetChannelVolume(hoveredChannel));
                        SetChannelVolume(hoveredChannel, updated);
                        _holdTimer = AutoHideSeconds;
                        requestDebouncedSave();
                    }
                    else if (hitTrack.Contains(mouse.Position))
                    {
                        _draggingChannel = hoveredChannel;
                        float updated = FractionFromTrackY(trackRect, mouse.Y);
                        SetChannelVolume(hoveredChannel, updated);
                        _holdTimer = AutoHideSeconds;
                    }
                }
            }

            // 4. Arrastre continuo de fader
            if (_draggingChannel >= 0)
            {
                capturedPointer = true;
                if (mouse.LeftButton == ButtonState.Pressed)
                {
                    var chRect = GetChannelBounds(dock, _draggingChannel);
                    var trackRect = GetTrackBounds(chRect);
                    float updated = FractionFromTrackY(trackRect, mouse.Y);
                    SetChannelVolume(_draggingChannel, updated);
                    _holdTimer = AutoHideSeconds;
                }
                else
                {
                    _draggingChannel = -1;
                    requestDebouncedSave();
                }
            }

            // 5. Temporizador y animación suave
            if (_holdTimer > 0.0 && !mouseOverDock && _draggingChannel < 0)
            {
                _holdTimer = Math.Max(0.0, _holdTimer - elapsedSeconds);
            }

            float targetVis = (_holdTimer > 0.0 || _draggingChannel >= 0) ? 1f : 0f;
            float blend = UiTheme.Current.Motion.Blend(UiMotion.Panel, (float)elapsedSeconds);
            _visibility = MathHelper.Lerp(_visibility, targetVis, blend);
            if (MathF.Abs(_visibility - targetVis) < 0.005f)
                _visibility = targetVis;

            _prevMouse = mouse;
            _prevKeyboard = keyboard;
            return (capturedPointer, capturedScroll);
        }

        internal void Draw(UiContext ui, SpriteBatch spriteBatch, int windowWidth, int windowHeight, Point mousePos, bool allowEdgeTab)
        {
            var palette = ui.Theme.Colors;
            var font = ui.Font;

            if (!IsVisible && !allowEdgeTab)
                return;

            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            // Pestaña discreta en el borde derecho cuando está oculto (solo fuera de gameplay activo)
            if (!IsVisible && allowEdgeTab)
            {
                var tab = GetEdgeTabBounds(windowWidth, windowHeight);
                bool hovered = tab.Contains(mousePos);
                font.DrawBox(tab, (hovered ? palette.Hover : palette.Panel) * 0.82f);
                font.DrawBox(new Rectangle(tab.X, tab.Y, 2, tab.Height), palette.Accent * (hovered ? 0.95f : 0.55f));
                // Tres rayitas de ecualizador generadas por código
                int cx = tab.X + 6;
                int cy = tab.Y + tab.Height / 2;
                Color barCol = hovered ? palette.AccentText : palette.Secondary;
                font.DrawBox(new Rectangle(cx, cy - 10, 4, 2), barCol);
                font.DrawBox(new Rectangle(cx - 1, cy - 1, 5, 2), barCol);
                font.DrawBox(new Rectangle(cx, cy + 8, 4, 2), barCol);
                spriteBatch.End();
                return;
            }

            float alpha = Math.Clamp(_visibility * 1.15f, 0f, 1f);
            var dock = GetDockBounds(windowWidth, windowHeight, _visibility);

            // Fondo del mezclador + borde de acento izquierdo
            font.DrawBox(dock, palette.Dialog * (0.96f * alpha));
            font.DrawBoxBorder(dock, palette.Outline * (0.85f * alpha), 1);
            font.DrawBox(new Rectangle(dock.X, dock.Y, 3, dock.Height), palette.Accent * alpha);

            // Encabezado con el nombre del canal enfocado
            ui.Use(UiType.Micro);
            font.DrawText($"VOLUMEN · {ChannelTitles[_focusedChannel].ToUpperInvariant()}",
                new Vector2(dock.X + 10, dock.Y + 8), palette.AccentText * alpha);

            for (int c = 0; c < ChannelCount; c++)
            {
                var chRect = GetChannelBounds(dock, c);
                bool isFocused = c == _focusedChannel;
                bool isHovered = chRect.Contains(mousePos);
                float value = GetChannelVolume(c);
                bool muted = value <= 0.001f;

                Color cardBg = (isFocused || isHovered) ? palette.Panel * (0.92f * alpha) : palette.Canvas * (0.65f * alpha);
                font.DrawBox(chRect, cardBg);
                font.DrawBoxBorder(chRect, (isFocused ? palette.Accent : palette.Outline) * ((isFocused ? 0.9f : 0.45f) * alpha), 1);

                // Porcentaje arriba
                ui.Use(UiType.Micro);
                string pct = muted ? "MUTE" : $"{(int)MathF.Round(value * 100f)}%";
                Color pctColor = muted ? palette.Error : (isFocused ? palette.Text : palette.Secondary);
                font.DrawTextCentered(pct, chRect.Center.X, chRect.Y + 12, pctColor * alpha);

                // Pista vertical segmentada
                var track = GetTrackBounds(chRect);
                font.DrawBox(track, palette.Track * (0.9f * alpha));

                // Marcas sutiles (cada 20%)
                for (int s = 1; s < 5; s++)
                {
                    int tickY = track.Bottom - (int)MathF.Round(track.Height * (s / 5f));
                    font.DrawBox(new Rectangle(track.X + 2, tickY, track.Width - 4, 1), palette.Text * (0.14f * alpha));
                }

                // Relleno activo
                int fillH = (int)MathF.Round(track.Height * value);
                if (fillH > 0)
                {
                    Color fillCol = c == ChannelMaster ? palette.Accent
                        : (isFocused ? palette.Accent : palette.Accent * 0.78f);
                    font.DrawBox(new Rectangle(track.X + 2, track.Bottom - fillH, track.Width - 4, fillH), fillCol * alpha);
                }

                // Cabezal (thumb)
                int thumbY = track.Bottom - fillH - 3;
                thumbY = Math.Clamp(thumbY, track.Y - 2, track.Bottom - 4);
                var thumb = new Rectangle(track.X - 3, thumbY, track.Width + 6, 6);
                font.DrawBox(thumb, (isFocused || _draggingChannel == c ? palette.Text : palette.Secondary) * alpha);

                // Botón inferior de mute + etiqueta
                var muteRect = GetMuteButtonBounds(chRect);
                bool muteHovered = muteRect.Contains(mousePos);
                font.DrawBox(muteRect, (muteHovered ? palette.Hover : palette.Control) * alpha);
                font.DrawBoxBorder(muteRect, (muted ? palette.Error : (muteHovered ? palette.Accent : palette.Outline)) * (0.75f * alpha), 1);

                DrawChannelIcon(font, muteRect, c, muted, (muted ? palette.Error : (isFocused ? palette.AccentText : palette.Text)) * alpha);

                ui.Use(UiType.Micro);
                font.DrawTextCentered(ChannelShortLabels[c], chRect.Center.X, track.Bottom + 7,
                    (isFocused ? palette.Text : palette.Secondary) * (0.85f * alpha), 0.82f);
            }

            // Ayuda compacta al pie
            ui.Use(UiType.Micro);
            font.DrawTextCentered("Rueda · Arrastrar · Der: Mute", dock.Center.X, dock.Bottom - 12,
                palette.Secondary * (0.78f * alpha), 0.80f);

            spriteBatch.End();
        }

        private static void DrawChannelIcon(TrueTypeFontRenderer font, Rectangle bounds, int channel, bool muted, Color color)
        {
            int cx = bounds.Center.X;
            int cy = bounds.Center.Y;

            if (channel == ChannelMaster)
            {
                // Altavoz geométrico + onda
                font.DrawBox(new Rectangle(cx - 7, cy - 3, 4, 6), color);
                font.DrawBox(new Rectangle(cx - 3, cy - 5, 3, 10), color);
                if (!muted)
                {
                    font.DrawBox(new Rectangle(cx + 2, cy - 3, 2, 6), color);
                    font.DrawBox(new Rectangle(cx + 5, cy - 5, 2, 10), color * 0.75f);
                }
            }
            else if (channel == ChannelMusic)
            {
                // Nota musical geométrica (doble corchea)
                font.DrawBox(new Rectangle(cx - 5, cy - 5, 10, 2), color);
                font.DrawBox(new Rectangle(cx - 5, cy - 4, 2, 8), color);
                font.DrawBox(new Rectangle(cx + 3, cy - 4, 2, 8), color);
                font.DrawBox(new Rectangle(cx - 7, cy + 2, 4, 3), color);
                font.DrawBox(new Rectangle(cx + 1, cy + 2, 4, 3), color);
            }
            else
            {
                // Pulso de hitsound (3 barras verticales simétricas)
                font.DrawBox(new Rectangle(cx - 6, cy - 2, 2, 4), color);
                font.DrawBox(new Rectangle(cx - 1, cy - 6, 2, 12), color);
                font.DrawBox(new Rectangle(cx + 4, cy - 3, 2, 6), color);
            }

            if (muted)
            {
                // Tachado horizontal/escalonado
                for (int i = -6; i <= 6; i += 2)
                    font.DrawBox(new Rectangle(cx + i, cy + i / 2, 2, 2), color);
            }
        }
    }
}
