#nullable enable

using Microsoft.Xna.Framework;
using Nullscent.Config;
using Nullscent.Rulesets.Mania.Judgements;
using System;

namespace Nullscent.Rulesets.Mania.Objects
{
    /// <summary>
    /// Long Note (LN) state machine for osu!mania ScoreV2-style gameplay.
    /// 
    /// States:
    /// - Idle: Waiting for head timing window
    /// - Holding: Key is held after successful head hit
    /// - Broken: Key was released early during hold
    /// - Released: Key released at tail (successful or not)
    /// - Finished: Both head and tail judged
    /// 
    /// Rules (ScoreV2):
    /// 1. Head and tail are judged SEPARATELY
    /// 2. If head missed → entire LN fails, never enters holding
    /// 3. If key released early → broken state, tail becomes Miss
    /// 4. Broken state persists even if key pressed again
    /// 5. Tail uses 1.5x longer windows
    /// 
    /// Deterministic behavior:
    /// - Uses song time (not frame delta)
    /// - State transitions are explicit
    /// - No frame-rate dependent logic
    /// </summary>
    public class LongNote : ManiaHitObject
    {
        // Timing
        public double EndTime { get; set; }
        public double Duration => EndTime - StartTime;

        // State machine
        public LongNoteState State { get; private set; } = LongNoteState.Idle;

        // Head judgement
        public bool HeadJudged { get; private set; }
        public HitResult HeadResult { get; private set; } = HitResult.None;
        public double HeadHitTime { get; private set; }

        // Tail judgement
        public bool TailJudged { get; private set; }
        public HitResult TailResult { get; private set; } = HitResult.None;
        public double TailReleaseTime { get; private set; }

        // Hold tracking
        public bool IsHolding => State == LongNoteState.Holding;
        public bool IsBroken => State == LongNoteState.Broken;
        public bool IsFinished => State == LongNoteState.Finished;
        public bool HasHeldContinuously => _totalUnholdDuration == 0 && State != LongNoteState.Broken;

        // Break tracking
        private double _breakTime;
        private double _overallDifficulty;
        private double _totalUnholdDuration = 0;

        private ManiaHitWindows? _tailWindowsSource;
        private TailHitWindows? _tailWindows;

        private TailHitWindows GetTailWindows(ManiaHitWindows? activeWindows)
        {
            if (activeWindows != null)
            {
                if (!ReferenceEquals(_tailWindowsSource, activeWindows) || _tailWindows == null)
                {
                    _tailWindowsSource = activeWindows;
                    _tailWindows = new TailHitWindows(activeWindows);
                }
                return _tailWindows;
            }
            return _tailWindows ??= new TailHitWindows(_overallDifficulty, true);
        }

        public LongNote(double startTime, double endTime, int column, double overallDifficulty = 5.0)
        {
            StartTime = startTime;
            EndTime = endTime;
            Column = column;
            _overallDifficulty = overallDifficulty;

            if (endTime <= startTime)
                throw new ArgumentException("EndTime must be after StartTime");
        }

        /// <summary>
        /// Attempt to judge the head when key is pressed.
        /// Returns true if head was successfully hit.
        /// </summary>
        public bool TryJudgeHead(double currentTime, ManiaHitWindows hitWindows)
        {
            if (HeadJudged || State != LongNoteState.Idle)
                return false;

            double offset = currentTime - StartTime;
            HitResult result = hitWindows.JudgeHit(offset);

            if (result == HitResult.None)
                return false; // Too early

            // Judge head
            HeadJudged = true;
            HeadResult = result;
            HeadHitTime = currentTime;


            // State transition
            if (result == HitResult.Miss)
            {
                // Head missed → transition to Broken, but don't fail tail immediately
                State = LongNoteState.Broken;
                _breakTime = StartTime;
            }
            else
            {
                // Head hit → enter holding state
                State = LongNoteState.Holding;
            }

            return result != HitResult.Miss;
        }

        /// <summary>
        /// Update hold state. Must be called every frame during holding.
        /// </summary>
        public void UpdateHold(double currentTime, bool isKeyHeld, ManiaGameplayRuleset ruleset = ManiaGameplayRuleset.Stable)
        {
            if (State == LongNoteState.Holding && !isKeyHeld)
            {
                State = LongNoteState.Broken;
                _breakTime = currentTime;
                if (ruleset == ManiaGameplayRuleset.Stable)
                {
                    // osu!stable: releasing early during a hold drops the LN immediately.
                    TailJudged = true;
                    TailResult = HitResult.Miss;
                    TailReleaseTime = currentTime;
                }
            }
        }

