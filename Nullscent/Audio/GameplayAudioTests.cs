using System;
using System.IO;
using System.Threading;
using ManagedBass;
using Nullscent.Gameplay;
using Nullscent.Rulesets.Mania.Mods;

namespace Nullscent.Audio;

internal static class GameplayAudioTests
{
    internal static void Run()
    {
        if (AudioEngine.CanBuffer(0, long.MaxValue) || AudioEngine.CanBuffer(128 << 20, long.MaxValue)
            || AudioEngine.CanBuffer(8 << 20, 10 << 20) || !AudioEngine.CanBuffer(8 << 20, 128 << 20))
            throw new Exception("Audio buffer budget");

        string dir = Directory.CreateTempSubdirectory("ns-audio-").FullName;
        string path = Path.Combine(dir, "track.wav");
        string chart = Path.Combine(dir, "test.osu");
        if (!Bass.Init(0)) throw new Exception($"BASS silent device: {Bass.LastError}");
        try
        {
            using (var wav = new BinaryWriter(File.Create(path)))
            {
                wav.Write("RIFF"u8);
                wav.Write(44100 * 2 + 36);
                wav.Write("WAVEfmt "u8);
                wav.Write(16);
                wav.Write((short)1);
                wav.Write((short)1);
                wav.Write(44100);
                wav.Write(88200);
                wav.Write((short)2);
                wav.Write((short)16);
                wav.Write("data"u8);
                wav.Write(88200);
                wav.Write(new byte[88200]);
            }
            File.WriteAllText(chart, """
                osu file format v14
                [General]
                AudioFilename: track.wav
                Mode: 3
                [Difficulty]
                CircleSize:4
                [TimingPoints]
                0,500,4,2,0,100,1,0
                [HitObjects]
                64,192,100,1,0
                192,192,200,128,0,500:0:0:0:0:
                """);
            var mods = new ManiaMod[] { new ManiaModAutoplay() };
            using (var fallback = AudioEngine.OpenGameplayTrack(path, 0, CancellationToken.None, 0))
                if (fallback.InMemory) throw new Exception("Expected streaming on low memory");
            using var track = AudioEngine.OpenGameplayTrack(path, 0, CancellationToken.None, 128 << 20);
            var prepared = PreparedManiaMap.From(Beatmap.BeatmapParser.Parse(chart), mods) with { Audio = track };
            if (!track.InMemory) throw new Exception("Small WAV did not load into RAM");
            File.Delete(path);
            File.Delete(chart);
            using var engine = new AudioEngine();
            engine.UseTrack(track);
            if (Math.Abs(engine.LengthMs - 1000) > 1) throw new Exception("RAM stream duration");
            var retry = prepared.Retry(mods);
            if (retry.Audio != track || retry.Converted == prepared.Converted || retry.HoldCount != 1 ||
                retry.Auto == prepared.Auto ||
                retry.Converted.HitObjects[0] == prepared.Converted.HitObjects[0])
                throw new Exception("Retry must reuse media and reset objects");
            engine.UseTrack(retry.Audio!);
            engine.ReleaseTrack();
            Console.WriteLine("[GameplayAudioTests] Memory playback source and retry without source files passed.");
        }
        finally
        {
            Bass.Free();
            File.Delete(path);
            File.Delete(chart);
            Directory.Delete(dir);
        }
    }
}
