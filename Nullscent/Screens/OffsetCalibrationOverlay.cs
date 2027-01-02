#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Audio;
using Nullscent.Core;
using Nullscent.Core.Practice;
using Nullscent.UI;
using System;
using System.Diagnostics;

namespace Nullscent.Screens
{
    /// <summary>
    /// Pantalla interactiva de ayuda y calibración de Offset Global de Audio.
    /// Reutiliza HitSoundPlayer (BASS) para que la latencia medida sea fiel al audio real del cliente.
    /// </summary>
    internal sealed class OffsetCalibrationOverlay
    {
        private readonly Game1 _game;
        private readonly OffsetCalibrationEngine _engine = new();
        private readonly Stopwatch _clock = new();
        private readonly double[] _recentErrorsScratch = new double[OffsetCalibrationEngine.MaxStoredSamples];

        private bool _isOpen;
        private bool _isRunning;
        private bool _showVisualGuide;
        private bool _wasMusicPlayingBeforeOpen;
        private double _clockOffsetMs;
        private double _lastTapFlashSeconds;
        private OffsetTapResult _lastTapResult;
        private bool _hasLastTap;
        private int _bpmIndex = 1; // 0=100, 1=120, 2=140
        private static readonly double[] BpmOptions = { 100.0, 120.0, 140.0 };

        private KeyboardState _prevKey;
        private MouseState _prevMouse;

        // Geometría de botones compartida entre Update y Draw
        private Rectangle _panelRect;
        private Rectangle _closeBtn;
        private Rectangle _toggleRunBtn;
        private Rectangle _applyBtn;
        private Rectangle _resetBtn;
        private Rectangle _visualModeBtn;
        private Rectangle _bpmBtn;
        private Rectangle _minus5Btn;
        private Rectangle _minus1Btn;
        private Rectangle _zeroBtn;
        private Rectangle _plus1Btn;
        private Rectangle _plus5Btn;
        private Rectangle _tapAreaRect;

        private static readonly Keys[] TapKeys =
        {
            Keys.Space, Keys.Z, Keys.X, Keys.D, Keys.F, Keys.J, Keys.K, Keys.OemPeriod, Keys.OemComma
        };

        public bool IsOpen => _isOpen;

        public OffsetCalibrationOverlay(Game1 game)
        {
            _game = game;
        }

        public void Open()
        {
            if (_isOpen) return;
            _isOpen = true;
            _engine.CurrentOffsetMs = SettingsService.Instance.GlobalOffsetMs;
            _engine.Bpm = BpmOptions[_bpmIndex];
            _engine.ResetSamples();
            _engine.ResetBeatTracker();
            _hasLastTap = false;
            _lastTapFlashSeconds = 0;
            _showVisualGuide = false; // Solo oído por defecto (recomendado)

            // Pausar música de fondo para escuchar el pulso limpiamente
            _wasMusicPlayingBeforeOpen = _game.AudioEngine?.IsPlaying == true;
            if (_wasMusicPlayingBeforeOpen)
                _game.AudioEngine?.Pause();

            StartPulse();
            _prevKey = Keyboard.GetState();
            _prevMouse = _game.GetUiMouseState();
        }

        public void Close()
        {
            if (!_isOpen) return;
            _isOpen = false;
            _isRunning = false;
            _clock.Stop();

            if (_wasMusicPlayingBeforeOpen)
            {
                _wasMusicPlayingBeforeOpen = false;
                _game.AudioEngine?.Play();
            }
        }

        private void StartPulse()
        {
            _clockOffsetMs = 0;
            _clock.Restart();
            _engine.ResetBeatTracker();
            _isRunning = true;
        }

        private void TogglePulse()
        {
            if (_isRunning)
            {
                _clockOffsetMs = CurrentAudioClockMs();
                _clock.Stop();
                _isRunning = false;
            }
            else
            {
                _clock.Restart();
                _isRunning = true;
            }
        }

        private double CurrentAudioClockMs()
        {
            return _isRunning ? _clockOffsetMs + _clock.Elapsed.TotalMilliseconds : _clockOffsetMs;
        }

