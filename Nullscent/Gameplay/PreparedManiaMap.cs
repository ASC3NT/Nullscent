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
using Nullscent.Rulesets.Mania.Replays;
using Nullscent.Skin;
using Nullscent.IO;
using Nullscent.Audio;

namespace Nullscent.Gameplay;

internal sealed record DecodedBackground(byte[] Pixels, int Width, int Height);

internal sealed record PreparedManiaMap(Beatmap.Beatmap Original, ManiaBeatmap Converted,
    ManiaReplay? AutoReplay, int NoteCount, int HoldCount, double FirstNoteTime,
    DecodedBackground? Background = null, PreparedAudioTrack? Audio = null)
{
    public PreparedManiaMap Retry(IReadOnlyList<ManiaMod> mods) =>
        From(Original, mods, this);

    public static PreparedManiaMap From(Beatmap.Beatmap map, IReadOnlyList<ManiaMod> mods,
        PreparedManiaMap? retry = null)
    {
        var converter = new ManiaBeatmapConverter(map);
        var chart = converter.Convert();
        foreach (var mod in mods)
        {
            mod.Apply();
            if (mod is ManiaModRandom) converter.ApplyRandomization(chart.HitObjects);
            if (mod is ManiaModMirror) converter.ApplyMirror(chart.HitObjects);
        }
        var auto = mods.Any(mod => mod is ManiaModAutoplay) ? ManiaReplayPlayer.GenerateAutoReplay(chart.HitObjects, chart.KeyCount, map.Hash, map.Metadata.Title, map.Metadata.Artist, map.Metadata.Version, ManiaModRate.From(mods)) : null;
        var bg = retry != null ? retry.Background :
            TryDecodeBackgroundOffThread(BeatmapMediaPath.Resolve(map.Directory, map.Metadata.BackgroundFilename));
        _ = map.MostCommonBPM; // Compute the scroll timeline before the gameplay thread needs it.
        return new PreparedManiaMap(map, chart, auto, chart.Notes.Count(), chart.HoldNotes.Count(),
            chart.HitObjects.Count == 0 ? 0 : chart.HitObjects.Min(note => note.StartTime), bg, retry?.Audio);
    }

    public static async Task<PreparedManiaMap> Load(string path, IReadOnlyList<ManiaMod> mods,
        Task diskIdle, int audioDevice, bool legacyTempo, CancellationToken cancellation)
    {
        await diskIdle.WaitAsync(cancellation).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var map = BeatmapParser.Parse(path);
            map.UseLegacyTempo = legacyTempo;
            cancellation.ThrowIfCancellationRequested();
            var prepared = From(map, mods);
            cancellation.ThrowIfCancellationRequested();
            var audio = AudioEngine.OpenGameplayTrack(BeatmapMediaPath.Resolve(map.Directory, map.Metadata.AudioFilename),
                audioDevice, cancellation);
            if (cancellation.IsCancellationRequested)
            {
                audio.Dispose();
                cancellation.ThrowIfCancellationRequested();
            }
            return prepared with { Audio = audio };
        }, cancellation).ConfigureAwait(false);
    }

    internal static DecodedBackground? TryDecodeBackgroundOffThread(
        string? path,
        int maxDimension = 1920,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested ||
            string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            using var stream = File.OpenRead(path);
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
