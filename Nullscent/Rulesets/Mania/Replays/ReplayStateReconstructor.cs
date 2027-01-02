#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using Nullscent.Config;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.Rulesets.Mania.Mods;
using Nullscent.Rulesets.Mania.Objects;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.Rulesets.Mania.UI;
using Nullscent.Rulesets.Mania.UI.Drawables;

namespace Nullscent.Rulesets.Mania.Replays
{
    public readonly record struct ReplaySeekTelemetry(
        double CursorSeekMs,
        double RestoreCheckpointMs,
        double ResimulationMs,
        double TotalSeekMs,
        int ResimulatedFrames,
        int CheckpointCount,
        long EstimatedCheckpointBytes);

    internal readonly record struct CompactNoteState(
        int ObjectIndex,
        bool IsJudged,
        HitResult HitResult,
        bool IsLongNote,
        LongNote.StateSnapshot LongNoteState);

    internal sealed class GameplayCheckpoint
    {
        public double TimeMs { get; init; }
        public int ReplayFrameIndex { get; init; }
        public int PressedMask { get; init; }
        public ManiaScoreProcessor.StateSnapshot ScoreState { get; init; }
        public bool HasFailed { get; init; }
        public int HitErrorSampleCount { get; init; }
        /// <summary>Solo notas/LNs activas en la frontera TimeMs (complejidad O(A), A <= keyCount).</summary>
        public CompactNoteState[] ActiveBoundaryNotes { get; init; } = Array.Empty<CompactNoteState>();

        public long EstimateBytes() =>
            96L + ActiveBoundaryNotes.Length * 96L;
    }

    /// <summary>
    /// Simulador determinista headless de osu!mania (Classic y Lazer) con arquitectura híbrida:
    /// checkpoints compactos periódicos (cada 5.000 ms) + resimulación determinista acotada del tramo restante.
    /// Reutilizable para Replay System 2.0 (Fase 7B), Ghost Replay (Fase 7C) y Segmentos/Bucles A-B (Fase 10).
    /// Cero efectos secundarios de audio, partículas, persistencia ni GraphicsDevice.
    /// </summary>
    internal sealed class DeterministicManiaSimulator
    {
        public const double DefaultCheckpointIntervalMs = 5000.0;

        private readonly ManiaHitObject[] _objects;
        private readonly List<int>[] _columnObjects;
        private readonly int[] _colCursor;
        private readonly int _keyCount;
        private readonly ManiaHitWindows _hitWindows;
        private readonly ManiaScoreProcessor _scoreProcessor;
        private readonly bool _noFail;
        private readonly double _playbackRate;
        private readonly ManiaReplay _replay;
        private readonly IReadOnlyList<ManiaReplayFrame> _frames;
        private readonly List<HitErrorSample> _samples = new(1024);
        private readonly List<GameplayCheckpoint> _checkpoints = new(64);
        private readonly List<HitErrorSample> _fullLinearSamples = new(1024);
        // Tabla global única O(N) con el estado final y timestamp de finalización de cada objeto:
        // evita duplicar O(C * N) notas ya juzgadas en cada checkpoint (complejidad espacial real O(N + C * A)).
        private readonly double[] _finalizedAtMs;
        private readonly CompactNoteState[] _finalNoteStates;
        private bool _checkpointsBuilt;

        private int _replayIndex;
        private int _pressedMask;
        private double _currentTimeMs;
        private bool _hasFailed;

        public ManiaScoreProcessor ScoreProcessor => _scoreProcessor;
        public IReadOnlyList<HitErrorSample> Samples => _samples;
        public int PressedMask => _pressedMask;
        public int ReplayFrameIndex => _replayIndex;
        public double CurrentTimeMs => _currentTimeMs;
        public bool HasFailed => _hasFailed;
        public int CheckpointCount => _checkpoints.Count;
        public double LastObjectEndTime { get; }
        public ReplaySeekTelemetry LastSeekTelemetry { get; private set; }