        private HitResult ApplyUnholdPenalty(HitResult baseResult, double totalUnhold)
        {
            if (baseResult == HitResult.Miss || baseResult == HitResult.None)
                return baseResult;

            if (totalUnhold <= 150)
                return baseResult; // Generous timing for keyboard chatter or rapid re-keying

            // Apply scaling cap penalty
            if (totalUnhold <= 300)
                return baseResult > HitResult.Great ? HitResult.Great : baseResult;
            if (totalUnhold <= 600)
                return baseResult > HitResult.Good ? HitResult.Good : baseResult;
            if (totalUnhold <= 1000)
                return baseResult > HitResult.Ok ? HitResult.Ok : baseResult;

            return HitResult.Miss;
        }

        /// <summary>
        /// Attempt to judge the tail when key is released.
        /// Uses integer truncation for osu!mania timing compatibility.
        /// </summary>
        public void TryJudgeTail(double currentTime, ManiaHitWindows hitWindows)
        {
            if (TailJudged)
                return;

            if (State == LongNoteState.Idle)
                return; // Can't judge tail before head

            TailReleaseTime = currentTime;

            // Calculate current total unhold duration including the active segment if currently broken
            double totalUnhold = _totalUnholdDuration;
            if (State == LongNoteState.Broken)
            {
                double finalUnhold = currentTime - _breakTime;
                if (finalUnhold > 0)
                {
                    totalUnhold += finalUnhold;
                }
            }

            // Judge tail timing using the active ruleset's 1.5x release windows
            double rawOffset = currentTime - EndTime;
            TailHitWindows tailWindows = GetTailWindows(hitWindows);
            HitResult result = tailWindows.JudgeTail(rawOffset);

            if (result == HitResult.None)
                return; // Too early for tail

            TailJudged = true;
            // In osu!lazer (DrawableHoldNoteTail.GetCappedResult), any head miss or hold break
            // caps the tail result to Meh (50).
            if (State == LongNoteState.Broken && result > HitResult.Meh)
                result = HitResult.Meh;
            TailResult = result;
            State = LongNoteState.Finished;

        }

        /// <summary>
        /// Auto-miss check for head (if not hit in time).
        /// </summary>
        public void CheckHeadAutoMiss(double currentTime, ManiaHitWindows hitWindows)
        {
            if (HeadJudged || State != LongNoteState.Idle)
                return;

            double offset = currentTime - StartTime;

            if (hitWindows.IsPastAutoMissWindow(offset))
            {
                HeadJudged = true;
                HeadResult = HitResult.Miss;
                // Transition to Broken state so the tail is still playable (osu! behavior)
                State = LongNoteState.Broken;
                _breakTime = currentTime;
            }
        }

        /// <summary>
        /// Auto-miss check for tail (if holding past tail window).
        /// </summary>
        public void CheckTailAutoMiss(double currentTime, ManiaHitWindows hitWindows)
        {
            if (TailJudged || State == LongNoteState.Idle)
                return;

            double offset = currentTime - EndTime;

            TailHitWindows tailWindows = GetTailWindows(hitWindows);

            if (tailWindows.IsPastAutoMissWindow(offset))
            {
                // Holding past the late tail window without releasing is a Miss
                // in both osu!stable and osu!lazer (never a free Perfect).
                TailJudged = true;
                TailResult = HitResult.Miss;
                TailReleaseTime = currentTime;
                State = LongNoteState.Finished;
            }
        }

        /// <summary>
        /// Returns true if both head and tail need to be judged.
        /// </summary>
        public bool IsFullyJudged => HeadJudged && TailJudged;
    }

    /// <summary>
    /// Long Note state machine states.
    /// </summary>
    public enum LongNoteState
    {
        /// <summary>
        /// Waiting for head to be hit.
        /// </summary>
        Idle,

        /// <summary>
        /// Head was hit, key is being held.
        /// </summary>
        Holding,

        /// <summary>
        /// Key was released early, tail will be Miss.
        /// </summary>
        Broken,

        /// <summary>
        /// Key released, waiting for tail judgement.
        /// </summary>
        Released,

        /// <summary>
        /// Both head and tail judged, LN is done.
        /// </summary>
        Finished
    }
}
