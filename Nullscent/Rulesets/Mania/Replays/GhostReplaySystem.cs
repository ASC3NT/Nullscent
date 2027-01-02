#nullable enable

using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Config;
using Nullscent.Rulesets.Mania.Mods;
using Nullscent.Rulesets.Mania.Objects;
using Nullscent.UI;

namespace Nullscent.Rulesets.Mania.Replays
{
    public readonly record struct GhostSample(
        double TimeMs,
        long Score,
        double Accuracy,
        int Combo,
        int Misses,
        int ActiveKeyMask);

    public sealed record GhostCompatibilityReport(
        bool IsSupported,
        bool IsFullyComparable,
        IReadOnlyList<string> Warnings);

    /// <summary>
    /// Línea de tiempo precalculada y compacta para Ghost Replay (Fase 7C).
    /// Se construye una sola vez antes del gameplay mediante DeterministicManiaSimulator.
    /// Durante gameplay solo ejecuta búsqueda binaria O(log M) con 0 asignaciones en heap
    /// y cero interferencia sobre inputs, juicios, audio o estadísticas del jugador principal.
    /// </summary>
    internal sealed class GhostReplayTimeline
    {
        private readonly GhostSample[] _samples;
        public string PlayerName { get; }
        public int KeyCount { get; }
        public GhostCompatibilityReport Compatibility { get; }
        public int SampleCount => _samples.Length;
        public long EstimatedMemoryBytes => _samples.Length * 40L;

        private GhostReplayTimeline(string playerName, int keyCount, GhostSample[] samples, GhostCompatibilityReport compatibility)
        {
            PlayerName = string.IsNullOrWhiteSpace(playerName) ? "Ghost" : playerName;
            KeyCount = keyCount;
            Compatibility = compatibility;
            _samples = samples;
        }

        public static GhostCompatibilityReport ValidateCompatibility(
            ManiaReplay ghostReplay,
            string beatmapHash,
            int keyCount,
            ManiaGameplayRuleset activeRuleset,
            double activeRate)
        {
            var warnings = new List<string>();
            bool supported = true;

            if (!string.IsNullOrEmpty(ghostReplay.BeatmapHash) && !string.IsNullOrEmpty(beatmapHash) &&
                !string.Equals(ghostReplay.BeatmapHash, beatmapHash, StringComparison.OrdinalIgnoreCase))
            {
                supported = false;
                warnings.Add("El Ghost Replay pertenece a un beatmap diferente.");
            }

            if (ghostReplay.KeyCount > 0 && ghostReplay.KeyCount != keyCount)
            {
                supported = false;
                warnings.Add($"Keycount incompatible: Ghost {ghostReplay.KeyCount}K vs Mapa {keyCount}K.");
            }

            if (!string.IsNullOrWhiteSpace(ghostReplay.Ruleset) &&
                !ghostReplay.Ruleset.Equals(activeRuleset.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"Ruleset distinto: Ghost ({ghostReplay.Ruleset}) vs Actual ({activeRuleset}).");
            }

            if (Math.Abs(ghostReplay.Rate - activeRate) >= 0.02)
            {
                warnings.Add($"Rate distinto: Ghost ({ghostReplay.Rate:0.00}x) vs Actual ({activeRate:0.00}x).");
            }

            return new GhostCompatibilityReport(supported, supported && warnings.Count == 0, warnings);
        }

        public static GhostReplayTimeline? Build(
            ManiaReplay ghostReplay,
            IReadOnlyList<ManiaHitObject> mapObjects,
            string beatmapHash,
            int keyCount,
            double overallDifficulty,
            double hpDrainRate,
            List<ManiaMod> activeMods,
            ManiaGameplayRuleset activeRuleset,
            double activeRate,
            double difficultyMultiplier,
            double sampleStepMs = 100.0)
        {
            var compat = ValidateCompatibility(ghostReplay, beatmapHash, keyCount, activeRuleset, activeRate);
            if (!compat.IsSupported)
                return null;

            var sim = new DeterministicManiaSimulator(
                mapObjects, keyCount, overallDifficulty, hpDrainRate,
                healthDrainEnabled: false, activeMods, activeRuleset, activeRate, difficultyMultiplier, ghostReplay);

            double step = Math.Max(25.0, sampleStepMs);
            double endTime = sim.LastObjectEndTime + 200.0;
            int estCount = Math.Max(8, (int)Math.Ceiling(endTime / step) + 2);
            var list = new List<GhostSample>(estCount);

            list.Add(new GhostSample(0.0, 0, 100.0, 0, 0, 0));
            for (double t = step; t <= endTime; t += step)
            {
                sim.StepTo(t);
                var sp = sim.ScoreProcessor;
                list.Add(new GhostSample(
                    t,
                    sp.Score,
                    sp.TotalJudgements > 0 ? sp.AccuracyPercent : 100.0,
                    sp.Combo,
                    sp.Statistics.GetValueOrDefault(Judgements.HitResult.Miss),
                    sim.PressedMask));
            }

            return new GhostReplayTimeline(ghostReplay.PlayerName, keyCount, list.ToArray(), compat);
        }