        public DeterministicManiaSimulator(
            IReadOnlyList<ManiaHitObject> sourceObjects,
            int keyCount,
            double overallDifficulty,
            double hpDrainRate,
            bool healthDrainEnabled,
            List<ManiaMod> activeMods,
            ManiaGameplayRuleset ruleset,
            double playbackRate,
            double difficultyMultiplier,
            ManiaReplay replay)
        {
            _keyCount = Math.Clamp(keyCount, 1, 18);
            _playbackRate = double.IsFinite(playbackRate) && playbackRate > 0 ? playbackRate : 1.0;
            _replay = replay ?? throw new ArgumentNullException(nameof(replay));
            _frames = replay.Frames;
            _noFail = activeMods.Exists(m => m is ManiaModNoFail);

            // Clonar objetos para no mutar la fuente compartida durante la construcción de checkpoints
            _objects = new ManiaHitObject[sourceObjects.Count];
            _finalizedAtMs = new double[sourceObjects.Count];
            _finalNoteStates = new CompactNoteState[sourceObjects.Count];
            Array.Fill(_finalizedAtMs, double.PositiveInfinity);
            _columnObjects = new List<int>[_keyCount];
            _colCursor = new int[_keyCount];
            for (int c = 0; c < _keyCount; c++)
                _columnObjects[c] = new List<int>(sourceObjects.Count / _keyCount + 8);

            int tapCount = 0;
            int holdCount = 0;
            double maxEnd = 0.0;
            for (int i = 0; i < sourceObjects.Count; i++)
            {
                var src = sourceObjects[i];
                ManiaHitObject clone;
                if (src is LongNote ln)
                {
                    clone = new LongNote(ln.StartTime, ln.EndTime, ln.Column, overallDifficulty);
                    holdCount++;
                    if (ln.EndTime > maxEnd) maxEnd = ln.EndTime;
                }
                else if (src is HoldNote hn)
                {
                    clone = new LongNote(hn.StartTime, hn.EndTime, hn.Column, overallDifficulty);
                    holdCount++;
                    if (hn.EndTime > maxEnd) maxEnd = hn.EndTime;
                }
                else
                {
                    clone = new Note { StartTime = src.StartTime, Column = src.Column };
                    tapCount++;
                    if (src.StartTime > maxEnd) maxEnd = src.StartTime;
                }
                _objects[i] = clone;
                if ((uint)clone.Column < (uint)_keyCount)
                    _columnObjects[clone.Column].Add(i);
            }

            for (int c = 0; c < _keyCount; c++)
                _columnObjects[c].Sort((a, b) => _objects[a].StartTime.CompareTo(_objects[b].StartTime));

            LastObjectEndTime = maxEnd;
            _hitWindows = new ManiaHitWindows(overallDifficulty, true, ruleset, _playbackRate, difficultyMultiplier);
            _scoreProcessor = new ManiaScoreProcessor(
                tapCount,
                holdCount,
                hpDrainRate,
                healthDrainEnabled,
                activeMods,
                isScoreV2: ruleset == ManiaGameplayRuleset.Lazer,
                ruleset: ruleset);
        }

        public long EstimateCheckpointMemoryBytes()
        {
            // Memoria total real: tabla global O(N) + todos los checkpoints O(C * A) + muestras lineales
            long bytes = _finalizedAtMs.Length * (8L + 96L) + _fullLinearSamples.Count * 32L;
            for (int i = 0; i < _checkpoints.Count; i++)
                bytes += _checkpoints[i].EstimateBytes();
            return bytes;
        }

        /// <summary>
        /// Construye checkpoints compactos cada intervalMs en una sola pasada lineal silenciosa.
        /// Complejidad espacial: O(N + C * A), donde A <= keyCount (solo LNs/notas activas en la frontera).
        /// </summary>
        public double BuildCheckpoints(double intervalMs = DefaultCheckpointIntervalMs)
        {
            var sw = Stopwatch.StartNew();
            _checkpoints.Clear();
            _fullLinearSamples.Clear();
            Array.Fill(_finalizedAtMs, double.PositiveInfinity);
            ResetToStart();

            double safeInterval = Math.Max(500.0, intervalMs);
            double endTime = LastObjectEndTime + _hitWindows.WindowFor(HitResult.Miss) * 1.5 + 50.0;
            _checkpoints.Add(CaptureCheckpoint(0.0));

            double nextCheckpoint = safeInterval;
            while (nextCheckpoint <= endTime)
            {
                StepTo(nextCheckpoint);
                RecordNewlyFinalized(nextCheckpoint);
                _checkpoints.Add(CaptureCheckpoint(nextCheckpoint));
                nextCheckpoint += safeInterval;
            }
            if (_currentTimeMs < endTime)
            {
                StepTo(endTime);
                RecordNewlyFinalized(endTime);
            }

            _fullLinearSamples.AddRange(_samples);
            _checkpointsBuilt = true;
            ResetToStart();
            sw.Stop();
            return sw.Elapsed.TotalMilliseconds;
        }

