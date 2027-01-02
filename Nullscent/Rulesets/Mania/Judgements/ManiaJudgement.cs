#nullable enable

using System;
using System.Collections.Generic;
using Nullscent.Config;

namespace Nullscent.Rulesets.Mania.Judgements
{
    /// <summary>
    /// Hit result enum matching osu!mania's judgement system.
    /// https://osu.ppy.sh/wiki/en/Gameplay/Judgement/osu%21mania
    /// </summary>
    public enum HitResult
    {
        None,
        Miss,
        Meh,
        Ok,
        Good,
        Great,
        Perfect
    }

    /// <summary>
    /// Mania judgement definitions matching osu!mania exactly.
    /// Score values, accuracy weights, and health changes.
    /// </summary>
    public class ManiaJudgement
    {
        public virtual string ResultText(HitResult result)
        {
            return result switch
            {
                HitResult.Perfect => "Perfect",
                HitResult.Great => "Great",
                HitResult.Good => "Good",
                HitResult.Ok => "Ok",
                HitResult.Meh => "Meh",
                HitResult.Miss => "Miss",
                _ => ""
            };
        }

        /// <summary>
        /// Returns the numeric score value for each judgement.
        /// PERFECT: 320, GREAT: 300, GOOD: 200, OK: 100, MEH: 50, MISS: 0
        /// </summary>
        public virtual int NumericResultFor(HitResult result)
        {
            return result switch
            {
                HitResult.Perfect => 320,
                HitResult.Great => 300,
                HitResult.Good => 200,
                HitResult.Ok => 100,
                HitResult.Meh => 50,
                HitResult.Miss => 0,
                _ => 0
            };
        }

        /// <summary>
        /// Returns the accuracy weight for each judgement.
        /// Used in accuracy calculation: sum(judgement_weights) / (total_objects * 100%)
        /// </summary>
        public virtual double AccuracyWeightFor(HitResult result) =>
            AccuracyWeightFor(result, ManiaGameplayRuleset.Lazer);

        public virtual double AccuracyWeightFor(HitResult result, ManiaGameplayRuleset ruleset)
        {
            if (ruleset == ManiaGameplayRuleset.Stable)
            {
                return result switch
                {
                    HitResult.Perfect => 300.0 / 300.0, // 100.0%
                    HitResult.Great => 300.0 / 300.0,   // 100.0%
                    HitResult.Good => 200.0 / 300.0,    // ~66.67%
                    HitResult.Ok => 100.0 / 300.0,      // ~33.33%
                    HitResult.Meh => 50.0 / 300.0,      // ~16.67%
                    HitResult.Miss => 0.0,
                    _ => 0.0
                };
            }

            return result switch
            {
                HitResult.Perfect => 305.0 / 305.0, // 100.0%
                HitResult.Great => 300.0 / 305.0,   // ~98.36%
                HitResult.Good => 200.0 / 305.0,    // ~65.57%
                HitResult.Ok => 100.0 / 305.0,      // ~32.79%
                HitResult.Meh => 50.0 / 305.0,      // ~16.39%
                HitResult.Miss => 0.0,
                _ => 0.0
            };
        }

        /// <summary>
        /// Health increase/decrease for each judgement.
        /// </summary>
        public virtual double HealthIncreaseFor(HitResult result)
        {
            return result switch
            {
                HitResult.Perfect => 0.015,
                HitResult.Great => 0.010,
                HitResult.Good => 0.005,
                HitResult.Ok => 0.0,
                HitResult.Meh => -0.005,
                HitResult.Miss => -0.05,
                _ => 0
            };
        }
    }

    /// <summary>
    /// Hold note judgement with reduced health impact (50% of regular notes).
    /// </summary>
    public class HoldNoteJudgement : ManiaJudgement
    {
        public override double HealthIncreaseFor(HitResult result)
        {
            return base.HealthIncreaseFor(result) * 0.5;
        }
    }

    /// <summary>
    /// Result of a judgement with timing offset information.
    /// </summary>
    public class ManiaJudgementResult
    {
        public HitResult Result { get; set; }
        public double TimeOffset { get; set; }
    }