        private void ComputeLayout(int w, int h)
        {
            int pw = Math.Clamp((int)(w * 0.82f), 680, 920);
            int ph = Math.Clamp((int)(h * 0.84f), 500, 640);
            pw = Math.Min(pw, w - 24);
            ph = Math.Min(ph, h - 24);
            int px = (w - pw) / 2;
            int py = (h - ph) / 2;
            _panelRect = new Rectangle(px, py, pw, ph);

            _closeBtn = new Rectangle(px + pw - 116, py + 16, 100, 30);

            int pad = 22;
            int innerW = pw - pad * 2;
            int barTop = py + 104;
            int tapH = Math.Clamp((int)(ph * 0.24f), 112, 152);
            _tapAreaRect = new Rectangle(px + pad, barTop, innerW, tapH);

            int controlsY = py + ph - 146;
            int gap = 8;
            int btnH = 34;
            int btnW = (innerW - gap * 4) / 5;
            _toggleRunBtn = new Rectangle(px + pad, controlsY, btnW, btnH);
            _applyBtn = new Rectangle(_toggleRunBtn.Right + gap, controlsY, btnW, btnH);
            _resetBtn = new Rectangle(_applyBtn.Right + gap, controlsY, btnW, btnH);
            _visualModeBtn = new Rectangle(_resetBtn.Right + gap, controlsY, btnW, btnH);
            _bpmBtn = new Rectangle(_visualModeBtn.Right + gap, controlsY, innerW - (btnW + gap) * 4, btnH);

            int fineY = controlsY + btnH + 10;
            int fineH = 30;
            int fineW = (innerW - gap * 4) / 5;
            _minus5Btn = new Rectangle(px + pad, fineY, fineW, fineH);
            _minus1Btn = new Rectangle(_minus5Btn.Right + gap, fineY, fineW, fineH);
            _zeroBtn = new Rectangle(_minus1Btn.Right + gap, fineY, fineW, fineH);
            _plus1Btn = new Rectangle(_zeroBtn.Right + gap, fineY, fineW, fineH);
            _plus5Btn = new Rectangle(_plus1Btn.Right + gap, fineY, innerW - (fineW + gap) * 4, fineH);
        }

