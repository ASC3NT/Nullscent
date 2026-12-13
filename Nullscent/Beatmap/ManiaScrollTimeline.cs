#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Nullscent.Beatmap
{
    /// <summary>
    /// Integrates the osu!mania tempo and scroll-effect streams into one continuous position.
    /// Positions use the dominant tempo as their baseline, independent of the player's speed.
    /// </summary>
    internal sealed class ManiaScrollTimeline
    {
        private const double DefaultBeatLength = 1000;
        private const double ReferenceBeatLength = 500;
        private readonly Segment[] _segments;

        public double MainBeatLength { get; }
        public double SongSpeedMultiplier => ReferenceBeatLength / MainBeatLength;

        public ManiaScrollTimeline(IEnumerable<TimingPoint> points, double? lastObjectTime, bool legacyTempo = false)
        {
            var changes = points.Where(p => double.IsFinite(p.Offset) && (!p.Uninherited || !double.IsNaN(p.BeatLength)))
                .OrderBy(p => p.Offset)
                .GroupBy(p => p.Offset)
                .Select(group =>
                {
                    var red = group.FirstOrDefault(point => point.Uninherited);
                    var green = group.LastOrDefault(point => !point.Uninherited);
                    // Stable-authored SV charts use extreme red lines as very
                    // slow/fast visual segments. Keep them separate from lazer's
                    // editor limits; neither branch changes judgement time.
                    double? length = red == null ? null : legacyTempo
                        ? Math.Clamp(Math.Abs(red.BeatLength), .01, 1e15)
                        : Math.Clamp(red.BeatLength, 6, 60000);
                    return new Change(group.Key, length, green ?? red!);
                }).ToArray();

            var tempos = changes.Where(change => change.BeatLength.HasValue).ToArray();
            MainBeatLength = FindMainBeatLength(tempos, lastObjectTime);

            var segments = new List<Segment>(changes.Length);
            double beatLength = DefaultBeatLength;
            double sv = 1;
            bool kiai = false;
            foreach (var change in changes)
            {
                if (lastObjectTime is double end && change.Time > end)
                    break;

                double nextSv = change.Effect.ScrollVelocityMultiplier;
                bool nextKiai = change.Effect.IsKiai;
                // Lazer keeps tempo points and only effective changes to the
                // effect stream (including kiai). Irrelevant sample events
                // must not shift the start of the scroll timeline.
                if (!change.BeatLength.HasValue && nextSv == sv && nextKiai == kiai)
                    continue;
                beatLength = change.BeatLength ?? beatLength;
                sv = nextSv;
                kiai = nextKiai;
                double position = segments.Count == 0 ? 0 : segments[^1].PositionAt(change.Time);
                segments.Add(new Segment(change.Time, position, sv * MainBeatLength / beatLength, sv));
            }

            _segments = segments.ToArray();
        }

        public double PositionAt(double time) =>
            _segments.Length == 0 ? time : _segments[Math.Max(0, FindSegment(time))].PositionAt(time);

        public double InheritedMultiplierAt(double time)
        {
            int index = FindSegment(time);
            return index < 0 ? 1 : _segments[index].InheritedMultiplier;
        }

        private int FindSegment(double time)
        {
            int low = 0;
            int high = _segments.Length;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (_segments[mid].Time <= time)
                    low = mid + 1;
                else
                    high = mid;
            }
            return low - 1;
        }

        // Count time spent at each tempo, including repeated sections. Do not
        // average BPMs: compensating green lines are authored relative to this tempo.
        private static double FindMainBeatLength(Change[] tempos, double? lastObjectTime)
        {
            if (tempos.Length == 0)
                return DefaultBeatLength;

            double end = lastObjectTime ?? tempos[^1].Time;
            double mainBeatLength = tempos
                .Select((tempo, index) =>
                {
                    double length = tempo.BeatLength.GetValueOrDefault();
                    double from = index == 0 ? 0 : tempo.Time;
                    double to = index + 1 < tempos.Length ? Math.Min(end, tempos[index + 1].Time) : end;
                    return (Length: Math.Round(length * 1000) / 1000, Duration: Math.Max(0, to - from));
                })
                .GroupBy(tempo => tempo.Length)
                .OrderByDescending(group => group.Sum(tempo => tempo.Duration))
                .First().Key;
            return Math.Clamp(mainBeatLength, tempos.Min(tempo => tempo.BeatLength!.Value), tempos.Max(tempo => tempo.BeatLength!.Value));
        }

        private readonly record struct Change(double Time, double? BeatLength, TimingPoint Effect);

        private readonly record struct Segment(double Time, double Position, double Multiplier, double InheritedMultiplier)
        {
            public double PositionAt(double time) => Position + (time - Time) * Multiplier;
        }
    }
}
