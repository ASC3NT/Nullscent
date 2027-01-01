#nullable enable

using Nullscent.Beatmap;
using Nullscent.Rulesets.Mania.Objects;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nullscent.Rulesets.Mania.Beatmaps
{
    public class ManiaBeatmapConverter
    {
        private readonly Beatmap.Beatmap _beatmap;
        private readonly int _targetColumns;
        private readonly Random _random;

        public ManiaBeatmapConverter(Beatmap.Beatmap beatmap, int? targetColumns = null)
        {
            _beatmap = beatmap;
            _targetColumns = targetColumns ?? beatmap.KeyCount;
            _random = new Random(beatmap.Metadata?.Title?.GetHashCode() ?? 0);
        }

        public ManiaBeatmap Convert()
        {
            var maniaObjects = new List<ManiaHitObject>();

            foreach (var hitObject in _beatmap.HitObjects)
            {
                int column = CalculateColumn(hitObject.X, _targetColumns);
                var samples = CreateSamples(hitObject);

                if (hitObject.IsLongNote)
                {
                    maniaObjects.Add(new HoldNote
                    {
                        StartTime = hitObject.Time,
                        EndTime = hitObject.EndTime,
                        Column = column,
                        Samples = samples,
                        HitSound = hitObject.HitSound,
                        SampleFileName = hitObject.SampleFileName
                    });
                }
                else
                {
                    maniaObjects.Add(new Note
                    {
                        StartTime = hitObject.Time,
                        Column = column,
                        Samples = samples,
                        HitSound = hitObject.HitSound,
                        SampleFileName = hitObject.SampleFileName
                    });
                }
            }

            return new ManiaBeatmap
            {
                HitObjects = maniaObjects,
                Metadata = _beatmap.Metadata,
                KeyCount = _targetColumns,
                TimingPoints = _beatmap.TimingPoints,
                OriginalBeatmap = _beatmap
            };
        }

        private int CalculateColumn(int x, int columns)
        {
            return Math.Clamp((int)Math.Floor(x * columns / 512.0), 0, columns - 1);
        }

        private HitSampleInfo[] CreateSamples(HitObject hitObject)
        {
            TimingPoint? activeTp = FindActiveTimingPoint(hitObject.Time);

            // Regla oficial osu!:
            // - normalSet == 0 -> hereda TimingPoint.SampleSet (si 0 -> normal=1)
            // - additionSet == 0 -> hereda normalSet efectivo
            // - customIndex == 0 -> hereda TimingPoint.SampleIndex
            // - volume == 0 -> hereda TimingPoint.Volume (default 100), piso mínimo 5%
            int normalSetId = hitObject.NormalSampleSet > 0
                ? hitObject.NormalSampleSet
                : (activeTp != null && activeTp.SampleSet > 0 ? activeTp.SampleSet : 1);
            int additionSetId = hitObject.AdditionSampleSet > 0
                ? hitObject.AdditionSampleSet
                : normalSetId;
            int customIndex = hitObject.CustomSampleIndex > 0
                ? hitObject.CustomSampleIndex
                : (activeTp?.SampleIndex ?? 0);
            int volume = hitObject.SampleVolume > 0
                ? hitObject.SampleVolume
                : (activeTp != null && activeTp.Volume > 0 ? activeTp.Volume : 100);
            volume = Math.Clamp(volume, 5, 100);

            string normalBank = SampleSetIdToBank(normalSetId);
            string additionBank = SampleSetIdToBank(additionSetId);
            string? customSuffix = customIndex >= 2 ? customIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

            var samples = new List<HitSampleInfo>(4)
            {
                new HitSampleInfo("hitnormal", normalBank, volume, customSuffix)
            };

            if ((hitObject.HitSound & 2) != 0) samples.Add(new HitSampleInfo("hitwhistle", additionBank, volume, customSuffix));
            if ((hitObject.HitSound & 4) != 0) samples.Add(new HitSampleInfo("hitfinish", additionBank, volume, customSuffix));
            if ((hitObject.HitSound & 8) != 0) samples.Add(new HitSampleInfo("hitclap", additionBank, volume, customSuffix));

            return samples.ToArray();
        }

        private TimingPoint? FindActiveTimingPoint(double timeMs)
        {
            var tps = _beatmap.TimingPoints;
            if (tps == null || tps.Count == 0)
                return null;

            TimingPoint? active = tps[0];
            for (int i = 0; i < tps.Count; i++)
            {
                // En osu!, tanto timing points heredados (verdes) como no heredados (rojos)
                // definen SampleSet, SampleIndex y Volume a partir de su Offset.
                if (tps[i].Offset <= timeMs + 0.001)
                    active = tps[i];
                else
                    break;
            }
            return active;
        }

        internal static string SampleSetIdToBank(int sampleSetId) => sampleSetId switch
        {
            2 => "soft",
            3 => "drum",
            _ => "normal"
        };

        public void ApplyRandomization(List<ManiaHitObject> hitObjects)
        {
            var columnMapping = Enumerable.Range(0, _targetColumns).OrderBy(x => _random.Next()).ToList();
            foreach (var hitObject in hitObjects)
                hitObject.Column = columnMapping[hitObject.Column];
        }

        public void ApplyMirror(List<ManiaHitObject> hitObjects)
        {
            foreach (var hitObject in hitObjects)
                hitObject.Column = _targetColumns - 1 - hitObject.Column;
        }
    }

    public class ManiaBeatmap
    {
        public List<ManiaHitObject> HitObjects { get; set; } = new();
        public BeatmapMetadata? Metadata { get; set; }
        public int KeyCount { get; set; }
        public List<TimingPoint> TimingPoints { get; set; } = new();
        public Beatmap.Beatmap? OriginalBeatmap { get; set; }

        public IEnumerable<Note> Notes => HitObjects.OfType<Note>();
        public IEnumerable<HoldNote> HoldNotes => HitObjects.OfType<HoldNote>();
        public int TotalHitObjects => HitObjects.Count;
    }
}
