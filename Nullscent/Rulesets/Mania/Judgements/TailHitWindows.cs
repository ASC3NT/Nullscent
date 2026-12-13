#nullable enable

using Nullscent.Config;

namespace Nullscent.Rulesets.Mania.Judgements
{
    /// <summary>
    /// Tail hit windows for Long Notes (1.5x release lenience, matching osu!stable and osu!lazer TailNote).
    /// Inherits the active ruleset (Stable/Lazer), OD, speed multiplier (DT/HT), and difficulty multiplier (HR/EZ).
    /// </summary>
    public class TailHitWindows : ManiaHitWindows
    {
        public const double TAIL_MULTIPLIER = 1.5;

        public TailHitWindows(double overallDifficulty, bool isForCurrentRuleset = true,
            ManiaGameplayRuleset ruleset = ManiaGameplayRuleset.Stable,
            double speedMultiplier = 1.0, double difficultyMultiplier = 1.0)
            : base(overallDifficulty, isForCurrentRuleset, ruleset, speedMultiplier, difficultyMultiplier)
        {
            ApplyTailMultiplier();
        }

        public TailHitWindows(ManiaHitWindows baseWindows)
            : base(baseWindows.OverallDifficulty, baseWindows.IsForCurrentRuleset, baseWindows.Ruleset,
                baseWindows.SpeedMultiplier, baseWindows.DifficultyMultiplier)
        {
            ApplyTailMultiplier();
        }

        private void ApplyTailMultiplier()
        {
            var keys = new[] { HitResult.Perfect, HitResult.Great, HitResult.Good, HitResult.Ok, HitResult.Meh, HitResult.Miss };
            foreach (var key in keys)
            {
                if (_windows.ContainsKey(key))
                    _windows[key] *= TAIL_MULTIPLIER;
            }
        }

        public HitResult JudgeTail(double timeOffsetMs) => JudgeHit(timeOffsetMs);

        public HitResult JudgeTail(int timeOffsetMs) => JudgeHit(timeOffsetMs);
    }
}
