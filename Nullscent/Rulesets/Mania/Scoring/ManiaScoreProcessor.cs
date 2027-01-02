#nullable enable

using Nullscent.Config;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.Rulesets.Mania.Mods;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nullscent.Rulesets.Mania.Scoring
{
    public enum ScoreRank { D, C, B, A, S, SH, X, XH }

    /// <summary>
    /// osu!mania score, accuracy, combo, rank and HP processor supporting both
    /// osu!stable (Classic) and osu!lazer rulesets.
    /// HP formulas match osu!lazer's ManiaHealthProcessor / osu!stable.
    /// </summary>
    public class ManiaScoreProcessor
    {
        private const double ScoreV1MaxScore = 1_000_000.0;
        private const double ScoreV1InitialBonus = 100.0;
        private const int ScoreV1BonusRestoreCombo = 384;

        public long Score { get; private set; }
        public int Combo { get; private set; }
        public int MaxCombo { get; private set; }
        public double Health { get; private set; } = 1.0;
        public int TotalJudgements => Statistics.Values.Sum();
        public Dictionary<HitResult, int> Statistics { get; } = new();
        public ScoreRank Rank => CalculateRank();
        public double AccuracyPercent => CalculateAccuracy() * 100.0;
        public bool HasFailed => _healthDrainEnabled && Health <= 0.0;
        public int TotalHitObjects => _totalHitObjects;
        public ManiaGameplayRuleset Ruleset => _ruleset;
        public double EffectiveHpDrainRate => _effectiveHpDrainRate;

        /// <summary>
        /// True when using osu!mania ScoreV1 (Stable default, not ScoreV2/Lazer).
        /// </summary>
        public bool UsesScoreV1 => _ruleset == ManiaGameplayRuleset.Stable && !_isScoreV2;

        /// <summary>
        /// Current ScoreV1 hidden Bonus value in [0, 100] (starts at 100).
        /// </summary>
        public double Bonus => _bonus;

        /// <summary>
        /// Accumulated floating-point BaseScore component (max 500,000 * ModMultiplier in ScoreV1).
        /// </summary>
        public double BaseScoreAccumulated => _baseScoreAccumulated;

        /// <summary>
        /// Accumulated floating-point BonusScore component (max 500,000 * ModMultiplier in ScoreV1).
        /// </summary>
        public double BonusScoreAccumulated => _bonusScoreAccumulated;

        /// <summary>
        /// Effective mod score multiplier for the active ruleset.
        /// </summary>
        public double EffectiveModMultiplier => _modMultiplier;

        private readonly int _totalHitObjects;
        private readonly double _effectiveHpDrainRate;
        private readonly bool _healthDrainEnabled;
        private readonly ManiaGameplayRuleset _ruleset;
        private readonly bool _isScoreV2;
        private readonly double _modMultiplier;
        private readonly ManiaJudgement _judgement = new();
        private readonly List<ManiaMod> _activeMods;

        private double _bonus = ScoreV1InitialBonus;
        private double _baseScoreAccumulated;
        private double _bonusScoreAccumulated;
        private int _scoreV1Combo;

        public readonly record struct StateSnapshot(
            long Score,
            int Combo,
            int MaxCombo,
            double Health,
            double Bonus,
            double BaseScoreAccumulated,
            double BonusScoreAccumulated,
            int ScoreV1Combo,
            int Perfect,
            int Great,
            int Good,
            int Ok,
            int Meh,
            int Miss);

        public StateSnapshot CaptureState() => new(
            Score,
            Combo,
            MaxCombo,
            Health,
            _bonus,
            _baseScoreAccumulated,
            _bonusScoreAccumulated,
            _scoreV1Combo,
            Statistics.GetValueOrDefault(HitResult.Perfect),
            Statistics.GetValueOrDefault(HitResult.Great),
            Statistics.GetValueOrDefault(HitResult.Good),
            Statistics.GetValueOrDefault(HitResult.Ok),
            Statistics.GetValueOrDefault(HitResult.Meh),
            Statistics.GetValueOrDefault(HitResult.Miss));

        public void RestoreState(in StateSnapshot s)
        {
            Score = s.Score;
            Combo = s.Combo;
            MaxCombo = s.MaxCombo;
            Health = s.Health;
            _bonus = s.Bonus;
            _baseScoreAccumulated = s.BaseScoreAccumulated;
            _bonusScoreAccumulated = s.BonusScoreAccumulated;
            _scoreV1Combo = s.ScoreV1Combo;
            Statistics[HitResult.None] = 0;
            Statistics[HitResult.Perfect] = s.Perfect;
            Statistics[HitResult.Great] = s.Great;
            Statistics[HitResult.Good] = s.Good;
            Statistics[HitResult.Ok] = s.Ok;
            Statistics[HitResult.Meh] = s.Meh;
            Statistics[HitResult.Miss] = s.Miss;
        }

        public void Reset()
        {
            Score = 0;
            Combo = 0;
            MaxCombo = 0;
            Health = 1.0;
            _bonus = ScoreV1InitialBonus;
            _baseScoreAccumulated = 0;
            _bonusScoreAccumulated = 0;
            _scoreV1Combo = 0;
            foreach (HitResult result in Enum.GetValues(typeof(HitResult)))
                Statistics[result] = 0;
        }

        public ManiaScoreProcessor(
            int totalNotes,
            int totalHoldNotes,
            double hpDrainRate,
            bool healthDrainEnabled,
            List<ManiaMod> activeMods,
            bool isScoreV2 = false,
            ManiaGameplayRuleset ruleset = ManiaGameplayRuleset.Stable)
        {
            _activeMods = activeMods ?? new List<ManiaMod>();
            _healthDrainEnabled = healthDrainEnabled;
            _ruleset = ruleset;
            _isScoreV2 = isScoreV2 || ruleset == ManiaGameplayRuleset.Lazer;

            double baseHp = Math.Clamp(double.IsFinite(hpDrainRate) ? hpDrainRate : 5.0, 0.0, 10.0);
            if (_activeMods.Any(m => m is ManiaModEasy))
                baseHp *= 0.5;
            else if (_activeMods.Any(m => m is ManiaModHardRock))
                baseHp = Math.Min(10.0, baseHp * 1.4);
            _effectiveHpDrainRate = baseHp;

            // Stable ScoreV1: each LN is 1 combined scorable object (totalNotes + totalHoldNotes).
            // Lazer / ScoreV2: LN head and tail are judged separately (totalNotes + totalHoldNotes * 2).
            _totalHitObjects = UsesScoreV1
                ? totalNotes + totalHoldNotes
                : totalNotes + (totalHoldNotes * 2);

            _modMultiplier = ComputeModMultiplier(_activeMods, UsesScoreV1);

            foreach (HitResult result in Enum.GetValues(typeof(HitResult)))
                Statistics[result] = 0;

            Console.WriteLine($"[ManiaScoreProcessor] Initialized: {_totalHitObjects} total judgeable objects, Ruleset={_ruleset}, ScoreV1={UsesScoreV1}, ModMult={_modMultiplier:F2}x, HP={_effectiveHpDrainRate:F1}, DrainEnabled={_healthDrainEnabled}");
        }

        /// <summary>
        /// Computes the score multiplier for active mods.
        /// In osu!mania ScoreV1, only EZ (0.5x), NF (0.5x), and HT (0.5x) reduce score;
        /// difficulty-increasing mods (HR, DT, HD, FL) remain 1.0x so max score never exceeds 1,000,000.
        /// </summary>
        internal static double ComputeModMultiplier(IEnumerable<ManiaMod> mods, bool usesScoreV1)
        {
            double multiplier = 1.0;
            if (mods == null) return multiplier;

            if (usesScoreV1)
            {
                foreach (var mod in mods)
                {
                    switch (mod)
                    {
                        case ManiaModEasy:
                        case ManiaModNoFail:
                        case ManiaModRateAdjust ra when ra.SpeedMultiplier < 1.0:
                        case ManiaModHalfTime:
                            multiplier *= 0.5;
                            break;
                    }
                }
                return multiplier;
            }

            foreach (var mod in mods)
                multiplier *= mod.ScoreMultiplier;
            return multiplier;
        }

        /// <summary>
        /// Applies a judgement result to score, combo, accuracy, and health.
        /// </summary>
        public void ApplyResult(HitResult result, bool isHoldPart = false, bool incrementCombo = true)
        {
            if (result == HitResult.None)
                return;

            Statistics[result]++;

            // Update combo: in osu!mania (both Stable and Lazer), only Miss breaks combo.
            if (result != HitResult.Miss)
            {
                if (incrementCombo)
                {
                    Combo++;
                    MaxCombo = Math.Max(MaxCombo, Combo);
                }
            }
            else
            {
                Combo = 0;
            }

            if (UsesScoreV1)
                ApplyScoreV1Step(result);
            else
                Score = CalculateLazerScore();

            double healthChange = ComputeHealthDelta(result, isHoldPart);
            Health = Math.Clamp(Health + healthChange, 0.0, 1.0);
        }

        /// <summary>
        /// Applies a hold break (early release during an LN body): resets combo without adding a Miss
        /// judgement or resetting the ScoreV1 Bonus (the LN will still receive its capped tail judgement).
        /// </summary>
        public void ApplyHoldBreak()
        {
            Combo = 0;
        }

        /// <summary>
        /// Increments combo for an LN hold tick without affecting score, statistics, or health.
        /// </summary>
        public void ApplyHoldComboTicks(int count)
        {
            Combo += count;
            MaxCombo = Math.Max(MaxCombo, Combo);
        }

        private void ApplyScoreV1Step(HitResult result)
        {
            var (hitValue, hitBonusValue, hitBonus, hitPunishment, resetsBonus) = result switch
            {
                HitResult.Perfect => (320.0, 32.0, 2.0, 0.0, false),
                HitResult.Great => (300.0, 32.0, 1.0, 0.0, false),
                HitResult.Good => (200.0, 16.0, 0.0, 8.0, false),
                HitResult.Ok => (100.0, 8.0, 0.0, 24.0, false),
                HitResult.Meh => (50.0, 4.0, 0.0, 44.0, false),
                HitResult.Miss => (0.0, 0.0, 0.0, 0.0, true),
                _ => (0.0, 0.0, 0.0, 0.0, false)
            };

            // Follow the wiki's unconditional Miss reset and update the bonus before scoring.
            // lazer's legacy scoring test also restores after each 384 scored hits. Its
            // counter tracks scoring events, not the visible combo (which includes LN ticks).
            if (resetsBonus)
            {
                _bonus = 0;
                _scoreV1Combo = 0;
            }
            else
            {
                _bonus = _scoreV1Combo != 0 && _scoreV1Combo % ScoreV1BonusRestoreCombo == 0
                    ? ScoreV1InitialBonus
                    : Math.Clamp(_bonus + hitBonus - hitPunishment, 0, ScoreV1InitialBonus);
                _scoreV1Combo++;
            }

            if (_totalHitObjects > 0)
            {
                double scoreMultiplier = ScoreV1MaxScore * 0.5 / _totalHitObjects * _modMultiplier;
                _bonusScoreAccumulated += Math.Sqrt(_bonus) * hitBonusValue * scoreMultiplier / 320.0;
                _baseScoreAccumulated += hitValue * scoreMultiplier / 320.0;
            }

            // Use the documented total rounding, not the historical test's display truncation.
            Score = (long)Math.Round(_baseScoreAccumulated + _bonusScoreAccumulated, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// Exact osu!lazer / osu!stable ManiaHealthProcessor health change per judgement.
        /// </summary>
        internal double ComputeHealthDelta(HitResult result, bool isHoldPart = false)
        {
            double hp = _effectiveHpDrainRate;
            return result switch
            {
                HitResult.Miss => -(hp + 1.0) * (isHoldPart ? 0.00375 : 0.0075),
                HitResult.Meh => -(hp + 1.0) * 0.0016,
                HitResult.Ok => 0.0,
                HitResult.Good => Math.Max(0.0, 0.004 - hp * 0.0004),
                HitResult.Great => Math.Max(0.0, 0.005 - hp * 0.0005),
                HitResult.Perfect => Math.Max(0.0, 0.0055 - hp * 0.0005),
                _ => 0.0
            };
        }

        private long CalculateLazerScore()
        {
            if (_totalHitObjects == 0 || TotalJudgements == 0) return 0;

            double maxPossibleWeight = _totalHitObjects * 320.0;
            double currentWeight = 0.0;

            foreach (var (result, count) in Statistics)
            {
                currentWeight += _judgement.NumericResultFor(result) * count;
            }

            return (long)Math.Round(1_000_000.0 * _modMultiplier * (currentWeight / maxPossibleWeight));
        }

        private double CalculateAccuracy()
        {
            int totalJudgements = TotalJudgements;
            if (totalJudgements == 0) return 1.0;

            double totalWeight = 0.0;

            foreach (var (result, count) in Statistics)
            {
                if (result == HitResult.None) continue;
                double weight = _judgement.AccuracyWeightFor(result, _ruleset);
                totalWeight += weight * count;
            }

            return totalWeight / totalJudgements;
        }

        private ScoreRank CalculateRank()
        {
            double acc = AccuracyPercent;

            bool isSilver = _activeMods != null && _activeMods.Any(m =>
                m.Acronym == "HD" || m.Acronym == "FL" ||
                m.Name == "Hidden" || m.Name == "Flashlight");

            bool anyImperfect =
                Statistics.GetValueOrDefault(HitResult.Good) > 0 ||
                Statistics.GetValueOrDefault(HitResult.Ok) > 0 ||
                Statistics.GetValueOrDefault(HitResult.Meh) > 0 ||
                Statistics.GetValueOrDefault(HitResult.Miss) > 0;

            // Both osu!stable (100% acc with all MAX/300) and osu!lazer (ManiaScoreProcessor.RankFromScore)
            // award SS (X/XH) when all judged objects are Perfect or Great.
            if (TotalJudgements > 0 && !anyImperfect)
                return isSilver ? ScoreRank.XH : ScoreRank.X;

            if (acc >= 95.0) return isSilver ? ScoreRank.SH : ScoreRank.S;
            if (acc >= 90.0) return ScoreRank.A;
            if (acc >= 80.0) return ScoreRank.B;
            if (acc >= 70.0) return ScoreRank.C;
            return ScoreRank.D;
        }
    }
}