        public void Update(GameTime gameTime)
        {
            if (!_isOpen) return;

            ComputeLayout(_game.WindowWidth, _game.WindowHeight);

            double dt = gameTime.ElapsedGameTime.TotalSeconds;
            if (_lastTapFlashSeconds > 0) _lastTapFlashSeconds = Math.Max(0, _lastTapFlashSeconds - dt);

            double nowMs = CurrentAudioClockMs();
            if (_isRunning)
            {
                int beatIdx = _engine.PollBeatSound(nowMs);
                if (beatIdx >= 0)
                {
                    var kind = (beatIdx % 4) == 0 ? MetronomeTickKind.Accent : MetronomeTickKind.Beat;
                    float vol = Math.Clamp(_game.Settings.MasterVolume * Math.Max(0.45f, _game.Settings.HitsoundVolume), 0.15f, 1.0f);
                    _game.HitSoundPlayer?.PlayMetronomeTick(MetronomeSoundStyle.Click, kind, vol);
                }
            }

            var key = Keyboard.GetState();
            var mouse = _game.GetUiMouseState();
            bool leftClick = mouse.LeftButton == ButtonState.Pressed && _prevMouse.LeftButton == ButtonState.Released;

            bool Pressed(Keys k) => key.IsKeyDown(k) && _prevKey.IsKeyUp(k);

            if (Pressed(Keys.Escape))
            {
                Close();
                _prevKey = key;
                _prevMouse = mouse;
                return;
            }

            if (Pressed(Keys.P))
                TogglePulse();
            else if (Pressed(Keys.R))
            {
                _engine.ResetSamples();
                _hasLastTap = false;
            }
            else if (Pressed(Keys.Left))
                ApplyOffsetDelta(-1);
            else if (Pressed(Keys.Right))
                ApplyOffsetDelta(1);

            // Detección de golpe por teclado (cualquier tecla de juego o Espacio)
            if (_isRunning)
            {
                for (int i = 0; i < TapKeys.Length; i++)
                {
                    if (Pressed(TapKeys[i]))
                    {
                        RegisterTap(nowMs);
                        break;
                    }
                }
            }

            if (leftClick)
            {
                Point p = mouse.Position;
                if (_closeBtn.Contains(p) || !_panelRect.Contains(p))
                {
                    Close();
                }
                else if (_toggleRunBtn.Contains(p))
                {
                    TogglePulse();
                }
                else if (_applyBtn.Contains(p))
                {
                    var snap = _engine.GetSnapshot();
                    if (snap.HasReliableSuggestion)
                        SetGlobalOffset(snap.SuggestedOffsetMs, resetSamples: true, notify: true);
                }
                else if (_resetBtn.Contains(p))
                {
                    _engine.ResetSamples();
                    _hasLastTap = false;
                }
                else if (_visualModeBtn.Contains(p))
                {
                    _showVisualGuide = !_showVisualGuide;
                }
                else if (_bpmBtn.Contains(p))
                {
                    _bpmIndex = (_bpmIndex + 1) % BpmOptions.Length;
                    _engine.Bpm = BpmOptions[_bpmIndex];
                    _engine.ResetSamples();
                    _hasLastTap = false;
                    if (_isRunning) StartPulse();
                }
                else if (_minus5Btn.Contains(p)) ApplyOffsetDelta(-5);
                else if (_minus1Btn.Contains(p)) ApplyOffsetDelta(-1);
                else if (_zeroBtn.Contains(p)) SetGlobalOffset(0, resetSamples: true, notify: true);
                else if (_plus1Btn.Contains(p)) ApplyOffsetDelta(1);
                else if (_plus5Btn.Contains(p)) ApplyOffsetDelta(5);
                else if (_tapAreaRect.Contains(p) && _isRunning)
                {
                    RegisterTap(nowMs);
                }
            }

            _prevKey = key;
            _prevMouse = mouse;
        }

        private void RegisterTap(double nowMs)
        {
            _lastTapResult = _engine.RecordTap(nowMs);
            _hasLastTap = true;
            _lastTapFlashSeconds = 0.22;
        }

        private void ApplyOffsetDelta(int deltaMs)
        {
            SetGlobalOffset(_engine.CurrentOffsetMs + deltaMs, resetSamples: true, notify: false);
        }

        private void SetGlobalOffset(int newOffsetMs, bool resetSamples, bool notify)
        {
            int clamped = Math.Clamp(newOffsetMs, OffsetCalibrationEngine.MinOffsetMs, OffsetCalibrationEngine.MaxOffsetMs);
            _engine.CurrentOffsetMs = clamped;
            SettingsService.Instance.GlobalOffsetMs = clamped;
            _game.Settings.Save();
            if (resetSamples)
            {
                _engine.ResetSamples();
                _hasLastTap = false;
            }
            if (notify)
                _game.Notify($"Offset global actualizado a {clamped:+#;-#;0} ms. Sigue golpeando para verificar.");
        }