        /// <summary>
        /// Muestreo O(log M) sin asignaciones en heap para el hot path de Draw.
        /// </summary>
        public GhostSample SampleAt(double currentTimeMs)
        {
            if (_samples.Length == 0)
                return default;
            if (currentTimeMs <= _samples[0].TimeMs)
                return _samples[0];
            if (currentTimeMs >= _samples[^1].TimeMs)
                return _samples[^1];

            int lo = 0, hi = _samples.Length - 1, best = 0;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_samples[mid].TimeMs <= currentTimeMs)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return _samples[best];
        }
    }

    /// <summary>
    /// Tarjeta HUD compacta para comparar el jugador en vivo frente al Ghost Replay precalculado.
    /// </summary>
    internal static class GhostReplayHud
    {
        public static void Draw(
            UiContext ui,
            SpriteBatch sb,
            GhostReplayTimeline ghost,
            double currentTimeMs,
            long playerScore,
            double playerAccuracy,
            int playerCombo,
            int viewportWidth)
        {
            var g = ghost.SampleAt(currentTimeMs);
            var p = ui.Theme.Colors;
            var font = ui.Font;

            int cardW = 228;
            int cardH = ghost.Compatibility.IsFullyComparable ? 88 : 104;
            var rect = new Rectangle(viewportWidth - cardW - 14, 96, cardW, cardH);

            font.DrawBox(rect, p.Canvas * 0.84f);
            font.DrawBoxBorder(rect, ghost.Compatibility.IsFullyComparable ? p.Outline * 0.75f : p.Error * 0.85f, 1);

            font.SetFontSize(11);
            string title = ghost.Compatibility.IsFullyComparable
                ? $"GHOST · {ghost.PlayerName}"
                : $"GHOST (NO EQUIV.) · {ghost.PlayerName}";
            font.DrawText(font.FitText(title, cardW - 14), new Vector2(rect.X + 8, rect.Y + 6),
                ghost.Compatibility.IsFullyComparable ? p.AccentText : p.Error);

            int y = rect.Y + 24;
            if (!ghost.Compatibility.IsFullyComparable && ghost.Compatibility.Warnings.Count > 0)
            {
                font.SetFontSize(9);
                font.DrawText(font.FitText(ghost.Compatibility.Warnings[0], cardW - 14), new Vector2(rect.X + 8, y - 2), p.Muted);
                y += 14;
            }

            long dScore = playerScore - g.Score;
            double dAcc = playerAccuracy - g.Accuracy;
            int dCombo = playerCombo - g.Combo;

            font.SetFontSize(11);
            font.DrawText($"ΔScore: {dScore:+#,0;-#,0;0}", new Vector2(rect.X + 8, y), dScore >= 0 ? p.AccentText : p.Error);
            font.DrawText($"ΔAcc:   {dAcc:+0.00;-0.00;0.00}%", new Vector2(rect.X + 8, y + 16), dAcc >= 0 ? p.AccentText : p.Error);
            font.DrawText($"ΔCombo: {dCombo:+0;-0;0}x", new Vector2(rect.X + 8, y + 32), dCombo >= 0 ? p.Text : p.Muted);

            // Actividad compacta de columnas del Ghost (sin interferir con el playfield)
            int cols = Math.Clamp(ghost.KeyCount, 1, 10);
            int keyW = Math.Max(8, (cardW - 16 - (cols - 1) * 3) / cols);
            int keyY = rect.Bottom - 12;
            for (int c = 0; c < cols; c++)
            {
                bool active = (g.ActiveKeyMask & (1 << c)) != 0;
                var kr = new Rectangle(rect.X + 8 + c * (keyW + 3), keyY, keyW, 6);
                font.DrawBox(kr, active ? p.Accent : p.Control * 0.7f);
            }
        }
    }
}