    /// <summary>
    /// osu!mania hit windows implementation.
    /// Exact formulas from: https://osu.ppy.sh/wiki/en/Gameplay/Judgement/osu%21mania
    /// 
    /// Standard hit windows (for mania-specific beatmaps):
    /// - PERFECT: 16 ms
    /// - GREAT:   64 - 3 × OD
    /// - GOOD:    97 - 3 × OD
    /// - OK:      127 - 3 × OD
    /// - MEH:     151 - 3 × OD
    /// - MISS:    188 - 3 × OD
    /// 
    /// Convert hit windows (for osu!standard → mania):
    /// - PERFECT: 16 ms
    /// - GREAT:   34 if OD > 4, else 47
    /// - GOOD:    67 if OD > 4, else 77
    /// - OK:      97 ms
    /// - MEH:     121 ms
    /// - MISS:    158 ms
    /// 
    /// Note: Hit error is rounded, max error is truncated (can be ±0.5ms longer/shorter)
    /// Rate mods (DT/HT/NC) do NOT affect hit windows in mania.
    /// </summary>
    public class ManiaHitWindows
    {
        protected readonly Dictionary<HitResult, double> _windows = new();
        private readonly double _overallDifficulty;
        private readonly bool _isForCurrentRuleset;

        public ManiaGameplayRuleset Ruleset { get; }
        public double OverallDifficulty => _overallDifficulty;
        public bool IsForCurrentRuleset => _isForCurrentRuleset;
        public double SpeedMultiplier { get; }
        public double DifficultyMultiplier { get; }

        /// <summary>
        /// Creates hit windows for osu!mania matching osu!stable (Classic) or osu!lazer.
        /// Mirrors osu!lazer's ManiaHitWindows (Floor(range * speed / difficulty) + 0.5).
        /// </summary>
        public ManiaHitWindows(double overallDifficulty, bool isForCurrentRuleset = true,
            ManiaGameplayRuleset ruleset = ManiaGameplayRuleset.Stable,
            double speedMultiplier = 1.0, double difficultyMultiplier = 1.0)
        {
            _overallDifficulty = Math.Clamp(double.IsFinite(overallDifficulty) ? overallDifficulty : 5.0, 0.0, 10.0);
            _isForCurrentRuleset = isForCurrentRuleset;
            Ruleset = ruleset;
            SpeedMultiplier = double.IsFinite(speedMultiplier) && speedMultiplier > 0 ? speedMultiplier : 1.0;
            DifficultyMultiplier = double.IsFinite(difficultyMultiplier) && difficultyMultiplier > 0 ? difficultyMultiplier : 1.0;

            double totalMultiplier = SpeedMultiplier / DifficultyMultiplier;

            if (ruleset == ManiaGameplayRuleset.Stable)
            {
                if (isForCurrentRuleset)
                {
                    _windows[HitResult.Perfect] = Math.Floor(16.0 * totalMultiplier) + 0.5;
                    _windows[HitResult.Great] = Math.Floor((64.0 - 3.0 * _overallDifficulty) * totalMultiplier) + 0.5;
                    _windows[HitResult.Good] = Math.Floor((97.0 - 3.0 * _overallDifficulty) * totalMultiplier) + 0.5;
                    _windows[HitResult.Ok] = Math.Floor((127.0 - 3.0 * _overallDifficulty) * totalMultiplier) + 0.5;
                    _windows[HitResult.Meh] = Math.Floor((151.0 - 3.0 * _overallDifficulty) * totalMultiplier) + 0.5;
                    _windows[HitResult.Miss] = Math.Floor((188.0 - 3.0 * _overallDifficulty) * totalMultiplier) + 0.5;
                }
                else
                {
                    _windows[HitResult.Perfect] = Math.Floor(16.0 * totalMultiplier) + 0.5;
                    _windows[HitResult.Great] = Math.Floor((Math.Round(_overallDifficulty) > 4 ? 34.0 : 47.0) * totalMultiplier) + 0.5;
                    _windows[HitResult.Good] = Math.Floor((Math.Round(_overallDifficulty) > 4 ? 67.0 : 77.0) * totalMultiplier) + 0.5;
                    _windows[HitResult.Ok] = Math.Floor(97.0 * totalMultiplier) + 0.5;
                    _windows[HitResult.Meh] = Math.Floor(121.0 * totalMultiplier) + 0.5;
                    _windows[HitResult.Miss] = Math.Floor(158.0 * totalMultiplier) + 0.5;
                }
            }
            else
            {
                double perfectBase = _overallDifficulty <= 5.0
                    ? 22.4 - 0.6 * _overallDifficulty
                    : 24.9 - 1.1 * _overallDifficulty;
                _windows[HitResult.Perfect] = Math.Floor(perfectBase * totalMultiplier) + 0.5;
                _windows[HitResult.Great] = Math.Floor((64.0 - 3.0 * _overallDifficulty) * totalMultiplier) + 0.5;
                _windows[HitResult.Good] = Math.Floor((97.0 - 3.0 * _overallDifficulty) * totalMultiplier) + 0.5;
                _windows[HitResult.Ok] = Math.Floor((127.0 - 3.0 * _overallDifficulty) * totalMultiplier) + 0.5;
                _windows[HitResult.Meh] = Math.Floor((151.0 - 3.0 * _overallDifficulty) * totalMultiplier) + 0.5;
                _windows[HitResult.Miss] = Math.Floor((188.0 - 3.0 * _overallDifficulty) * totalMultiplier) + 0.5;
            }

            Console.WriteLine($"[ManiaHitWindows] Ruleset={ruleset}, OD={_overallDifficulty:F1}, Speed={SpeedMultiplier:F2}x, DiffMult={DifficultyMultiplier:F2}x");
            Console.WriteLine($"  PERFECT: ±{_windows[HitResult.Perfect]:F1}ms");
            Console.WriteLine($"  GREAT:   ±{_windows[HitResult.Great]:F1}ms");
            Console.WriteLine($"  GOOD:    ±{_windows[HitResult.Good]:F1}ms");
            Console.WriteLine($"  OK:      ±{_windows[HitResult.Ok]:F1}ms");
            Console.WriteLine($"  MEH:     ±{_windows[HitResult.Meh]:F1}ms");
            Console.WriteLine($"  MISS:    ±{_windows[HitResult.Miss]:F1}ms");
        }