        public void Draw(SpriteBatch spriteBatch)
        {
            if (!_isOpen) return;

            var ui = _game.Ui;
            var p = ui.Theme.Colors;
            var font = ui.Font;
            if (font == null) return;

            int vw = _game.WindowWidth;
            int vh = _game.WindowHeight;
            ComputeLayout(vw, vh);
            var mousePos = _game.GetUiMouseState().Position;

            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            // Fondo oscurecido modal
            font.DrawBox(new Rectangle(0, 0, vw, vh), Color.Black * 0.72f);

            // Panel principal
            font.DrawBox(_panelRect, p.Canvas * 0.98f);
            font.DrawBoxBorder(_panelRect, p.Accent * 0.55f, 2);

            int pad = 22;
            int px = _panelRect.X;
            int py = _panelRect.Y;

            // Encabezado
            font.SetFontSize(22);
            font.DrawText("CALIBRACIÓN DE OFFSET", new Vector2(px + pad, py + 16), p.AccentText);
            font.SetFontSize(12);
            font.DrawText(
                _showVisualGuide
                    ? "Modo guía visual + audio: verifica que el pulso y el sonido coincidan."
                    : "Modo solo oído (recomendado): escucha el pulso y golpea sin guiarte por la vista.",
                new Vector2(px + pad, py + 46), p.Muted);

            DrawButton(font, p, _closeBtn, "Cerrar (Esc)", _closeBtn.Contains(mousePos), false);

            // Área interactiva de golpeo + barra de error
            var snap = _engine.GetSnapshot();
            font.DrawBox(_tapAreaRect, p.Panel * 0.92f);
            Color borderColor = _lastTapFlashSeconds > 0
                ? Color.Lerp(p.Outline, p.Accent, (float)(_lastTapFlashSeconds / 0.22))
                : p.Outline;
            font.DrawBoxBorder(_tapAreaRect, borderColor, 1);

            // Indicador de pulso visual (solo si el usuario activa la guía visual)
            if (_showVisualGuide && _isRunning)
            {
                double phase = _engine.GetBeatPhase(CurrentAudioClockMs());
                float pulse = (float)Math.Max(0, 1.0 - phase * 4.0);
                int r = (int)(12 + pulse * 10);
                var dot = new Rectangle(_tapAreaRect.X + 20, _tapAreaRect.Y + 18, r, r);
                font.DrawBox(dot, Color.Lerp(p.Muted * 0.4f, p.Accent, pulse));
            }
            else if (_isRunning)
            {
                font.SetFontSize(11);
                font.DrawText("PULSO ACTIVO (ESCUCHA)", new Vector2(_tapAreaRect.X + 14, _tapAreaRect.Y + 12), p.Muted);
            }

            // Texto del último golpe
            string tapLabel = !_hasLastTap
                ? "Pulsa ESPACIO (o Z/X/D/F/J/K) al ritmo del metrónomo"
                : _lastTapResult.IsOutlier
                    ? $"Golpe descartado ({_lastTapResult.SignedErrorMs:+0;-0;0} ms — fuera de rango)"
                    : _lastTapResult.IsWarmup
                        ? $"Calentamiento ({_lastTapResult.SignedErrorMs:+0.0;-0.0;0.0} ms) · Faltan {snap.WarmupRemaining} para medir"
                        : $"Último golpe: {_lastTapResult.SignedErrorMs:+0.0;-0.0;0.0} ms  ({(_lastTapResult.SignedErrorMs > 3 ? "Tarde" : _lastTapResult.SignedErrorMs < -3 ? "Temprano" : "En punto")})";
            font.SetFontSize(14);
            var tapSize = font.MeasureText(tapLabel);
            font.DrawText(tapLabel, new Vector2(_tapAreaRect.Center.X - tapSize.X * 0.5f, _tapAreaRect.Y + 16), p.Text);

            // Barra de error (-100 ms .. 0 ms .. +100 ms)
            int barMargin = 36;
            int barW = _tapAreaRect.Width - barMargin * 2;
            int barH = 18;
            var barRect = new Rectangle(_tapAreaRect.X + barMargin, _tapAreaRect.Y + _tapAreaRect.Height / 2 + 2, barW, barH);
            font.DrawBox(barRect, p.Control);
            // Zona central aceptable (±15 ms)
            int okHalfW = (int)(barW * (15.0 / 200.0));
            font.DrawBox(new Rectangle(barRect.Center.X - okHalfW, barRect.Y, okHalfW * 2, barH), p.Accent * 0.24f);
            // Línea central 0 ms
            font.DrawBox(new Rectangle(barRect.Center.X - 1, barRect.Y - 4, 2, barH + 8), p.Text * 0.85f);

            // Dibujar muestras recientes (0 alloc)
            int recentCount = _engine.CopyRecentErrors(_recentErrorsScratch);
            for (int i = 0; i < recentCount; i++)
            {
                double err = Math.Clamp(_recentErrorsScratch[i], -100.0, 100.0);
                float t = (float)((err + 100.0) / 200.0);
                int mx = barRect.X + (int)(t * barRect.Width);
                float alpha = 0.25f + 0.70f * ((float)(i + 1) / Math.Max(1, recentCount));
                Color dotCol = Math.Abs(err) <= 15.0 ? p.Accent : (Math.Abs(err) <= 45.0 ? p.Warning : p.Error);
                font.DrawBox(new Rectangle(mx - 2, barRect.Y + 2, 4, barH - 4), dotCol * alpha);
            }

            // Marcador de mediana
            if (snap.ValidSamples > 0)
            {
                double medClamped = Math.Clamp(snap.MedianErrorMs, -100.0, 100.0);
                int medX = barRect.X + (int)(((medClamped + 100.0) / 200.0) * barRect.Width);
                font.DrawBox(new Rectangle(medX - 2, barRect.Y - 6, 4, barH + 12), p.AccentText);
            }

            font.SetFontSize(11);
            font.DrawText("-100 ms (Temprano)", new Vector2(barRect.X, barRect.Bottom + 6), p.Muted);
            var zeroLbl = font.MeasureText("0 ms");
            font.DrawText("0 ms", new Vector2(barRect.Center.X - zeroLbl.X * 0.5f, barRect.Bottom + 6), p.Text * 0.8f);
            var lateLbl = font.MeasureText("+100 ms (Tarde)");
            font.DrawText("+100 ms (Tarde)", new Vector2(barRect.Right - lateLbl.X, barRect.Bottom + 6), p.Muted);

            // Tarjetas de estadísticas
            int cardsY = _tapAreaRect.Bottom + 14;
            int cardGap = 10;
            int cardW = (_tapAreaRect.Width - cardGap * 3) / 4;
            int cardH = 66;
            DrawStatCard(font, p, new Rectangle(px + pad, cardsY, cardW, cardH),
                "OFFSET ACTUAL", $"{snap.CurrentOffsetMs:+#;-#;0} ms", "Aplicado ahora");
            DrawStatCard(font, p, new Rectangle(px + pad + (cardW + cardGap), cardsY, cardW, cardH),
                "SUGERENCIA", snap.HasReliableSuggestion ? $"{snap.SuggestedOffsetMs:+#;-#;0} ms" : "Midiendo...",
                snap.HasReliableSuggestion ? "Basado en mediana" : $"Mín. {OffsetCalibrationEngine.MinReliableSamples} golpes");
            DrawStatCard(font, p, new Rectangle(px + pad + (cardW + cardGap) * 2, cardsY, cardW, cardH),
                "ERROR MEDIANO", snap.ValidSamples > 0 ? $"{snap.MedianErrorMs:+0.0;-0.0;0.0} ms" : "—",
                snap.ValidSamples > 0 ? $"Media {snap.MeanErrorMs:+0.0;-0.0;0.0} ms" : "Sin datos");
            DrawStatCard(font, p, new Rectangle(px + pad + (cardW + cardGap) * 3, cardsY, _tapAreaRect.Width - (cardW + cardGap) * 3, cardH),
                "MUESTRAS / UR", $"{snap.ValidSamples} / {snap.RecommendedSamples}",
                snap.ValidSamples > 1 ? $"UR {snap.UnstableRate:F0} · {snap.ConsistencyLabel}" : snap.ConsistencyLabel);

            // Diagnóstico en lenguaje sencillo
            int diagY = cardsY + cardH + 12;
            int diagH = Math.Max(46, _toggleRunBtn.Y - diagY - 12);
            var diagRect = new Rectangle(px + pad, diagY, _tapAreaRect.Width, diagH);
            font.DrawBox(diagRect, p.Accent * 0.12f);
            font.DrawBoxBorder(diagRect, p.Accent * 0.40f, 1);
            font.SetFontSize(13);
            font.DrawText(font.FitText(snap.GuidanceMessage, diagRect.Width - 20), new Vector2(diagRect.X + 10, diagRect.Y + 8), p.Text);
            font.SetFontSize(11);
            font.DrawText(
                font.FitText("Tip: si aplicas la sugerencia, sigue golpeando 8–16 veces para comprobar que el error quede cerca de 0 ms.", diagRect.Width - 20),
                new Vector2(diagRect.X + 10, diagRect.Y + 27), p.Muted);

            // Botones principales
            DrawButton(font, p, _toggleRunBtn, _isRunning ? "Pausar (P)" : "Iniciar (P)", _toggleRunBtn.Contains(mousePos), false);
            DrawButton(font, p, _applyBtn,
                snap.HasReliableSuggestion ? $"Aplicar {snap.SuggestedOffsetMs:+#;-#;0}ms" : "Aplicar",
                _applyBtn.Contains(mousePos), snap.HasReliableSuggestion);
            DrawButton(font, p, _resetBtn, "Reiniciar (R)", _resetBtn.Contains(mousePos), false);
            DrawButton(font, p, _visualModeBtn, _showVisualGuide ? "Guía visual: Sí" : "Solo oído", _visualModeBtn.Contains(mousePos), false);
            DrawButton(font, p, _bpmBtn, $"Pulso: {_engine.Bpm:F0} BPM", _bpmBtn.Contains(mousePos), false);

            // Botones de ajuste fino manual
            DrawButton(font, p, _minus5Btn, "-5 ms", _minus5Btn.Contains(mousePos), false);
            DrawButton(font, p, _minus1Btn, "-1 ms (←)", _minus1Btn.Contains(mousePos), false);
            DrawButton(font, p, _zeroBtn, "Restablecer 0 ms", _zeroBtn.Contains(mousePos), false);
            DrawButton(font, p, _plus1Btn, "+1 ms (→)", _plus1Btn.Contains(mousePos), false);
            DrawButton(font, p, _plus5Btn, "+5 ms", _plus5Btn.Contains(mousePos), false);

            // Guía rápida de 3 pasos
            font.SetFontSize(11);
            font.DrawText(
                font.FitText("1. Escucha el pulso · 2. Golpea ESPACIO 16 veces al ritmo · 3. Pulsa Aplicar y verifica que el error quede cerca de 0 ms", _tapAreaRect.Width),
                new Vector2(px + pad, _panelRect.Bottom - 26), p.Muted);

            spriteBatch.End();
        }