        private void RecordNewlyFinalized(double upToTimeMs)
        {
            for (int i = 0; i < _objects.Length; i++)
            {
                if (!double.IsPositiveInfinity(_finalizedAtMs[i]))
                    continue;
                var obj = _objects[i];
                if (obj is LongNote ln)
                {
                    if (ln.TailJudged)
                    {
                        _finalizedAtMs[i] = upToTimeMs;
                        _finalNoteStates[i] = new CompactNoteState(i, ln.IsJudged, ln.HitResult, true, ln.CaptureState());
                    }
                }
                else if (obj.IsJudged)
                {
                    _finalizedAtMs[i] = upToTimeMs;
                    _finalNoteStates[i] = new CompactNoteState(i, true, obj.HitResult, false, default);
                }
            }
        }

        /// <summary>
        /// Ejecuta una única pasada lineal O(F + N) hasta el final del mapa para reconstrucción estadística
        /// (sin construir checkpoints de seek), con cancelación cooperativa y progreso real [0..1].
        /// </summary>
        public void SimulateLinearToEnd(System.Threading.CancellationToken ct = default, Action<float>? onProgress = null)
        {
            ResetToStart();
            double endTime = LastObjectEndTime + _hitWindows.WindowFor(HitResult.Miss) * 1.5 + 50.0;
            int totalFrames = _frames.Count;
            int lastReported = -1;

            while (_replayIndex < totalFrames && _frames[_replayIndex].TimeMs <= endTime)
            {
                if ((_replayIndex & 1023) == 0)
                {
                    ct.ThrowIfCancellationRequested();
                    if (onProgress != null && totalFrames > 0)
                    {
                        int pct = (int)((long)_replayIndex * 100 / totalFrames);
                        if (pct != lastReported)
                        {
                            lastReported = pct;
                            onProgress(_replayIndex / (float)totalFrames);
                        }
                    }
                }

                var frame = _frames[_replayIndex++];
                AdvanceTimeEffects(frame.TimeMs);
                ApplyReplayFrameMask(frame.TimeMs, frame.KeyBitmask);
            }

            ct.ThrowIfCancellationRequested();
            AdvanceTimeEffects(endTime);
            _currentTimeMs = endTime;
            onProgress?.Invoke(1f);
        }

        private void AdvanceColumnCursor(int col)
        {
            var indices = _columnObjects[col];
            int cur = _colCursor[col];
            while (cur < indices.Count)
            {
                var obj = _objects[indices[cur]];
                bool done = obj is LongNote ln ? ln.TailJudged : obj.IsJudged;
                if (!done) break;
                cur++;
            }
            _colCursor[col] = cur;
        }

        public void ResetToStart()
        {
            _replayIndex = 0;
            _pressedMask = 0;
            _currentTimeMs = 0.0;
            _hasFailed = false;
            _samples.Clear();
            _scoreProcessor.Reset();
            Array.Clear(_colCursor, 0, _colCursor.Length);
            for (int i = 0; i < _objects.Length; i++)
                _objects[i].ResetState();
        }

        /// <summary>
        /// Avanza la simulación linealmente desde _currentTimeMs hasta targetTimeMs procesando
        /// todos los eventos de replay y expiraciones/ticks en orden cronológico exacto.
        /// </summary>
        public int StepTo(double targetTimeMs)
        {
            if (targetTimeMs < _currentTimeMs)
            {
                SeekTo(targetTimeMs);
                return LastSeekTelemetry.ResimulatedFrames;
            }

            int processedFrames = 0;
            while (_replayIndex < _frames.Count && _frames[_replayIndex].TimeMs <= targetTimeMs)
            {
                var frame = _frames[_replayIndex++];
                AdvanceTimeEffects(frame.TimeMs);
                ApplyReplayFrameMask(frame.TimeMs, frame.KeyBitmask);
                processedFrames++;
            }

            AdvanceTimeEffects(targetTimeMs);
            _currentTimeMs = targetTimeMs;
            return processedFrames;
        }

