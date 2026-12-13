#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Nullscent.Beatmap;
using Nullscent.Rulesets.Mania.Beatmaps;
using Nullscent.Rulesets.Mania.Mods;

namespace Nullscent.Gameplay;

internal sealed record PreparedManiaMap(Beatmap.Beatmap Original, ManiaBeatmap Converted,
    ManiaAutoplay? Auto, int NoteCount, int HoldCount, double FirstNoteTime)
{
    public static PreparedManiaMap From(Beatmap.Beatmap map, IReadOnlyList<ManiaMod> mods)
    {
        var converter = new ManiaBeatmapConverter(map);
        var chart = converter.Convert();
        foreach (var mod in mods)
        {
            mod.Apply();
            if (mod is ManiaModRandom) converter.ApplyRandomization(chart.HitObjects);
            if (mod is ManiaModMirror) converter.ApplyMirror(chart.HitObjects);
        }
        var auto = mods.Any(mod => mod is ManiaModAutoplay) ? new ManiaAutoplay(chart.HitObjects, chart.KeyCount) : null;
        return new PreparedManiaMap(map, chart, auto, chart.Notes.Count(), chart.HoldNotes.Count(),
            chart.HitObjects.Count == 0 ? 0 : chart.HitObjects.Min(note => note.StartTime));
    }

    public static Task<PreparedManiaMap> Load(string path, IReadOnlyList<ManiaMod> mods) =>
        Task.Run(() => From(BeatmapParser.Parse(path), mods.ToArray()));
}
