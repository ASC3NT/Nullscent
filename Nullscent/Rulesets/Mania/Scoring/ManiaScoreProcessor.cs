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

        private readonly int _totalHitObjects;
        private readonly double _effectiveHpDrainRate;
        private readonly bool _healthDrainEnabled;
        private readonly ManiaGameplayRuleset _ruleset;
        private readonly ManiaJudgement _judgement = new();
        private readonly List<ManiaMod> _activeMods;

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

            double baseHp = Math.Clamp(double.IsFinite(hpDrainRate) ? hpDrainRate : 5.0, 0.0, 10.0);
            if (_activeMods.Any(m => m is ManiaModEasy))
                baseHp *= 0.5;
            else if (_activeMods.Any(m => m is ManiaModHardRock))
                baseHp = Math.Min(10.0, baseHp * 1.4);
            _effectiveHpDrainRate = baseHp;

            // Head and tail are judged separately for LongNotes
            _totalHitObjects = isScoreV2
                ? totalNotes + (totalHoldNotes * 2)
                : totalNotes + totalHoldNotes;

            foreach (HitResult result in Enum.GetValues(typeof(HitResult)))
                Statistics[result] = 0;

            Console.WriteLine($"[ManiaScoreProcessor] Initialized: {_totalHitObjects} total judgeable objects, Ruleset={_ruleset}, HP={_effectiveHpDrainRate:F1}, DrainEnabled={_healthDrainEnabled}");
        }

        /// <summary>
        /// Applies a judgement result to score, combo, accuracy, and health.
        /// </summary>
        public void ApplyResult(HitResult result, bool isHoldPart = false)
        {
            Statistics[result]++;

            // Update combo: in osu!mania (both Stable and Lazer), only Miss breaks combo.
            if (result != HitResult.None && result != HitResult.Miss)
            {
                Combo++;
                MaxCombo = Math.Max(MaxCombo, Combo);
            }
            else if (result == HitResult.Miss)
            {
                Combo = 0;
            }

            Score = CalculateCurrentScore();

            double healthChange = ComputeHealthDelta(result, isHoldPart);
            Health = Math.Clamp(Health + healthChange, 0.0, 1.0);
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

        private long CalculateCurrentScore()
        {
            if (_totalHitObjects == 0 || TotalJudgements == 0) return 0;

            double maxPossibleWeight = _totalHitObjects * 320.0;
            double currentWeight = 0.0;

            foreach (var (result, count) in Statistics)
            {
                currentWeight += _judgement.NumericResultFor(result) * count;
            }

            double modMultiplier = 1.0;
            if (_activeMods != null)
            {
                foreach (var mod in _activeMods)
                {
                    modMultiplier *= mod.ScoreMultiplier;
                }
            }

            return (long)Math.Round(1_000_000.0 * modMultiplier * (currentWeight / maxPossibleWeight));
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