        /// <summary>
        /// Seek determinista a cualquier targetTimeMs (adelante o atrás) usando el checkpoint más cercano
        /// y resimulación acotada del tramo [checkpoint.TimeMs, targetTimeMs].
        /// </summary>
        public void SeekTo(double targetTimeMs)
        {
            var totalSw = Stopwatch.StartNew();
            if (!_checkpointsBuilt)
                BuildCheckpoints();

            double clampedTarget = Math.Max(0.0, targetTimeMs);

            // 1. Búsqueda binaria O(log C) del último checkpoint <= clampedTarget
            var cursorSw = Stopwatch.StartNew();
            int cpIdx = FindCheckpointIndex(clampedTarget);
            cursorSw.Stop();

            // 2. Restauración del checkpoint compacto
            var restoreSw = Stopwatch.StartNew();
            RestoreCheckpoint(_checkpoints[cpIdx]);
            restoreSw.Stop();

            // 3. Resimulación determinista acotada del tramo [cp.TimeMs, clampedTarget]
            var resimSw = Stopwatch.StartNew();
            int resimFrames = StepTo(clampedTarget);
            resimSw.Stop();

            totalSw.Stop();
            LastSeekTelemetry = new ReplaySeekTelemetry(
                CursorSeekMs: cursorSw.Elapsed.TotalMilliseconds,
                RestoreCheckpointMs: restoreSw.Elapsed.TotalMilliseconds,
                ResimulationMs: resimSw.Elapsed.TotalMilliseconds,
                TotalSeekMs: totalSw.Elapsed.TotalMilliseconds,
                ResimulatedFrames: resimFrames,
                CheckpointCount: _checkpoints.Count,
                EstimatedCheckpointBytes: EstimateCheckpointMemoryBytes());
        }

        /// <summary>
        /// Proyecta el estado exacto reconstruido sobre un ManiaPlayfield, ManiaScoreProcessor,
        /// HitErrorSamples y LiveGameplayStatsTracker vivos, sin disparar efectos ni hitsounds.
        /// </summary>
        public void ApplyToLiveGameplay(
            ManiaPlayfield playfield,
            ManiaScoreProcessor liveScore,
            List<HitErrorSample> liveSamples,
            LiveGameplayStatsTracker? liveStats)
        {
            playfield.SetSilentSimulation(true);
            try
            {
                liveScore.RestoreState(_scoreProcessor.CaptureState());

                for (int c = 0; c < playfield.Columns.Count && c < _keyCount; c++)
                {
                    ApplyToLiveColumn(playfield.Columns[c], c);
                }

                liveSamples.Clear();
                liveSamples.AddRange(_samples);

                if (liveStats != null)
                {
                    liveStats.Reset();
                    for (int i = 0; i < _samples.Count; i++)
                    {
                        var s = _samples[i];
                        if (s.Result != HitResult.Miss && double.IsFinite(s.OffsetMs))
                            liveStats.RecordHitOffset(s.OffsetMs);
                    }
                }
            }
            finally
            {
                playfield.SetSilentSimulation(false);
            }
        }

