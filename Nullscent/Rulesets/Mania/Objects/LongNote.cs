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
        private bool _wasBrokenDuringBody;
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

        public readonly record struct StateSnapshot(
            bool IsJudged,
            HitResult HitResult,
            LongNoteState State,
            bool HeadJudged,
            HitResult HeadResult,
            double HeadHitTime,
            bool TailJudged,
            HitResult TailResult,
            double TailReleaseTime,
            int HoldBreakCount,
            bool WasBroken,
            bool WasBrokenDuringBody,
            double HoldSegmentStart,
            int AwardedSegmentTicks);

        public StateSnapshot CaptureState() => new(
            IsJudged, HitResult, State,
            HeadJudged, HeadResult, HeadHitTime,
            TailJudged, TailResult, TailReleaseTime,
            HoldBreakCount, _wasBroken, _wasBrokenDuringBody, _holdSegmentStart, _awardedSegmentTicks);

        public void RestoreState(in StateSnapshot s)
        {
            IsJudged = s.IsJudged;
            HitResult = s.HitResult;
            State = s.State;
            HeadJudged = s.HeadJudged;
            HeadResult = s.HeadResult;
            HeadHitTime = s.HeadHitTime;
            TailJudged = s.TailJudged;
            TailResult = s.TailResult;
            TailReleaseTime = s.TailReleaseTime;
            HoldBreakCount = s.HoldBreakCount;
            _wasBroken = s.WasBroken;
            _wasBrokenDuringBody = s.WasBrokenDuringBody;
            _holdSegmentStart = s.HoldSegmentStart;
            _awardedSegmentTicks = s.AwardedSegmentTicks;
        }

        public override void ResetState()
        {
            base.ResetState();
            State = LongNoteState.Idle;
            HeadJudged = false;
            HeadResult = HitResult.None;
            HeadHitTime = 0;
            TailJudged = false;
            TailResult = HitResult.None;
            TailReleaseTime = 0;
            HoldBreakCount = 0;
            _wasBroken = false;
            _wasBrokenDuringBody = false;
            _holdSegmentStart = 0;
            _awardedSegmentTicks = 0;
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
                BreakHold(duringBody: true);
            }
            else
            {
                // Head hit → enter holding state.
                // In osu!stable ScoreV1, the 100 ms body combo-tick timer starts at the actual
                // head press timestamp (not clamped to StartTime) and stops at EndTime.
                State = LongNoteState.Holding;
                _holdSegmentStart = hitWindows.Ruleset == ManiaGameplayRuleset.Stable
                    ? currentTime
                    : Math.Max(StartTime, currentTime);
            }

            return result != HitResult.Miss;
        }

        /// <summary>
        /// Update hold state. Must be called every frame during holding.
        /// </summary>
        public void UpdateHold(bool isKeyHeld)
        {
            if (State == LongNoteState.Holding && !isKeyHeld)
                BreakHold(duringBody: true);
        }

        private void BreakHold(bool duringBody)
        {
            State = LongNoteState.Broken;
            _wasBroken = true;
            if (duringBody)
                _wasBrokenDuringBody = true;
            HoldBreakCount++;
        }

        internal bool TryResumeStableHold(double currentTime)
        {
            // Never resume a broken LN at or after EndTime: otherwise a broken LN waiting
            // for late tail expiry steals the head press of the next consecutive LN.
            if (State != LongNoteState.Broken || currentTime < StartTime || currentTime >= EndTime)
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

            // osu!stable grants +1 combo every 100 ms in chart time (independent of DT/HT rate)
            // up to EndTime (inclusive). The head press already granted +1 and the tail judgement
            // does not add a duplicate combo increment in ScoreV1.
            _ = playbackRate;
            const double interval = 100.0;
            double elapsed = Math.Min(currentTime, EndTime) - _holdSegmentStart;
            int due = (int)Math.Floor(Math.Max(0, elapsed) / interval);
            int earned = Math.Max(0, due - _awardedSegmentTicks);
            _awardedSegmentTicks += earned;
            return earned;
        }

        /// <summary>
        /// Shared rule for both live gameplay (ManiaPlayfield) and headless reconstruction
        /// (DeterministicManiaSimulator): in ScoreV1 an LN awards +1 combo on head + body ticks,
        /// so the tail judgement does not add an extra +1 unless the head was missed.
        /// </summary>
        internal bool ShouldIncrementComboOnTail(bool usesScoreV1)
        {
            if (!usesScoreV1)
                return true;
            return !HeadJudged || HeadResult == HitResult.Miss;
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
                if (_wasBrokenDuringBody)
                {
                    result = hitWindows.JudgeStableHoldCombined(HeadHitTime - StartTime, rawOffset, true);
                }
                else if (_wasBroken)
                {
                    // ScoreV1 (osu-stable-issues #1219): double-press prior to StartTime followed by
                    // holding through the body causes a hold break and caps the combined result at Good (200).
                    HitResult rawCombined = hitWindows.JudgeStableHoldCombined(_holdSegmentStart - StartTime, rawOffset, false);
                    result = rawCombined == HitResult.None || rawCombined == HitResult.Miss
                        ? rawCombined
                        : (HitResult)Math.Min((int)rawCombined, (int)HitResult.Good);
                }
                else
                {
                    result = hitWindows.JudgeStableHoldCombined(HeadHitTime - StartTime, rawOffset, false);
                }

                if (result == HitResult.None)
                {
                    // Released before the tail's early MEH window -> hold break.
                    // Distinguish pre-StartTime release (early double-press) from mid-body release.
                    BreakHold(duringBody: currentTime >= StartTime);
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
                BreakHold(duringBody: true);
            }
        }

        /// <summary>
        /// Auto-expiry check for tail when the late release window passes.
        /// In osu!stable ScoreV1, overholding while still pressing the key does NOT emit Miss:
        /// an unbroken hold caps to Good (200, or HeadResult if worse), a mid-body broken hold
        /// caps to Meh (50), and only a non-held (Broken) LN misses.
        /// In osu!lazer / ScoreV2, exceeding the 1.5x tail window always emits Miss.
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
                TailJudged = true;
                TailReleaseTime = currentTime;
                if (hitWindows.Ruleset == ManiaGameplayRuleset.Stable && State == LongNoteState.Holding)
                {
                    // Evaluate ScoreV1 overhold through the official combined judgement at the Meh boundary
                    // (experimentally verified via EXP-M2 Overhold and 656-replay corpus): small head error ->
                    // Good (200), larger head error -> Ok (100), mid-body broken hold -> Meh (50). Never Miss while held.
                    HitResult combined = hitWindows.JudgeStableHoldCombined(
                        HeadHitTime - StartTime,
                        tailOffset: 0,
                        wasBroken: _wasBrokenDuringBody,
                        isOverhold: true);
                    TailResult = combined is HitResult.None or HitResult.Miss ? HitResult.Meh : combined;
                }
                else
                {
                    TailResult = HitResult.Miss;
                }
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