        private static void DrawStatCard(TrueTypeFontRenderer font, UiPalette p,
            Rectangle rect, string title, string value, string sub)
        {
            font.DrawBox(rect, p.Panel * 0.85f);
            font.DrawBoxBorder(rect, p.Outline, 1);
            font.SetFontSize(10);
            font.DrawText(title, new Vector2(rect.X + 10, rect.Y + 7), p.Muted);
            font.SetFontSize(17);
            font.DrawText(font.FitText(value, rect.Width - 16), new Vector2(rect.X + 10, rect.Y + 23), p.AccentText);
            font.SetFontSize(10);
            font.DrawText(font.FitText(sub, rect.Width - 16), new Vector2(rect.X + 10, rect.Y + 46), p.Muted);
        }

        private static void DrawButton(TrueTypeFontRenderer font, UiPalette p,
            Rectangle rect, string label, bool hovered, bool primary)
        {
            Color bg = primary
                ? (hovered ? Color.Lerp(p.Accent, Color.White, 0.12f) : p.Accent)
                : (hovered ? Color.Lerp(p.Control, Color.White, 0.12f) : p.Control);
            Color fg = primary ? p.OnAccent : p.Text;
            font.DrawBox(rect, bg);
            font.DrawBoxBorder(rect, primary ? p.Accent : (hovered ? p.Accent : p.Outline), 1);
            font.SetFontSize(12);
            string fitted = font.FitText(label, Math.Max(20, rect.Width - 10));
            var sz = font.MeasureText(fitted);
            font.DrawText(fitted, new Vector2(rect.Center.X - sz.X * 0.5f, rect.Center.Y - sz.Y * 0.5f), fg);
        }
    }
}