        /// <summary>
        /// Reconstruye los drawables activos/pendientes de una columna usando correspondencia 1-a-1
        /// con Column.AllDrawables (evitando desalineación cuando _drawableHitObjects ya eliminó notas juzgadas).
        /// </summary>
        internal void ApplyToLiveColumn(Column col, int columnIndex)
        {
            var allDrawables = col.AllDrawables;
            var simColIndices = _columnObjects[columnIndex];
            int count = Math.Min(allDrawables.Count, simColIndices.Count);

            bool colHolding = false;
            for (int i = 0; i < count; i++)
            {
                if (_objects[simColIndices[i]] is LongNote lnCheck && lnCheck.State == LongNoteState.Holding)
                {
                    colHolding = true;
                    break;
                }
            }

            col.BeginRebuildActiveDrawables(
                isPressed: (_pressedMask & (1 << columnIndex)) != 0,
                isHolding: colHolding);

            for (int i = 0; i < count; i++)
            {
                var simObj = _objects[simColIndices[i]];
                var drawable = allDrawables[i];
                if (drawable is DrawableLongNote dln && simObj is LongNote simLn)
                {
                    var lnSnap = simLn.CaptureState();
                    bool isRetired = simLn.TailJudged &&
                        (simLn.TailResult != HitResult.Miss || _currentTimeMs > simLn.EndTime + 500.0);
                    HitResult? combined = simLn.TailJudged ? simLn.TailResult : null;
                    dln.RestoreLongNoteDrawableState(
                        isJudged: isRetired,
                        result: combined,
                        isHeadApplied: simLn.HeadJudged,
                        appliedHoldBreakCount: simLn.HoldBreakCount,
                        isTailApplied: simLn.TailJudged,
                        in lnSnap);
                    if (!isRetired)
                        col.ActivateRestoredDrawable(dln);
                }
                else
                {
                    drawable.RestoreBasicDrawableState(
                        isJudged: simObj.IsJudged,
                        result: simObj.IsJudged ? simObj.HitResult : null,
                        hitObjJudged: simObj.IsJudged,
                        hitObjResult: simObj.HitResult);
                    if (!simObj.IsJudged)
                        col.ActivateRestoredDrawable(drawable);
                }
            }
        }

        public ManiaHitObject GetSimulatedObject(int index) => _objects[index];
        public int ObjectCount => _objects.Length;

        private void ApplyReplayFrameMask(double timeMs, int rawMask)
        {
            int targetMask = rawMask & ((1 << _keyCount) - 1);
            int changed = _pressedMask ^ targetMask;
            if (changed == 0) return;

            int released = _pressedMask & ~targetMask;
            int pressed = targetMask & ~_pressedMask;

            // Releases antes que presses en el mismo timestamp (idéntico a ManiaReplayPlayer)
            for (int col = 0; col < _keyCount; col++)
            {
                if ((released & (1 << col)) != 0)
                {
                    _pressedMask &= ~(1 << col);
                    ProcessColumnRelease(col, timeMs);
                }
            }
            for (int col = 0; col < _keyCount; col++)
            {
                if ((pressed & (1 << col)) != 0)
                {
                    _pressedMask |= (1 << col);
                    ProcessColumnPress(col, timeMs);
                }
            }
        }

        private void ProcessColumnPress(int col, double timeMs)
        {
            AdvanceColumnCursor(col);
            var indices = _columnObjects[col];
            double missWindow = _hitWindows.WindowFor(HitResult.Miss);
            for (int i = _colCursor[col]; i < indices.Count; i++)
            {
                var obj = _objects[indices[i]];
                if (obj.StartTime > timeMs + missWindow)
                    break;
                if (obj is LongNote ln)
                {
                    if (ln.TailJudged) continue;
                    if (_scoreProcessor.UsesScoreV1 && ln.IsBroken && ln.TryResumeStableHold(timeMs))
                        return;
                    if (!ln.HeadJudged && ln.TryJudgeHead(timeMs, _hitWindows))
                    {
                        ApplyLongNoteHeadJudgement(ln, col);
                        return;
                    }
                    if (ln.HeadJudged && !ln.TailJudged && ln.State == LongNoteState.Broken && ln.HeadResult == HitResult.Miss && Math.Abs(timeMs - ln.StartTime) <= missWindow)
                    {
                        ApplyLongNoteHeadJudgement(ln, col);
                        return;
                    }
                }
                else
                {
                    if (obj.IsJudged) continue;
                    double offset = timeMs - obj.StartTime;
                    HitResult res = _hitWindows.JudgeHit(offset);
                    if (res == HitResult.None) continue;
                    obj.IsJudged = true;
                    obj.HitResult = res;
                    _scoreProcessor.ApplyResult(res);
                    _samples.Add(new HitErrorSample(timeMs, res == HitResult.Miss ? double.NaN : offset, res, col, HitNoteKind.Tap));
                    CheckFail();
                    return;
                }
            }
        }

