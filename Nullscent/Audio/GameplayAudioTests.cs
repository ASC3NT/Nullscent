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
            using (var sounds = new HitSoundPlayer { BaseDirectory = dir })
            {
                sounds.Initialize();
                sounds.UseSkinHitsounds = false;
                int sample = sounds.PrepareSample("track");
                if (sample == 0 || sample != sounds.PrepareSample("track.wav") || sounds.SampleLookups != 1)
                    throw new Exception("BASS sample cache");
                using var column = new Rulesets.Mania.UI.Column(0, 0, 64, 600, null!, 5, sounds);
                var score = new Rulesets.Mania.Scoring.ManiaScoreProcessor(100, 0, 5, false, new());
                for (int i = 0; i < 100; i++)
                    column.AddHitObject(new Rulesets.Mania.Objects.Note
                    {
                        StartTime = 100 * i, SampleFileName = i % 2 == 0 ? "track" : "missing-fixture"
                    });
                int before = sounds.SampleLookups;
                if (before != 3) throw new Exception("Expected one lookup per distinct sample");
                for (int i = 0; i < 100; i++) column.OnKeyPress(100 * i, score);
                if (score.Combo != 100) throw new Exception("Expected 100 successful judgements");
                if (sounds.SampleLookups != before) throw new Exception("Disk lookup during judgement");
                sounds.BaseDirectory = Path.Combine(dir, "different");
                if (sounds.PrepareSample("track") != 0) throw new Exception("Stale sample from previous map");
            }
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
                retry.AutoReplay == prepared.AutoReplay ||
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