        /// <summary>
        /// Get the hit window (in milliseconds) for a specific result.
        /// </summary>
        public double WindowFor(HitResult result)
        {
            return _windows.ContainsKey(result) ? _windows[result] : 0.0;
        }

        /// <summary>
        /// Judges a hit based on time offset.
        /// 
        /// Rules:
        /// - Hitting before MISS window has no effect (returns None)
        /// - Not hitting causes auto-miss after OK window passes
        /// - Late MEH hits are IMPOSSIBLE (become Miss)
        /// - Hit error is checked as: absOffset ≤ maxError
        /// </summary>
        /// <param name="timeOffset">Time difference (hit time - object time) in ms</param>
        /// <returns>The judgement result</returns>
        public HitResult JudgeHit(double timeOffset)
        {
            if (Ruleset == ManiaGameplayRuleset.Stable)
            {
                double error = Math.Round(timeOffset, MidpointRounding.AwayFromZero);
                if (error > StableLimit(HitResult.Ok))
                    return error <= StableLimit(HitResult.Miss) ? HitResult.Miss : HitResult.None;

                foreach (var result in stableHitResults)
                {
                    if (Math.Abs(error) <= StableLimit(result))
                        return result;
                }
                return HitResult.None;
            }

            double absOffset = Math.Abs(timeOffset);

            // Early hits: check all windows
            if (absOffset <= _windows[HitResult.Perfect]) return HitResult.Perfect;
            if (absOffset <= _windows[HitResult.Great]) return HitResult.Great;
            if (absOffset <= _windows[HitResult.Good]) return HitResult.Good;
            if (absOffset <= _windows[HitResult.Ok]) return HitResult.Ok;

            // MEH window check: late MEH is impossible
            if (absOffset <= _windows[HitResult.Meh])
            {
                // Late MEH (positive offset past Ok window) → Miss
                if (timeOffset > _windows[HitResult.Ok])
                    return HitResult.Miss;

                return HitResult.Meh;
            }

            // Past all windows → Miss
            if (absOffset <= _windows[HitResult.Miss])
                return HitResult.Miss;

            // Too early or too late → None (no judgement)
            return HitResult.None;
        }