        private void ProcessColumnRelease(int col, double timeMs)
        {
            AdvanceColumnCursor(col);
            var indices = _columnObjects[col];
            double missWindow = _hitWindows.WindowFor(HitResult.Miss);
            for (int i = _colCursor[col]; i < indices.Count; i++)
            {
                var obj = _objects[indices[i]];
                if (obj.StartTime > timeMs + missWindow)
                    break;
                if (obj is not LongNote ln || ln.TailJudged || !ln.HeadJudged)
                    continue;
                if (ln.State == LongNoteState.Holding)
                {
                    if (_scoreProcessor.UsesScoreV1)
                        _scoreProcessor.ApplyHoldComboTicks(ln.TakeStableBodyTicks(timeMs, _playbackRate));
                    ln.TryJudgeTail(timeMs, _hitWindows);
                    if (ln.TailJudged)
                    {
                        ApplyLongNoteTailJudgement(ln, col);
                    }
                    else
                    {
                        ln.UpdateHold(false);
                        _scoreProcessor.ApplyHoldBreak();
                    }
                    return;
                }
            }
        }

        private void AdvanceTimeEffects(double timeMs)
        {
            double missWindow = _hitWindows.WindowFor(HitResult.Miss);
            for (int c = 0; c < _keyCount; c++)
            {
                AdvanceColumnCursor(c);
                bool held = (_pressedMask & (1 << c)) != 0;
                var indices = _columnObjects[c];
                for (int i = _colCursor[c]; i < indices.Count; i++)
                {
                    var obj = _objects[indices[i]];
                    if (obj.StartTime > timeMs + missWindow)
                        break;

                    if (obj is LongNote ln)
                    {
                        if (ln.TailJudged) continue;

                        if (ln.IsHolding && _scoreProcessor.UsesScoreV1)
                            _scoreProcessor.ApplyHoldComboTicks(ln.TakeStableBodyTicks(timeMs, _playbackRate));

                        bool wasHeadJudged = ln.HeadJudged;
                        int breaksBefore = ln.HoldBreakCount;
                        ln.UpdateHold(held);
                        if (ln.HoldBreakCount > breaksBefore)
                            _scoreProcessor.ApplyHoldBreak();

                        ln.CheckHeadAutoMiss(timeMs, _hitWindows);
                        ln.CheckTailAutoMiss(timeMs, _hitWindows);

                        if (!wasHeadJudged && ln.HeadJudged)
                            ApplyLongNoteHeadJudgement(ln, c);
                        if (ln.TailJudged)
                            ApplyLongNoteTailJudgement(ln, c);
                    }
                    else if (!obj.IsJudged && _hitWindows.IsPastAutoMissWindow(timeMs - obj.StartTime))
                    {
                        obj.IsJudged = true;
                        obj.HitResult = HitResult.Miss;
                        _scoreProcessor.ApplyResult(HitResult.Miss);
                        _samples.Add(new HitErrorSample(obj.StartTime + _hitWindows.AutoMissWindow, double.NaN, HitResult.Miss, c, HitNoteKind.Tap));
                        CheckFail();
                    }
                }
            }
        }

        private void ApplyLongNoteHeadJudgement(LongNote ln, int col)
        {
            if (!_scoreProcessor.UsesScoreV1)
            {
                _scoreProcessor.ApplyResult(ln.HeadResult, isHoldPart: true);
                double offset = ln.HeadResult == HitResult.Miss ? double.NaN : (ln.HeadHitTime - ln.StartTime);
                _samples.Add(new HitErrorSample(ln.HeadHitTime > 0 ? ln.HeadHitTime : ln.StartTime + _hitWindows.WindowFor(HitResult.Miss), offset, ln.HeadResult, col, HitNoteKind.LongNoteHead));
                CheckFail();
            }
            else if (ln.HeadResult == HitResult.Miss)
            {
                _scoreProcessor.ApplyHoldBreak();
            }
            else
            {
                // osu!stable ScoreV1: golpear el LN Head incrementa el combo en +1 (idéntico a ManiaPlayfield.cs:905).
                _scoreProcessor.ApplyHoldComboTicks(1);
            }
        }

