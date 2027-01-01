#nullable enable

using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Config;
using Nullscent.UI;

namespace Nullscent.Rulesets.Mania.UI
{
    public enum PracticeAttemptOutcome
    {
        InProgress,
        Completed,
        Failed,
        ManualRestart,
        AutoRestart,
        Abandoned
    }

    public enum PracticePauseReason
    {
        Voluntary,
        FocusLost,
        SystemInterrupt
    }

    /// <summary>
    /// Acumulador determinista de contadores de práctica por intento y por sesión (Fase 1E).
    /// Diseñado para reutilizarse directamente en la persistencia de Fase 2 (Player Data Foundation).
    /// Garantiza que múltiples frames en estado Paused jamás se cuenten como múltiples pausas.
    /// </summary>
    internal sealed class PracticeSessionCounters
    {
        public Guid SessionId { get; } = Guid.NewGuid();
        public int AttemptNumber { get; private set; }
        public int VoluntaryPauseCount { get; private set; }
        public int FocusLossPauseCount { get; private set; }
        public int SystemInterruptPauseCount { get; private set; }
        public int TotalPauseCount => VoluntaryPauseCount + FocusLossPauseCount + SystemInterruptPauseCount;
        public double AccumulatedPauseMs { get; private set; }
        public double EffectivePracticeMs { get; private set; }
        public double TotalSessionMs { get; private set; }
        public int ManualRestartCount { get; private set; }
        public int AutoRestartCount { get; private set; }
        public int CompletedCount { get; private set; }
        public int FailedCount { get; private set; }
        public int AbandonedCount { get; private set; }
        public int ComboBreaks { get; private set; }
        public PracticeAttemptOutcome CurrentOutcome { get; private set; } = PracticeAttemptOutcome.InProgress;

        private bool _isPaused;
        private int _lastCombo;
        private bool _attemptActive;

        public bool IsPaused => _isPaused;

        public void BeginAttempt()
        {
            AttemptNumber++;
            ComboBreaks = 0;
            _lastCombo = 0;
            _isPaused = false;
            _attemptActive = true;
            CurrentOutcome = PracticeAttemptOutcome.InProgress;
        }

        public void OnPauseEntered(PracticePauseReason reason)
        {
            if (!_attemptActive || _isPaused)
                return;

            _isPaused = true;
            switch (reason)
            {
                case PracticePauseReason.Voluntary:
                    VoluntaryPauseCount++;
                    break;
                case PracticePauseReason.FocusLost:
                    FocusLossPauseCount++;
                    break;
                case PracticePauseReason.SystemInterrupt:
                    SystemInterruptPauseCount++;
                    break;
            }
        }

        public void OnPauseExited()
        {
            _isPaused = false;
        }

        public void RecordFrameTime(double realElapsedMs, bool isActivelyPlaying)
        {
            if (!double.IsFinite(realElapsedMs) || realElapsedMs <= 0.0 || realElapsedMs > 1000.0)
                return;

            TotalSessionMs += realElapsedMs;
            if (_isPaused)
                AccumulatedPauseMs += realElapsedMs;
            else if (_attemptActive && isActivelyPlaying)
                EffectivePracticeMs += realElapsedMs;
        }

        public void ObserveCombo(int currentCombo)
        {
            if (_lastCombo > 0 && currentCombo == 0)
                ComboBreaks++;
            _lastCombo = currentCombo;
        }

        public void EndAttempt(PracticeAttemptOutcome outcome)
        {
            if (!_attemptActive || outcome == PracticeAttemptOutcome.InProgress)
                return;

            _attemptActive = false;
            _isPaused = false;
            CurrentOutcome = outcome;

            switch (outcome)
            {
                case PracticeAttemptOutcome.Completed:
                    CompletedCount++;
                    break;
                case PracticeAttemptOutcome.Failed:
                    FailedCount++;
                    break;
                case PracticeAttemptOutcome.ManualRestart:
                    ManualRestartCount++;
                    break;
                case PracticeAttemptOutcome.AutoRestart:
                    AutoRestartCount++;
                    break;
                case PracticeAttemptOutcome.Abandoned:
                    AbandonedCount++;
                    break;
            }
        }
    }

    /// <summary>
    /// Widget HUD opcional que muestra los contadores de práctica activos (Fase 1E).
    /// </summary>
    internal sealed class PracticeCountersWidget : IHudWidget
    {
        public string Id => "practice-counters";
        public int RenderOrder => 20;

        private int _cAttempt = -1, _cPauses = -1, _cBreaks = -1, _cRem = -1, _cEffSec = -1;
        private string _line1 = string.Empty;
        private string _line2 = string.Empty;

        public bool IsEnabled(GameSettings settings, KeyOverlayInputSource source) =>
            settings.ShowPracticeCounters && source == KeyOverlayInputSource.Player;

        public void Draw(SpriteBatch spriteBatch, Texture2D pixel, TrueTypeFontRenderer font, in GameplayHudSnapshot snapshot, GameSettings settings)
        {
            var c = snapshot.PracticeCounters;
            if (c == null)
                return;

            int judged = snapshot.PerfectCount + snapshot.GreatCount + snapshot.GoodCount +
                         snapshot.OkCount + snapshot.MehCount + snapshot.MissCount;
            int remaining = Math.Max(0, snapshot.TotalObjects - judged);
            int effSec = Math.Max(0, (int)Math.Floor(c.EffectivePracticeMs / 1000.0));

            if (c.AttemptNumber != _cAttempt || c.TotalPauseCount != _cPauses || c.ComboBreaks != _cBreaks ||
                remaining != _cRem || effSec != _cEffSec)
            {
                _cAttempt = c.AttemptNumber;
                _cPauses = c.TotalPauseCount;
                _cBreaks = c.ComboBreaks;
                _cRem = remaining;
                _cEffSec = effSec;
                _line1 = $"Intento #{c.AttemptNumber}  ·  Pausas {c.TotalPauseCount}  ·  Breaks {c.ComboBreaks}";
                _line2 = $"Restantes {remaining}  ·  Práctica {effSec / 60}:{effSec % 60:D2}";
            }

            var palette = UiTheme.Current.Colors;
            float scale = Math.Clamp(snapshot.ScreenHeight / 768f, 0.72f, 1.25f);
            int fontSize = Math.Max(11, (int)MathF.Round(13f * scale));
            int pad = (int)MathF.Round(8f * scale);
            int maxBoxW = Math.Max(180, (int)(snapshot.ScreenWidth * 0.34f));
            int boxW = Math.Min((int)MathF.Round(250f * scale), maxBoxW);
            int boxH = (int)MathF.Round(44f * scale);
            int x = (int)MathF.Round(14f * scale);
            int y = snapshot.ScreenHeight - boxH - (int)MathF.Round(16f * scale);

            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
            var rect = new Rectangle(x, y, boxW, boxH);
            spriteBatch.Draw(pixel, rect, palette.Panel * 0.78f);
            spriteBatch.Draw(pixel, new Rectangle(x, y, boxW, 1), palette.Outline * 0.8f);
            font.SetFontSize(fontSize);
            font.DrawText(_line1, x + pad, y + (int)MathF.Round(6f * scale), palette.Text);
            font.DrawText(_line2, x + pad, y + (int)MathF.Round(23f * scale), palette.Muted);
            spriteBatch.End();
        }
    }
}
