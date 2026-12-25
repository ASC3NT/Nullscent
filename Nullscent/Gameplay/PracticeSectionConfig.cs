#nullable enable

using System;
using System.Collections.Generic;
using Nullscent.Rulesets.Mania.Objects;

namespace Nullscent.Gameplay
{
    /// <summary>
    /// Defines an A-B practice section within a beatmap (start/end timestamps in chart ms).
    /// Practice sessions never write to local score records.
    /// </summary>
    public sealed class PracticeSectionConfig
    {
        public const double MinimumSectionLengthMs = 1000.0;
        public const double PreRollRealMs = 1500.0;

        public double? StartTimeMs { get; set; }
        public double? EndTimeMs { get; set; }
        public bool LoopEnabled { get; set; } = true;

        public bool IsActive => StartTimeMs.HasValue || EndTimeMs.HasValue;

        public PracticeSectionConfig Clone() => new()
        {
            StartTimeMs = StartTimeMs,
            EndTimeMs = EndTimeMs,
            LoopEnabled = LoopEnabled
        };

        public static PracticeSectionConfig Normalize(double? startMs, double? endMs, double mapDurationMs, bool loopEnabled = true)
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
                LoopEnabled = loopEnabled
            };
        }

        public List<ManiaHitObject> FilterObjects(IReadOnlyList<ManiaHitObject> source)
        {
            if (!IsActive) return new List<ManiaHitObject>(source);

            double minStart = StartTimeMs ?? double.NegativeInfinity;
            double maxStart = EndTimeMs ?? double.PositiveInfinity;
            var filtered = new List<ManiaHitObject>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                var obj = source[i];
                if (obj.StartTime + 1.0 < minStart) continue;
                if (obj.StartTime - 1.0 > maxStart) continue;
                filtered.Add(obj);
            }
            return filtered;
        }

        public bool ShouldLoopAt(double currentTimeMs, double sectionLastObjectEndMs)
        {
            if (!LoopEnabled || !EndTimeMs.HasValue) return false;
            double triggerTime = Math.Max(EndTimeMs.Value, sectionLastObjectEndMs) + 450.0;
            return currentTimeMs >= triggerTime;
        }

        public string FormatBadge()
        {
            string a = StartTimeMs.HasValue ? FormatTimestamp(StartTimeMs.Value) : "0:00";
            string b = EndTimeMs.HasValue ? FormatTimestamp(EndTimeMs.Value) : "Fin";
            string loop = LoopEnabled && EndTimeMs.HasValue ? " · Bucle" : "";
            return $"PRÁCTICA A–B  {a} → {b}{loop}   (F8:A  F9:B  Shift+F8:Limpiar)";
        }

        private static string FormatTimestamp(double ms)
        {
            int totalSec = Math.Max(0, (int)Math.Floor(ms / 1000.0));
            return $"{totalSec / 60}:{totalSec % 60:D2}";
        }
    }
}