        private void ApplyLongNoteTailJudgement(LongNote ln, int col)
        {
            // Fuente única de verdad compartida con ManiaPlayfield: LongNote.TryJudgeTail y
            // LongNote.CheckTailAutoMiss ya calculan el juicio combinado exacto de ScoreV1
            // (o el juicio de cola independiente de Lazer/ScoreV2). No re-combinar aquí.
            HitResult applied = ln.TailResult;
            ln.IsJudged = true;
            ln.HitResult = applied;
            _scoreProcessor.ApplyResult(
                applied,
                isHoldPart: !_scoreProcessor.UsesScoreV1,
                incrementCombo: ln.ShouldIncrementComboOnTail(_scoreProcessor.UsesScoreV1));
            double eventT = ln.TailReleaseTime > 0 ? ln.TailReleaseTime : ln.EndTime;
            double offset = applied == HitResult.Miss ? double.NaN : (eventT - ln.EndTime);
            _samples.Add(new HitErrorSample(eventT, offset, applied, col, HitNoteKind.LongNoteTail));
            CheckFail();
        }

        private void CheckFail()
        {
            if (!_noFail && _scoreProcessor.HasFailed)
                _hasFailed = true;
        }

        private GameplayCheckpoint CaptureCheckpoint(double timeMs)
        {
            // Solo guardar notas/LNs en estado intermedio activo en la frontera timeMs (no finalizadas aún).
            var active = new List<CompactNoteState>(_keyCount);
            for (int i = 0; i < _objects.Length; i++)
            {
                if (_finalizedAtMs[i] <= timeMs)
                    continue; // Ya cubierta por la tabla global O(N) _finalNoteStates
                var obj = _objects[i];
                if (obj is LongNote ln && (ln.State != LongNoteState.Idle || ln.HeadJudged))
                {
                    active.Add(new CompactNoteState(i, ln.IsJudged, ln.HitResult, true, ln.CaptureState()));
                }
            }

            return new GameplayCheckpoint
            {
                TimeMs = timeMs,
                ReplayFrameIndex = _replayIndex,
                PressedMask = _pressedMask,
                ScoreState = _scoreProcessor.CaptureState(),
                HasFailed = _hasFailed,
                HitErrorSampleCount = _samples.Count,
                ActiveBoundaryNotes = active.Count == 0 ? Array.Empty<CompactNoteState>() : active.ToArray()
            };
        }

        private void RestoreCheckpoint(GameplayCheckpoint cp)
        {
            _currentTimeMs = cp.TimeMs;
            _replayIndex = cp.ReplayFrameIndex;
            _pressedMask = cp.PressedMask;
            _hasFailed = cp.HasFailed;
            _scoreProcessor.RestoreState(cp.ScoreState);

            // Restaurar en una sola pasada O(N) sin asignaciones: finalizadas <= cp.TimeMs desde tabla global, resto Idle
            for (int i = 0; i < _objects.Length; i++)
            {
                var obj = _objects[i];
                if (_finalizedAtMs[i] <= cp.TimeMs)
                {
                    var s = _finalNoteStates[i];
                    if (s.IsLongNote && obj is LongNote ln)
                        ln.RestoreState(s.LongNoteState);
                    else
                    {
                        obj.IsJudged = s.IsJudged;
                        obj.HitResult = s.HitResult;
                    }
                }
                else
                {
                    obj.ResetState();
                }
            }

            // Aplicar las pocas LNs activas en la frontera cp.TimeMs
            var active = cp.ActiveBoundaryNotes;
            for (int i = 0; i < active.Length; i++)
            {
                var s = active[i];
                if (s.IsLongNote && _objects[s.ObjectIndex] is LongNote ln)
                    ln.RestoreState(s.LongNoteState);
            }

            // Re-sincronizar cursores de columna con el estado restaurado
            Array.Clear(_colCursor, 0, _colCursor.Length);
            for (int c = 0; c < _keyCount; c++)
                AdvanceColumnCursor(c);

            _samples.Clear();
            if (cp.HitErrorSampleCount > 0 && _fullLinearSamples.Count >= cp.HitErrorSampleCount)
            {
                for (int i = 0; i < cp.HitErrorSampleCount; i++)
                    _samples.Add(_fullLinearSamples[i]);
            }
        }

        private int FindCheckpointIndex(double targetTimeMs)
        {
            int lo = 0, hi = _checkpoints.Count - 1, best = 0;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_checkpoints[mid].TimeMs <= targetTimeMs)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return best;
        }
    }
}
