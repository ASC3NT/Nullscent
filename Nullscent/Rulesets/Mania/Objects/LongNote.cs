#nullable enable

using Microsoft.Xna.Framework;
using Nullscent.Config;
using Nullscent.Rulesets.Mania.Judgements;
using System;

namespace Nullscent.Rulesets.Mania.Objects
{
    /// <summary>
    /// Long note state with separate Lazer judgements or a combined Classic judgement.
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
        public bool HasHeldContinuously => !_wasBroken;
        internal int HoldBreakCount { get; private set; }

        private bool _wasBroken;
        private double _holdSegmentStart;
        private int _awardedSegmentTicks;
        private readonly double _overallDifficulty;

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
                BreakHold();
            }
            else
            {
                // Head hit → enter holding state
                State = LongNoteState.Holding;
                _holdSegmentStart = Math.Max(StartTime, currentTime);
            }

            return result != HitResult.Miss;
        }

        /// <summary>
        /// Update hold state. Must be called every frame during holding.
        /// </summary>
        public void UpdateHold(bool isKeyHeld)
        {
            if (State == LongNoteState.Holding && !isKeyHeld)
                BreakHold();
        }

        private void BreakHold()
        {
            State = LongNoteState.Broken;
            _wasBroken = true;
            HoldBreakCount++;
        }

        internal bool TryResumeStableHold(double currentTime)
        {
            if (State != LongNoteState.Broken || currentTime < StartTime)
                return false;

            State = LongNoteState.Holding;
            _holdSegmentStart = currentTime;
            _awardedSegmentTicks = 0;
            return true;
        }

        internal int TakeStableBodyTicks(double currentTime, double playbackRate)
        {
            if (!IsHolding)
                return 0;

            // Stable grants combo every 100 ms of holding. Ticks are body-only:
            // the tail may be scored separately and cannot add a duplicate body tick.
            double interval = 100 * playbackRate;
            double elapsed = Math.Min(currentTime, EndTime) - _holdSegmentStart;
            int due = (int)Math.Floor(Math.Max(0, elapsed) / interval);
            if (due > 0 && _holdSegmentStart + due * interval >= EndTime)
                due--;
            int earned = Math.Max(0, due - _awardedSegmentTicks);
            _awardedSegmentTicks += earned;
            return earned;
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

            double rawOffset = currentTime - EndTime;
            HitResult result;
            if (hitWindows.Ruleset == ManiaGameplayRuleset.Stable)
            {
                if (!IsHolding)
                    return; // A release can only resolve a hold this press was holding.

                TailReleaseTime = currentTime;
                result = hitWindows.JudgeStableHoldCombined(HeadHitTime - StartTime, rawOffset, _wasBroken);
                if (result == HitResult.None)
                {
                    // Released before the tail's early MEH window -> hold break during body.
                    BreakHold();
                    return;
                }

                TailJudged = true;
                TailResult = result;
                State = LongNoteState.Finished;
                return;
            }

            // osu!lazer: separate tail judgement with 1.5x release lenience, broken tail capped to Meh.
            TailReleaseTime = currentTime;
            TailHitWindows tailWindows = GetTailWindows(hitWindows);
            result = tailWindows.JudgeTail(rawOffset);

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
                BreakHold();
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

            bool pastLateWindow = hitWindows.Ruleset == ManiaGameplayRuleset.Stable
                ? hitWindows.IsPastAutoMissWindow(offset)
                : GetTailWindows(hitWindows).IsPastAutoMissWindow(offset);

            if (pastLateWindow)
            {
                // Holding past the late tail window without releasing (or never re-holding into tail)
                // is a Miss in both osu!stable and osu!lazer (never a free Perfect).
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
        /// The head was missed or the key was released too early; no key is holding the body.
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