        /// <summary>
        /// Check if a time offset is past the auto-miss window.
        /// Used for notes that weren't hit.
        /// </summary>
        public bool IsPastAutoMissWindow(double timeOffset)
        {
            return Ruleset == ManiaGameplayRuleset.Stable
                ? timeOffset >= AutoMissWindow
                : timeOffset > AutoMissWindow;
        }

        internal double AutoMissWindow => WindowFor(Ruleset == ManiaGameplayRuleset.Stable ? HitResult.Ok : HitResult.Miss);

        private static readonly HitResult[] stableHitResults =
            [HitResult.Perfect, HitResult.Great, HitResult.Good, HitResult.Ok, HitResult.Meh, HitResult.Miss];

        private double StableLimit(HitResult result) => WindowFor(result) - 0.5;

        /// <summary>
        /// Evaluates a combined osu!stable ScoreV1 hold-note judgement from head press offset and tail release offset.
        /// Reference: osu-wiki Gameplay/Judgement/osu!mania (HitCircleManiaLong.cs).
        /// When <paramref name="isOverhold"/> is true (key still held past the late tail window),
        /// osu!stable evaluates the combined error at the Meh boundary without emitting Miss.
        /// </summary>
        public HitResult JudgeStableHoldCombined(double headOffset, double tailOffset, bool wasBroken, bool isOverhold = false)
        {
            // The stored +0.5 represents the rounding boundary for one input;
            // do not multiply that half-millisecond when combining two rounded errors.
            double okWindow = StableLimit(HitResult.Ok);
            double mehWindow = StableLimit(HitResult.Meh);
            headOffset = Math.Round(headOffset, MidpointRounding.AwayFromZero);

            if (isOverhold)
            {
                // Experimentally verified against osu!stable (EXP-M2 Overhold + 656-replay corpus):
                // holding past the late release boundary evaluates combinedError = |head| + mehWindow
                // without triggering the late-release Miss guard.
                tailOffset = mehWindow;
            }
            else
            {
                tailOffset = Math.Round(tailOffset, MidpointRounding.AwayFromZero);

                // Late MEH release is impossible -> Miss.
                if (tailOffset > okWindow)
                    return HitResult.Miss;

                // Released before the tail's early MEH window -> not a tail release (treated as hold break).
                if (tailOffset < -mehWindow)
                    return HitResult.None;
            }

            // Releasing during body or missing the head caps the combined judgement at MEH.
            if (wasBroken)
                return HitResult.Meh;

            double absHead = Math.Abs(headOffset);
            double combinedError = absHead + Math.Abs(tailOffset);

            double perfectWin = StableLimit(HitResult.Perfect);
            if (absHead <= perfectWin * 1.2 && combinedError <= perfectWin * 2.4)
                return HitResult.Perfect;

            double greatWin = StableLimit(HitResult.Great);
            if (absHead <= greatWin * 1.1 && combinedError <= greatWin * 2.2)
                return HitResult.Great;

            double goodWin = StableLimit(HitResult.Good);
            if (absHead <= goodWin && combinedError <= goodWin * 2.0)
                return HitResult.Good;

            if (absHead <= okWindow && combinedError <= okWindow * 2.0)
                return HitResult.Ok;

            return HitResult.Meh;
        }

        /// <summary>
        /// Get all configured windows.
        /// </summary>
        public IEnumerable<(HitResult result, double window)> GetAllWindows()
        {
            foreach (var kvp in _windows)
                yield return (kvp.Key, kvp.Value);
        }
    }

