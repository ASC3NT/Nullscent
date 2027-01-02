#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using Nullscent.Beatmap;
using Nullscent.Rulesets.Mania.Objects;

namespace Nullscent.Core.Practice
{
    // =========================================================================
    // 9B — Bookmarks & Persistent Segments
    // =========================================================================

    public sealed class BeatmapBookmark
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
        public double TimeMs { get; set; }
        public string Label { get; set; } = "Bookmark";
        public string? Description { get; set; }
        public string? ColorHex { get; set; }
        public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

        public BeatmapBookmark Clone() => new()
        {
            Id = Id,
            TimeMs = TimeMs,
            Label = Label,
            Description = Description,
            ColorHex = ColorHex,
            CreatedUtc = CreatedUtc
        };
    }

    /// <summary>
    /// Política explícita de evaluación de notas y Long Notes en los límites [StartTimeMs, EndTimeMs] de un segmento:
    /// - StrictStartIncludeTail (default): incluye toda nota con StartTime en [A, B]. Las LNs que comienzan antes de A
    ///   se excluyen limpiamente; las LNs que comienzan dentro de [A, B] y cuya cola supera B conservan su cola completa
    ///   para evitar juicios artificialmente cortados.
    /// - StrictContained: solo incluye notas y LNs cuyo StartTime y EndTime están completamente dentro de [A, B].
    /// </summary>
    public enum SegmentBoundaryPolicy : byte
    {
        StrictStartIncludeTail = 0,
        StrictContained = 1
    }

    public sealed class PracticeSegment
    {
        public const double MinimumLengthMs = 1000.0;

        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
        public string Name { get; set; } = "Segmento";
        public double StartTimeMs { get; set; }
        public double EndTimeMs { get; set; }
        public string? ColorHex { get; set; }
        public string? BookmarkStartId { get; set; }
        public string? BookmarkEndId { get; set; }
        public SegmentBoundaryPolicy BoundaryPolicy { get; set; } = SegmentBoundaryPolicy.StrictStartIncludeTail;
        public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

        public bool IsValid =>
            double.IsFinite(StartTimeMs) && double.IsFinite(EndTimeMs) &&
            StartTimeMs >= 0.0 && EndTimeMs >= StartTimeMs + MinimumLengthMs;

        public PracticeSegment Clone() => new()
        {
            Id = Id,
            Name = Name,
            StartTimeMs = StartTimeMs,
            EndTimeMs = EndTimeMs,
            ColorHex = ColorHex,
            BookmarkStartId = BookmarkStartId,
            BookmarkEndId = BookmarkEndId,
            BoundaryPolicy = BoundaryPolicy,
            CreatedUtc = CreatedUtc
        };

        public static List<ManiaHitObject> FilterSegmentObjects(
            IReadOnlyList<ManiaHitObject> source,
            double? startMs,
            double? endMs,
            SegmentBoundaryPolicy policy = SegmentBoundaryPolicy.StrictStartIncludeTail)
        {
            if (source == null || source.Count == 0)
                return new List<ManiaHitObject>();
            if (!startMs.HasValue && !endMs.HasValue)
                return new List<ManiaHitObject>(source);

            double minStart = startMs ?? double.NegativeInfinity;
            double maxEnd = endMs ?? double.PositiveInfinity;
            var filtered = new List<ManiaHitObject>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                var obj = source[i];
                if (obj.StartTime + 1.0 < minStart) continue;
                if (obj.StartTime - 1.0 > maxEnd) continue;
                if (policy == SegmentBoundaryPolicy.StrictContained && obj is LongNote ln && ln.EndTime - 1.0 > maxEnd)
                    continue;
                filtered.Add(obj);
            }
            return filtered;
        }
    }

    // =========================================================================
    // 9C — A/B Loop Practice (per-rep stats & loop session)
    // =========================================================================

    public sealed record AbLoopRepetitionStats(
        int RepetitionIndex,
        double Rate,
        double Accuracy,
        long Score,
        int MaxCombo,
        int Misses,
        int ComboBreaks,
        double? UnstableRate,
        double? MaPaRatio,
        DateTimeOffset CompletedUtc);

    public sealed class AbLoopConfig
    {
        public bool AutoRepeat { get; set; } = true;
        public int MaxRepetitions { get; set; } = 0; // 0 = ilimitado
        public int PauseBetweenRepsMs { get; set; } = 600;
        public int LeadInMs { get; set; } = 1500;
        public SegmentBoundaryPolicy BoundaryPolicy { get; set; } = SegmentBoundaryPolicy.StrictStartIncludeTail;

        public void Validate()
        {
            MaxRepetitions = Math.Clamp(MaxRepetitions, 0, 500);
            PauseBetweenRepsMs = Math.Clamp(PauseBetweenRepsMs, 0, 10_000);
            LeadInMs = Math.Clamp(LeadInMs, 0, 5_000);
        }
    }

    // =========================================================================
    // 9D — Progressive Rate Training
    // =========================================================================

    public enum ProgressiveRateFailurePolicy : byte
    {
        Hold = 0,
        StepDown = 1
    }

    public sealed class ProgressiveRateConfig
    {
        public bool Enabled { get; set; } = false;
        public double InitialRate { get; set; } = 0.80;
        public double MinRate { get; set; } = 0.50;
        public double MaxRate { get; set; } = 1.50;
        public double TargetRate { get; set; } = 1.00;
        public double StepUp { get; set; } = 0.05;
        public double StepDown { get; set; } = 0.05;
        public double MinAccuracy { get; set; } = 96.0;
        public double? MaxUnstableRate { get; set; }
        public double? MinMaPaRatio { get; set; }
        public int? MaxMisses { get; set; } = 5;
        public int? MaxComboBreaks { get; set; }
        public int RequiredConsecutivePasses { get; set; } = 1;
        public ProgressiveRateFailurePolicy FailurePolicy { get; set; } = ProgressiveRateFailurePolicy.Hold;

        public void Validate()
        {
            MinRate = Math.Clamp(double.IsFinite(MinRate) ? MinRate : 0.50, 0.25, 2.00);
            MaxRate = Math.Clamp(double.IsFinite(MaxRate) ? MaxRate : 1.50, MinRate, 2.00);
            InitialRate = Math.Clamp(double.IsFinite(InitialRate) ? InitialRate : 0.80, MinRate, MaxRate);
            TargetRate = Math.Clamp(double.IsFinite(TargetRate) ? TargetRate : 1.00, MinRate, MaxRate);
            StepUp = Math.Clamp(double.IsFinite(StepUp) ? StepUp : 0.05, 0.01, 0.50);
            StepDown = Math.Clamp(double.IsFinite(StepDown) ? StepDown : 0.05, 0.01, 0.50);
            MinAccuracy = Math.Clamp(double.IsFinite(MinAccuracy) ? MinAccuracy : 96.0, 0.0, 100.0);
            RequiredConsecutivePasses = Math.Clamp(RequiredConsecutivePasses, 1, 20);
        }
    }

    public sealed record ProgressiveRateAttemptMetrics(
        double Accuracy,
        int Misses,
        int ComboBreaks,
        double? UnstableRate,
        double? MaPaRatio,
        bool Failed);

    public sealed record ProgressiveRateDecision(
        bool PassedAttempt,
        double PreviousRate,
        double NextRate,
        int ConsecutivePasses,
        bool TargetReached,
        string Summary);

    /// <summary>
    /// Motor determinista de Progressive Rate Training.
    /// Solo evalúa y modifica la velocidad entre intentos/repeticiones, nunca durante una ejecución activa.
    /// </summary>
    public sealed class ProgressiveRateSession
    {
        private readonly ProgressiveRateConfig _config;
        private readonly List<ProgressiveRateDecision> _history = new();

        public double CurrentRate { get; private set; }
        public int ConsecutivePasses { get; private set; }
        public IReadOnlyList<ProgressiveRateDecision> History => _history;

        public ProgressiveRateSession(ProgressiveRateConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _config.Validate();
            CurrentRate = RoundRate(_config.InitialRate);
        }

        public ProgressiveRateDecision EvaluateCompletedAttempt(ProgressiveRateAttemptMetrics m)
        {
            bool pass = !m.Failed && m.Accuracy >= _config.MinAccuracy;
            if (pass && _config.MaxMisses.HasValue && m.Misses > _config.MaxMisses.Value)
                pass = false;
            if (pass && _config.MaxComboBreaks.HasValue && m.ComboBreaks > _config.MaxComboBreaks.Value)
                pass = false;
            if (pass && _config.MaxUnstableRate.HasValue)
            {
                if (!m.UnstableRate.HasValue || m.UnstableRate.Value > _config.MaxUnstableRate.Value)
                    pass = false;
            }
            if (pass && _config.MinMaPaRatio.HasValue)
            {
                if (!m.MaPaRatio.HasValue || m.MaPaRatio.Value < _config.MinMaPaRatio.Value)
                    pass = false;
            }

            double prevRate = CurrentRate;
            double nextRate = prevRate;
            string summary;

            if (pass)
            {
                ConsecutivePasses++;
                if (ConsecutivePasses >= _config.RequiredConsecutivePasses)
                {
                    ConsecutivePasses = 0;
                    double ceiling = Math.Min(_config.MaxRate, _config.TargetRate);
                    nextRate = RoundRate(Math.Min(ceiling, prevRate + _config.StepUp));
                    summary = nextRate > prevRate
                        ? $"Aprobado: subiendo velocidad {prevRate:0.00}x → {nextRate:0.00}x"
                        : $"Objetivo alcanzado ({nextRate:0.00}x)";
                }
                else
                {
                    summary = $"Aprobado ({ConsecutivePasses}/{_config.RequiredConsecutivePasses}): manteniendo {prevRate:0.00}x";
                }
            }
            else
            {
                ConsecutivePasses = 0;
                if (_config.FailurePolicy == ProgressiveRateFailurePolicy.StepDown)
                {
                    nextRate = RoundRate(Math.Max(_config.MinRate, prevRate - _config.StepDown));
                    summary = nextRate < prevRate
                        ? $"No superado: bajando velocidad {prevRate:0.00}x → {nextRate:0.00}x"
                        : $"No superado: en velocidad mínima ({nextRate:0.00}x)";
                }
                else
                {
                    summary = $"No superado: manteniendo {prevRate:0.00}x";
                }
            }

            CurrentRate = nextRate;
            bool targetReached = pass && CurrentRate >= _config.TargetRate - 0.001;
            var decision = new ProgressiveRateDecision(pass, prevRate, nextRate, ConsecutivePasses, targetReached, summary);
            _history.Add(decision);
            return decision;
        }

        private static double RoundRate(double r) => Math.Round(Math.Clamp(r, 0.25, 2.00), 2, MidpointRounding.AwayFromZero);
    }

    // =========================================================================
    // 9E — Smart Auto Retry
    // =========================================================================

    public sealed class SmartAutoRetryConfig
    {
        /// <summary>Desactivado por defecto para no sorprender al jugador.</summary>
        public bool Enabled { get; set; } = false;
        public double? MinAccuracy { get; set; }
        public int? MaxMisses { get; set; }
        public int? MaxComboBreaks { get; set; }
        public double? MaxUnstableRate { get; set; }
        public double? MinMaPaRatio { get; set; }
        public bool RetryOnFail { get; set; } = false;
        public bool RetryOnUnreachableGoal { get; set; } = false;

        public double GracePeriodMs { get; set; } = 3000.0;
        public int MinJudgements { get; set; } = 10;
        public double CooldownMs { get; set; } = 1500.0;
        public int MaxConsecutiveRetries { get; set; } = 20;

        public void Validate()
        {
            GracePeriodMs = Math.Clamp(double.IsFinite(GracePeriodMs) ? GracePeriodMs : 3000.0, 0.0, 30_000.0);
            MinJudgements = Math.Clamp(MinJudgements, 1, 500);
            CooldownMs = Math.Clamp(double.IsFinite(CooldownMs) ? CooldownMs : 1500.0, 250.0, 15_000.0);
            MaxConsecutiveRetries = Math.Clamp(MaxConsecutiveRetries, 1, 100);
        }
    }

    public readonly record struct SmartRetryLiveSnapshot(
        double ElapsedRealMs,
        int TotalJudgements,
        double Accuracy,
        double? MaxAchievableAccuracy,
        int Misses,
        int ComboBreaks,
        double? UnstableRate,
        double? MaPaRatio,
        bool HasFailed);

    public readonly record struct SmartRetryDecision(bool ShouldRetry, string? Reason);

    public sealed class SmartAutoRetryGuard
    {
        private readonly SmartAutoRetryConfig _config;
        private int _consecutiveRetries;
        private double _lastRetryTimestampMs = double.NegativeInfinity;
        private bool _manuallyCancelled;

        public int ConsecutiveRetries => _consecutiveRetries;
        public bool IsManuallyCancelled => _manuallyCancelled;

        public SmartAutoRetryGuard(SmartAutoRetryConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _config.Validate();
        }

        public void CancelManually() => _manuallyCancelled = true;
        public void ResetConsecutiveCounter() { _consecutiveRetries = 0; _manuallyCancelled = false; }

        /// <summary>
        /// Evalúa si procede un reinicio automático en O(1) con 0 asignaciones en caso negativo.
        /// Nunca dispara reinicios falsos por métricas ausentes o estadísticamente insuficientes.
        /// </summary>
        public SmartRetryDecision Evaluate(in SmartRetryLiveSnapshot snap, double wallClockMs, double? targetAccuracyGoal = null)
        {
            if (!_config.Enabled || _manuallyCancelled)
                return default;

            if (_consecutiveRetries >= _config.MaxConsecutiveRetries)
                return default;

            if (wallClockMs - _lastRetryTimestampMs < _config.CooldownMs)
                return default;

            // El fallo real del mapa puede disparar retry incluso antes de MinJudgements si está habilitado
            if (_config.RetryOnFail && snap.HasFailed)
                return Trigger(wallClockMs, "Fallo del mapa");

            if (snap.ElapsedRealMs < _config.GracePeriodMs || snap.TotalJudgements < _config.MinJudgements)
                return default;

            if (_config.MaxMisses.HasValue && snap.Misses > _config.MaxMisses.Value)
                return Trigger(wallClockMs, $"Misses ({snap.Misses} > {_config.MaxMisses.Value})");

            if (_config.MaxComboBreaks.HasValue && snap.ComboBreaks > _config.MaxComboBreaks.Value)
                return Trigger(wallClockMs, $"Combo breaks ({snap.ComboBreaks} > {_config.MaxComboBreaks.Value})");

            if (_config.MinAccuracy.HasValue && snap.Accuracy < _config.MinAccuracy.Value)
                return Trigger(wallClockMs, $"Precisión ({snap.Accuracy:0.00}% < {_config.MinAccuracy.Value:0.00}%)");

            if (_config.MaxUnstableRate.HasValue && snap.UnstableRate.HasValue && snap.TotalJudgements >= Math.Max(15, _config.MinJudgements) &&
                snap.UnstableRate.Value > _config.MaxUnstableRate.Value)
                return Trigger(wallClockMs, $"UR ({snap.UnstableRate.Value:0.0} > {_config.MaxUnstableRate.Value:0.0})");

            if (_config.MinMaPaRatio.HasValue && snap.MaPaRatio.HasValue && snap.TotalJudgements >= Math.Max(15, _config.MinJudgements) &&
                snap.MaPaRatio.Value < _config.MinMaPaRatio.Value)
                return Trigger(wallClockMs, $"MA:PA ({snap.MaPaRatio.Value:0.00} < {_config.MinMaPaRatio.Value:0.00})");

            if (_config.RetryOnUnreachableGoal && targetAccuracyGoal.HasValue && snap.MaxAchievableAccuracy.HasValue &&
                snap.MaxAchievableAccuracy.Value + 0.0001 < targetAccuracyGoal.Value)
                return Trigger(wallClockMs, $"Objetivo inalcanzable (máx {snap.MaxAchievableAccuracy.Value:0.00}% < {targetAccuracyGoal.Value:0.00}%)");

            return default;
        }

        private SmartRetryDecision Trigger(double wallClockMs, string reason)
        {
            _consecutiveRetries++;
            _lastRetryTimestampMs = wallClockMs;
            return new SmartRetryDecision(true, reason);
        }
    }

    // =========================================================================
    // 9F — Practice Goals
    // =========================================================================

    public enum PracticeGoalScope : byte { Beatmap = 0, Segment = 1, Session = 2 }

    public enum PracticeGoalMetric : byte
    {
        Accuracy = 0,
        Score = 1,
        Combo = 2,
        UnstableRate = 3,
        MeanAbsErrorMs = 4,
        MaPaRatio = 5,
        Misses = 6,
        ComboBreaks = 7,
        Rate = 8,
        Repetitions = 9,
        EffectiveTimeSeconds = 10,
        ColumnAccuracy = 11
    }

    public enum PracticeGoalComparison : byte { GreaterOrEqual = 0, LessOrEqual = 1 }

    public sealed class PracticeGoal
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
        public string Name { get; set; } = "Objetivo";
        public PracticeGoalScope Scope { get; set; } = PracticeGoalScope.Beatmap;
        public string? SegmentId { get; set; }
        public PracticeGoalMetric Metric { get; set; } = PracticeGoalMetric.Accuracy;
        public PracticeGoalComparison Comparison { get; set; } = PracticeGoalComparison.GreaterOrEqual;
        public double TargetValue { get; set; } = 98.0;
        public int? ColumnIndex { get; set; }
        public bool Enabled { get; set; } = true;
        public int AchievedCount { get; set; }
        public DateTimeOffset? LastAchievedUtc { get; set; }

        public PracticeGoal Clone() => new()
        {
            Id = Id,
            Name = Name,
            Scope = Scope,
            SegmentId = SegmentId,
            Metric = Metric,
            Comparison = Comparison,
            TargetValue = TargetValue,
            ColumnIndex = ColumnIndex,
            Enabled = Enabled,
            AchievedCount = AchievedCount,
            LastAchievedUtc = LastAchievedUtc
        };
    }

    public sealed record PracticeGoalMeasurement(
        double? Accuracy = null,
        int? Score = null,
        int? Combo = null,
        double? UnstableRate = null,
        double? MeanAbsErrorMs = null,
        double? MaPaRatio = null,
        int? Misses = null,
        int? ComboBreaks = null,
        double? Rate = null,
        int? Repetitions = null,
        double? EffectiveTimeSeconds = null,
        IReadOnlyList<double?>? ColumnAccuracies = null);

    public readonly record struct PracticeGoalEvalResult(bool HasValue, bool IsMet, double? MeasuredValue, double Progress01);

    public static class PracticeGoalEvaluator
    {
        /// <summary>
        /// Evalúa un objetivo de práctica. Una métrica ausente o no finita NUNCA se considera cumplida.
        /// </summary>
        public static PracticeGoalEvalResult Evaluate(PracticeGoal goal, PracticeGoalMeasurement m)
        {
            if (goal == null || !goal.Enabled || !double.IsFinite(goal.TargetValue))
                return new PracticeGoalEvalResult(false, false, null, 0.0);

            double? value = goal.Metric switch
            {
                PracticeGoalMetric.Accuracy => m.Accuracy,
                PracticeGoalMetric.Score => m.Score,
                PracticeGoalMetric.Combo => m.Combo,
                PracticeGoalMetric.UnstableRate => m.UnstableRate,
                PracticeGoalMetric.MeanAbsErrorMs => m.MeanAbsErrorMs,
                PracticeGoalMetric.MaPaRatio => m.MaPaRatio,
                PracticeGoalMetric.Misses => m.Misses,
                PracticeGoalMetric.ComboBreaks => m.ComboBreaks,
                PracticeGoalMetric.Rate => m.Rate,
                PracticeGoalMetric.Repetitions => m.Repetitions,
                PracticeGoalMetric.EffectiveTimeSeconds => m.EffectiveTimeSeconds,
                PracticeGoalMetric.ColumnAccuracy =>
                    goal.ColumnIndex.HasValue && m.ColumnAccuracies != null &&
                    goal.ColumnIndex.Value >= 0 && goal.ColumnIndex.Value < m.ColumnAccuracies.Count
                        ? m.ColumnAccuracies[goal.ColumnIndex.Value]
                        : null,
                _ => null
            };

            if (!value.HasValue || !double.IsFinite(value.Value))
                return new PracticeGoalEvalResult(false, false, null, 0.0);

            double v = value.Value;
            bool met = goal.Comparison == PracticeGoalComparison.GreaterOrEqual
                ? v >= goal.TargetValue - 1e-6
                : v <= goal.TargetValue + 1e-6;

            double progress;
            if (met)
            {
                progress = 1.0;
            }
            else if (goal.Comparison == PracticeGoalComparison.GreaterOrEqual)
            {
                progress = goal.TargetValue > 0 ? Math.Clamp(v / goal.TargetValue, 0.0, 0.999) : 0.0;
            }
            else
            {
                progress = v > 0 && goal.TargetValue >= 0
                    ? Math.Clamp((goal.TargetValue + 1.0) / (v + 1.0), 0.0, 0.999)
                    : 0.0;
            }

            return new PracticeGoalEvalResult(true, met, v, progress);
        }
    }

    // =========================================================================
    // 9G — Countdown & Lead-In
    // =========================================================================

    public enum CountdownVisualStyle : byte { Minimal = 0, Pulse = 1, Bar = 2 }

    public sealed class CountdownConfig
    {
        public int DurationSeconds { get; set; } = 0; // 0 = desactivado por defecto en gameplay normal
        public CountdownVisualStyle Style { get; set; } = CountdownVisualStyle.Pulse;
        public bool PlaySound { get; set; } = true;
        public float Volume { get; set; } = 0.70f;
        public int LeadInMs { get; set; } = 1500;
        public bool ShowOnResume { get; set; } = false;
        public bool ShowOnSegmentStart { get; set; } = true;

        public void Validate()
        {
            DurationSeconds = Math.Clamp(DurationSeconds, 0, 5);
            Volume = Math.Clamp(float.IsFinite(Volume) ? Volume : 0.70f, 0f, 1f);
            LeadInMs = Math.Clamp(LeadInMs, 0, 5000);
        }
    }

    public sealed class CountdownTracker
    {
        private double _remainingMs;
        private double _totalMs;
        private int _lastAnnouncedSecond = -1;

        public bool IsActive => _remainingMs > 0.0;
        public double RemainingMs => _remainingMs;
        public double Progress01 => _totalMs > 0.0 ? Math.Clamp(1.0 - (_remainingMs / _totalMs), 0.0, 1.0) : 1.0;
        public int CurrentDisplaySecond => _remainingMs > 0.0 ? (int)Math.Ceiling(_remainingMs / 1000.0) : 0;

        public void Start(double durationMs)
        {
            _totalMs = Math.Max(0.0, durationMs);
            _remainingMs = _totalMs;
            _lastAnnouncedSecond = -1;
        }

        public void Cancel()
        {
            _remainingMs = 0.0;
            _totalMs = 0.0;
            _lastAnnouncedSecond = -1;
        }

        /// <summary>Avanza la cuenta regresiva en ms reales; retorna el número de tick sonoro recién cruzado (o 0 si no hubo cambio).</summary>
        public int Update(double deltaRealMs)
        {
            if (_remainingMs <= 0.0 || deltaRealMs <= 0.0)
                return 0;

            _remainingMs = Math.Max(0.0, _remainingMs - deltaRealMs);
            int sec = CurrentDisplaySecond;
            if (sec > 0 && sec != _lastAnnouncedSecond)
            {
                _lastAnnouncedSecond = sec;
                return sec;
            }
            return 0;
        }
    }

    // =========================================================================
    // 9H — Column Practice
    // =========================================================================

    public enum ColumnPracticePreset : byte
    {
        All = 0,
        LeftHand = 1,
        RightHand = 2,
        Custom = 3
    }

    public sealed class ColumnPracticeConfig
    {
        public ColumnPracticePreset Preset { get; set; } = ColumnPracticePreset.All;
        public ulong CustomColumnMask { get; set; } = ulong.MaxValue;
        public float ExcludedColumnAlpha { get; set; } = 0.22f;
        /// <summary>
        /// false = ayuda puramente visual (las reglas de juicio y scoring no cambian).
        /// true  = modo modificado: las columnas excluidas no se evalúan ni drenan HP; el intento se separa de récords normales.
        /// </summary>
        public bool ExcludeFromEvaluation { get; set; } = false;

        public void Validate()
        {
            ExcludedColumnAlpha = Math.Clamp(float.IsFinite(ExcludedColumnAlpha) ? ExcludedColumnAlpha : 0.22f, 0.05f, 1.0f);
        }

        public ulong ResolveActiveMask(int keyCount)
        {
            int k = Math.Clamp(keyCount, 1, 18);
            ulong allMask = k >= 64 ? ulong.MaxValue : ((1UL << k) - 1UL);
            if (Preset == ColumnPracticePreset.All)
                return allMask;

            if (Preset == ColumnPracticePreset.LeftHand)
            {
                int leftCount = Math.Max(1, k / 2);
                return (1UL << leftCount) - 1UL;
            }

            if (Preset == ColumnPracticePreset.RightHand)
            {
                int leftCount = k / 2;
                ulong leftMask = (1UL << leftCount) - 1UL;
                ulong rightMask = allMask & ~leftMask;
                return rightMask == 0 ? allMask : rightMask;
            }

            ulong custom = CustomColumnMask & allMask;
            return custom == 0 ? allMask : custom;
        }

        public bool IsColumnActive(int columnIndex, int keyCount)
        {
            if (columnIndex < 0 || columnIndex >= keyCount) return false;
            return (ResolveActiveMask(keyCount) & (1UL << columnIndex)) != 0;
        }

        public bool HasExcludedColumns(int keyCount)
        {
            int k = Math.Clamp(keyCount, 1, 18);
            ulong allMask = (1UL << k) - 1UL;
            return ResolveActiveMask(k) != allMask;
        }

        public bool IsModifiedGameplayRules(int keyCount) => ExcludeFromEvaluation && HasExcludedColumns(keyCount);
    }

    // =========================================================================
    // 9I — Metronome Training (synced to Beatmap TimingPoints, 0 drift, 0 alloc)
    // =========================================================================

    public enum MetronomeSoundStyle : byte { Click = 0, Woodblock = 1, Beep = 2 }

    public enum MetronomeTickKind : byte { None = 0, Accent = 1, Beat = 2, Subdivision = 3 }

    public sealed class MetronomeConfig
    {
        public bool Enabled { get; set; } = false;
        public float Volume { get; set; } = 0.65f;
        public MetronomeSoundStyle SoundStyle { get; set; } = MetronomeSoundStyle.Click;
        public bool AccentFirstBeat { get; set; } = true;
        public int Subdivision { get; set; } = 1; // 1 = negras, 2 = corcheas, 4 = semicorcheas
        public bool PlayDuringLeadIn { get; set; } = true;

        public void Validate()
        {
            Volume = Math.Clamp(float.IsFinite(Volume) ? Volume : 0.65f, 0f, 1f);
            if (Subdivision is not (1 or 2 or 4)) Subdivision = 1;
        }
    }

    /// <summary>
    /// Metrónomo sincronizado directamente con el reloj de gameplay y los TimingPoints no heredados.
    /// No utiliza temporizadores independientes (cero drift acumulado respecto del audio) ni asigna en Update().
    /// </summary>
    public sealed class MetronomeEngine
    {
        private readonly struct TempoSection
        {
            public readonly double OffsetMs;
            public readonly double BeatLengthMs;
            public readonly int Meter;
            public TempoSection(double offsetMs, double beatLengthMs, int meter)
            {
                OffsetMs = offsetMs;
                BeatLengthMs = beatLengthMs;
                Meter = meter;
            }
        }

        private readonly TempoSection[] _sections;
        private int _lastSectionIndex = -1;
        private long _lastSubdivisionIndex = long.MinValue;

        public MetronomeEngine(IReadOnlyList<TimingPoint>? timingPoints)
        {
            if (timingPoints == null || timingPoints.Count == 0)
            {
                _sections = new[] { new TempoSection(0.0, 500.0, 4) };
                return;
            }

            var list = new List<TempoSection>(16);
            for (int i = 0; i < timingPoints.Count; i++)
            {
                var tp = timingPoints[i];
                if (tp.Uninherited && double.IsFinite(tp.BeatLength) && tp.BeatLength > 1.0 && double.IsFinite(tp.Offset))
                {
                    int meter = tp.Meter > 0 ? tp.Meter : 4;
                    list.Add(new TempoSection(tp.Offset, tp.BeatLength, meter));
                }
            }

            if (list.Count == 0)
            {
                _sections = new[] { new TempoSection(0.0, 500.0, 4) };
            }
            else
            {
                list.Sort((a, b) => a.OffsetMs.CompareTo(b.OffsetMs));
                _sections = list.ToArray();
            }
        }

        public void ResetAt(double chartTimeMs, int subdivision)
        {
            int sub = subdivision is 1 or 2 or 4 ? subdivision : 1;
            int idx = FindSectionIndex(chartTimeMs);
            _lastSectionIndex = idx;
            ref readonly var sec = ref _sections[idx];
            double stepMs = sec.BeatLengthMs / sub;
            _lastSubdivisionIndex = (long)Math.Floor((chartTimeMs - sec.OffsetMs) / stepMs);
        }

        /// <summary>
        /// Evalúa si el reloj de gameplay cruzó un pulso o subdivisión en O(log T) con 0 asignaciones.
        /// </summary>
        public MetronomeTickKind Update(double chartTimeMs, MetronomeConfig config, double firstObjectTimeMs)
        {
            if (!config.Enabled || !double.IsFinite(chartTimeMs))
                return MetronomeTickKind.None;

            if (!config.PlayDuringLeadIn && chartTimeMs < firstObjectTimeMs - 1.0)
                return MetronomeTickKind.None;

            int sub = config.Subdivision is 1 or 2 or 4 ? config.Subdivision : 1;
            int idx = FindSectionIndex(chartTimeMs);
            ref readonly var sec = ref _sections[idx];
            double stepMs = sec.BeatLengthMs / sub;
            long currentStep = (long)Math.Floor((chartTimeMs - sec.OffsetMs) / stepMs);

            if (_lastSectionIndex != idx)
            {
                _lastSectionIndex = idx;
                _lastSubdivisionIndex = currentStep;
                return ClassifyTick(currentStep, sec.Meter, sub, config.AccentFirstBeat);
            }

            if (currentStep <= _lastSubdivisionIndex)
                return MetronomeTickKind.None;

            // Si hubo un salto grande (> 4 pasos, p. ej. seek o desfase), resincronizar sin disparar ráfaga
            if (currentStep - _lastSubdivisionIndex > 4)
            {
                _lastSubdivisionIndex = currentStep;
                return MetronomeTickKind.None;
            }

            _lastSubdivisionIndex = currentStep;
            return ClassifyTick(currentStep, sec.Meter, sub, config.AccentFirstBeat);
        }

        private static MetronomeTickKind ClassifyTick(long step, int meter, int sub, bool accentFirstBeat)
        {
            long modSub = ((step % sub) + sub) % sub;
            if (modSub != 0)
                return MetronomeTickKind.Subdivision;

            long beat = step >= 0 ? step / sub : -((-step + sub - 1) / sub);
            int m = Math.Max(1, meter);
            long modMeter = ((beat % m) + m) % m;
            return accentFirstBeat && modMeter == 0 ? MetronomeTickKind.Accent : MetronomeTickKind.Beat;
        }

        private int FindSectionIndex(double timeMs)
        {
            int lo = 0, hi = _sections.Length - 1, best = 0;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                if (_sections[mid].OffsetMs <= timeMs)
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

    // =========================================================================
    // 9J — Beatmap Composition Stats (Objects, Taps, Long Notes, LN Ratio)
    // =========================================================================

    public readonly record struct BeatmapCompositionStats(int ObjectCount, int? TapNoteCount, int? LongNoteCount)
    {
        public bool HasBreakdown => TapNoteCount.HasValue && LongNoteCount.HasValue;

        public double? LongNoteRatioPercent =>
            HasBreakdown && ObjectCount > 0
                ? Math.Clamp(100.0 * LongNoteCount!.Value / ObjectCount, 0.0, 100.0)
                : (HasBreakdown && ObjectCount == 0 ? 0.0 : null);

        public string FormatCompact()
        {
            if (!HasBreakdown)
                return $"{ObjectCount} obj";
            double ratio = LongNoteRatioPercent ?? 0.0;
            return string.Create(CultureInfo.InvariantCulture,
                $"{ObjectCount} obj · {TapNoteCount!.Value} Tap · {LongNoteCount!.Value} LN ({ratio:0.#}%)");
        }
    }
}
