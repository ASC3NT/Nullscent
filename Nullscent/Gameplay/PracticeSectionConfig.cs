#nullable enable

using System;
using System.Collections.Generic;
using Nullscent.Core.Practice;
using Nullscent.Rulesets.Mania.Objects;

namespace Nullscent.Gameplay
{
    /// <summary>
    /// Defines an A-B practice section within a beatmap (start/end timestamps in chart ms),
    /// extended in Phase 9C/9D with boundary policy, repetition caps, pauses, lead-in,
    /// per-repetition stats, and optional Progressive Rate session state.
    /// Practice sessions never write to local score records.
    /// </summary>
    public sealed class PracticeSectionConfig
    {
        public const double MinimumSectionLengthMs = 1000.0;
        public const double PreRollRealMs = 1500.0;

        public string? SegmentId { get; set; }
        public string? SegmentName { get; set; }
        public double? StartTimeMs { get; set; }
        public double? EndTimeMs { get; set; }
        public bool LoopEnabled { get; set; } = true;
        public int MaxRepetitions { get; set; } = 0; // 0 = ilimitado
        public int CompletedRepetitions { get; set; } = 0;
        public int PauseBetweenRepsMs { get; set; } = 450;
        public int LeadInMs { get; set; } = 1500;
        public SegmentBoundaryPolicy BoundaryPolicy { get; set; } = SegmentBoundaryPolicy.StrictStartIncludeTail;
        public List<AbLoopRepetitionStats> RepetitionHistory { get; set; } = new();
        public ProgressiveRateSession? ProgressiveSession { get; set; }

        public bool IsActive => StartTimeMs.HasValue || EndTimeMs.HasValue;

        public PracticeSectionConfig Clone() => new()
        {
            SegmentId = SegmentId,
            SegmentName = SegmentName,
            StartTimeMs = StartTimeMs,
            EndTimeMs = EndTimeMs,
            LoopEnabled = LoopEnabled,
            MaxRepetitions = MaxRepetitions,
            CompletedRepetitions = CompletedRepetitions,
            PauseBetweenRepsMs = PauseBetweenRepsMs,
            LeadInMs = LeadInMs,
            BoundaryPolicy = BoundaryPolicy,
            RepetitionHistory = RepetitionHistory,
            ProgressiveSession = ProgressiveSession
        };

        public static PracticeSectionConfig Normalize(
            double? startMs,
            double? endMs,
            double mapDurationMs,
            bool loopEnabled = true,
            SegmentBoundaryPolicy boundaryPolicy = SegmentBoundaryPolicy.StrictStartIncludeTail)
        {
            double maxTime = Math.Max(0.0, double.IsFinite(mapDurationMs) ? mapDurationMs : 0.0);
            double? s = startMs.HasValue && double.IsFinite(startMs.Value)
                ? Math.Clamp(startMs.Value, 0.0, maxTime)
                : null;
            double? e = endMs.HasValue && double.IsFinite(endMs.Value)
                ? Math.Clamp(endMs.Value, 0.0, maxTime)
                : null;

            if (s.HasValue && e.HasValue && e.Value < s.Value + MinimumSectionLengthMs)
                e = Math.Min(maxTime, s.Value + MinimumSectionLengthMs);

            return new PracticeSectionConfig
            {
                StartTimeMs = s,
                EndTimeMs = e,
                LoopEnabled = loopEnabled,
                BoundaryPolicy = boundaryPolicy
            };
        }

        public List<ManiaHitObject> FilterObjects(IReadOnlyList<ManiaHitObject> source) =>
            PracticeSegment.FilterSegmentObjects(source, StartTimeMs, EndTimeMs, BoundaryPolicy);

        public bool ShouldLoopAt(double currentTimeMs, double sectionLastObjectEndMs)
        {
            if (!LoopEnabled || !EndTimeMs.HasValue) return false;
            if (MaxRepetitions > 0 && CompletedRepetitions >= MaxRepetitions) return false;
            double triggerTime = Math.Max(EndTimeMs.Value, sectionLastObjectEndMs) + Math.Max(450.0, PauseBetweenRepsMs);
            return currentTimeMs >= triggerTime;
        }

        public string FormatBadge()
        {
            string a = StartTimeMs.HasValue ? FormatTimestamp(StartTimeMs.Value) : "0:00";
            string b = EndTimeMs.HasValue ? FormatTimestamp(EndTimeMs.Value) : "Fin";
            string name = !string.IsNullOrWhiteSpace(SegmentName) ? $"{SegmentName} · " : "";
            string rep = MaxRepetitions > 0
                ? $" · Rep {CompletedRepetitions + 1}/{MaxRepetitions}"
                : (CompletedRepetitions > 0 ? $" · Rep {CompletedRepetitions + 1}" : "");
            string prog = ProgressiveSession != null ? $" · Prog {ProgressiveSession.CurrentRate:0.00}x" : "";
            string loop = LoopEnabled && EndTimeMs.HasValue ? " · Bucle" : "";
            return $"PRÁCTICA A–B  {name}{a} → {b}{loop}{rep}{prog}   (F8:A  F9:B  Shift+F8:Limpiar  Ctrl+B:Bookmark)";
        }

        private static string FormatTimestamp(double ms)
        {
            int totalSec = Math.Max(0, (int)Math.Floor(ms / 1000.0));
            return $"{totalSec / 60}:{totalSec % 60:D2}";
        }
    }
}