    /// <summary>
    /// Hold note hit windows with special rules.
    /// 
    /// Standard mode:
    /// - Single judgement based on head + tail combined
    /// - PERFECT: head ≤ 16×1.2 AND combined ≤ 16×2.4
    /// - GREAT:   head ≤ (64-3×OD)×1.1 AND combined ≤ (64-3×OD)×2.2
    /// - GOOD:    head ≤ (97-3×OD)×1.0 AND combined ≤ (97-3×OD)×2.0
    /// - OK:      head ≤ (127-3×OD)×1.0 AND combined ≤ (127-3×OD)×2.0
    /// - MEH:     Anything else that's not a miss
    /// - MISS:    Key not pressed from tail's early MEH to late OK window
    /// - Releasing during body → max MEH
    /// - Late MEH → Miss
    /// 
    /// ScoreV2 mode:
    /// - Head and tail judged separately as regular notes
    /// - Tail windows are 1.5x longer
    /// - Releasing during body prevents tail judgements > MEH
    /// </summary>
    public class HoldNoteHitWindows : ManiaHitWindows
    {
        private readonly bool _isScoreV2;

        public HoldNoteHitWindows(double overallDifficulty, bool isForCurrentRuleset = true, bool isScoreV2 = false)
            : base(overallDifficulty, isForCurrentRuleset)
        {
            _isScoreV2 = isScoreV2;
        }

        /// <summary>
        /// Judge a hold note based on head and tail timing.
        /// </summary>
        /// <param name="headOffset">Head hit timing offset</param>
        /// <param name="tailOffset">Tail release timing offset</param>
        /// <param name="releasedDuringBody">Was key released during hold body?</param>
        /// <returns>Combined judgement result</returns>
        public HitResult JudgeHoldNote(double headOffset, double tailOffset, bool releasedDuringBody)
        {
            if (_isScoreV2)
            {
                // ScoreV2: head and tail judged separately
                // This method returns head judgement only
                // Tail should be judged separately with 1.5x windows
                return JudgeHit(headOffset);
            }

            // Standard mode: combined judgement (head error + tail error, both positive)
            double absHeadOffset = Math.Abs(headOffset);
            double combinedOffset = absHeadOffset + Math.Abs(tailOffset);

            // Released during body → max MEH
            if (releasedDuringBody)
                return HitResult.Meh;

            // Late MEH → Miss
            if (tailOffset > WindowFor(HitResult.Ok))
                return HitResult.Miss;

            // Check each judgement tier
            double perfectWindow = WindowFor(HitResult.Perfect);
            if (absHeadOffset <= perfectWindow * 1.2 && combinedOffset <= perfectWindow * 2.4)
                return HitResult.Perfect;

            double greatWindow = WindowFor(HitResult.Great);
            if (absHeadOffset <= greatWindow * 1.1 && combinedOffset <= greatWindow * 2.2)
                return HitResult.Great;

            double goodWindow = WindowFor(HitResult.Good);
            if (absHeadOffset <= goodWindow * 1.0 && combinedOffset <= goodWindow * 2.0)
                return HitResult.Good;

            double okWindow = WindowFor(HitResult.Ok);
            if (absHeadOffset <= okWindow * 1.0 && combinedOffset <= okWindow * 2.0)
                return HitResult.Ok;

            // Check if it's a miss (key not pressed during required window)
            double mehWindow = WindowFor(HitResult.Meh);
            if (headOffset > okWindow || tailOffset < -mehWindow || tailOffset > okWindow)
                return HitResult.Miss;

            // Everything else is MEH
            return HitResult.Meh;
        }

        /// <summary>
        /// Get tail window multiplier for ScoreV2 mode.
        /// </summary>
        public double GetTailWindowMultiplier()
        {
            return _isScoreV2 ? 1.5 : 1.0;
        }
    }

    /// <summary>
    /// ScoreV2-specific hit windows with modified PERFECT window.
    /// PERFECT window formula:
    /// - If OD ≤ 5: 22.4 - 0.6 × OD
    /// - If OD ≥ 5: 24.9 - 1.1 × OD
    /// </summary>
    public class ScoreV2HitWindows : ManiaHitWindows
    {
        public ScoreV2HitWindows(double overallDifficulty, bool isForCurrentRuleset = true,
            double speedMultiplier = 1.0, double difficultyMultiplier = 1.0)
            : base(overallDifficulty, isForCurrentRuleset, ManiaGameplayRuleset.Lazer, speedMultiplier, difficultyMultiplier)
        {
        }
    }
}
