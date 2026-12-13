#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Nullscent.Beatmap;
using Nullscent.Rulesets.Mania.Beatmaps;
using Nullscent.Rulesets.Mania.Mods;
using Nullscent.Skin;

namespace Nullscent.Gameplay;

internal sealed record DecodedBackground(byte[] Pixels, int Width, int Height);

internal sealed record PreparedManiaMap(Beatmap.Beatmap Original, ManiaBeatmap Converted,
    ManiaAutoplay? Auto, int NoteCount, int HoldCount, double FirstNoteTime,
    DecodedBackground? Background = null)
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
        var bg = TryDecodeBackgroundOffThread(map.Directory);
        return new PreparedManiaMap(map, chart, auto, chart.Notes.Count(), chart.HoldNotes.Count(),
            chart.HitObjects.Count == 0 ? 0 : chart.HitObjects.Min(note => note.StartTime), bg);
    }

    public static Task<PreparedManiaMap> Load(string path, IReadOnlyList<ManiaMod> mods) =>
        Task.Run(() => From(BeatmapParser.Parse(path), mods.ToArray()));

    internal static DecodedBackground? TryDecodeBackgroundOffThread(
        string? directory,
        int maxDimension = 1920,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested ||
            string.IsNullOrWhiteSpace(directory) ||
            !Directory.Exists(directory))
            return null;

        try
        {
            string? bgPath = null;
            foreach (string ext in new[] { "*.jpg", "*.jpeg", "*.png" })
            {
                if (cancellationToken.IsCancellationRequested) return null;
                var files = Directory.GetFiles(directory, ext);
                if (files.Length > 0)
                {
                    bgPath = files[0];
                    break;
                }
            }
            if (bgPath == null || cancellationToken.IsCancellationRequested) return null;

            using var stream = File.OpenRead(bgPath);
            var img = StbImageSharp.ImageResult.FromStream(stream, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
            if (cancellationToken.IsCancellationRequested || img.Width <= 0 || img.Height <= 0) return null;

            if (maxDimension > 0 && Math.Max(img.Width, img.Height) > maxDimension)
            {
                float scale = maxDimension / (float)Math.Max(img.Width, img.Height);
                int w = Math.Max(1, (int)MathF.Round(img.Width * scale));
                int h = Math.Max(1, (int)MathF.Round(img.Height * scale));
                byte[] resized = SkinAssetResolver.ResizeBilinear(img.Data, img.Width, img.Height, w, h);
                if (cancellationToken.IsCancellationRequested) return null;
                return new DecodedBackground(resized, w, h);
            }

            return new DecodedBackground(img.Data, img.Width, img.Height);
        }
        catch
        {
            return null;
        }
    }
}
