#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Threading;
using ManagedBass;
using Nullscent.Gameplay;
using Nullscent.Rulesets.Mania.Mods;
using Nullscent.Rulesets.Mania.Objects;

namespace Nullscent.Audio;

internal static class GameplayAudioTests
{
    internal static void Run()
    {
        if (AudioEngine.CanBuffer(0, long.MaxValue) || AudioEngine.CanBuffer(128 << 20, long.MaxValue)
            || AudioEngine.CanBuffer(8 << 20, 10 << 20) || !AudioEngine.CanBuffer(8 << 20, 128 << 20))
            throw new Exception("Audio buffer budget");

        TestDefaultSoundBankQuality();

        string dir = Directory.CreateTempSubdirectory("ns-audio-").FullName;
        string skinDir = Directory.CreateTempSubdirectory("ns-skin-audio-").FullName;
        string path = Path.Combine(dir, "track.wav");
        string chart = Path.Combine(dir, "test.osu");
        if (!Bass.Init(0)) throw new Exception($"BASS silent device: {Bass.LastError}");
        try
        {
            WriteSilentPcmWav(path, 44100);
            File.WriteAllText(chart, """
                osu file format v14
                [General]
                AudioFilename: track.wav
                Mode: 3
                [Difficulty]
                CircleSize:4
                [TimingPoints]
                0,500,4,2,0,80,1,0
                150,-100,4,3,2,60,0,0
                [HitObjects]
                64,192,100,1,8,0:0:0:0:
                192,192,200,128,2,500:0:0:0:75:custom_ln.wav
                """);

            // Verificar parseo correcto de extras en Tap y LN (el volumen 75 de LN no se confunde con SampleFileName)
            var parsedBeatmap = Beatmap.BeatmapParser.Parse(chart);
            if (parsedBeatmap.HitObjects.Count != 2) throw new Exception("Expected 2 parsed hit objects");
            var tapObj = parsedBeatmap.HitObjects[0];
            var lnObj = parsedBeatmap.HitObjects[1];
            if (lnObj.SampleVolume != 75 || lnObj.SampleFileName != "custom_ln.wav")
                throw new Exception($"LN extras misparsed: vol={lnObj.SampleVolume}, file='{lnObj.SampleFileName}'");

            var mods = new ManiaMod[] { new ManiaModAutoplay() };
            var prepared = PreparedManiaMap.From(parsedBeatmap, mods);
            var convertedTap = prepared.Converted.HitObjects[0];
            var convertedLn = prepared.Converted.HitObjects[1];
            if (convertedTap.Samples.Length != 2 || convertedTap.Samples[0].Bank != "soft" || convertedTap.Samples[0].Volume != 80)
                throw new Exception("Tap sample inheritance from timing point failed");
            if (convertedLn.Samples.Length != 2 || convertedLn.Samples[0].Bank != "drum" ||
                convertedLn.Samples[0].CustomSampleBank != "2" || convertedLn.Samples[0].Volume != 75)
                throw new Exception("LN sample inheritance from inherited timing point failed");

            // Inspección tipada de archivos (silencio intencional vs corrupto vs formato no soportado vs path traversal)
            TestSampleInspectionAndResolution(dir, skinDir);

            // Caché BASS, 0 lookups de disco durante gameplay, coalescencia de acordes 7K y control de volumen
            using (var sounds = new HitSoundPlayer { BaseDirectory = dir, SkinDirectory = skinDir })
            {
                sounds.Initialize();
                sounds.UseSkinHitsounds = false;
                sounds.UseDefaultFallback = false;
                int sample = sounds.PrepareSample("track");
                if (sample == 0 || sample != sounds.PrepareSample("track.wav") || sounds.SampleLookups != 1)
                    throw new Exception("BASS sample cache");

                using var column = new Rulesets.Mania.UI.Column(0, 0, 64, 600, null!, 5, sounds);
                var score = new Rulesets.Mania.Scoring.ManiaScoreProcessor(100, 0, 5, false, new());
                for (int i = 0; i < 100; i++)
                    column.AddHitObject(new Note
                    {
                        StartTime = 100 * i, SampleFileName = i % 2 == 0 ? "track" : "missing-fixture"
                    });
                int before = sounds.SampleLookups;
                if (before != 3) throw new Exception($"Expected 3 distinct lookups, got {before}");
                for (int i = 0; i < 100; i++) column.OnKeyPress(100 * i, score);
                if (score.Combo != 100) throw new Exception("Expected 100 successful judgements");
                if (sounds.SampleLookups != before) throw new Exception("Disk lookup during judgement");

                // Coalescencia simultánea en acorde 7K (mismo sample handle) + preservación de capas distintas
                sounds.UseDefaultFallback = true;
                sounds.HitsoundVolume = 1.0f;
                int hNorm = sounds.PrepareSample("normal-hitnormal");
                int hClap = sounds.PrepareSample("normal-hitclap");
                int hFin = sounds.PrepareSample("normal-hitfinish");
                if (hNorm == 0 || hClap == 0 || hFin == 0)
                    throw new Exception("Default fallback samples failed to load");

                int playedBefore = sounds.PlayedCount;
                int coalescedBefore = sounds.CoalescedCount;
                for (int k = 0; k < 7; k++)
                    sounds.PlayPreparedSample(hNorm);
                if (sounds.PlayedCount - playedBefore != 1 || sounds.CoalescedCount - coalescedBefore != 6)
                    throw new Exception($"Expected 7K chord coalescing (1 played, 6 coalesced), got {sounds.PlayedCount - playedBefore}/{sounds.CoalescedCount - coalescedBefore}");

                // Capas de distintos handles en el mismo instante NO deben suprimirse entre sí
                int playedLayers = sounds.PlayedCount;
                sounds.PlayPreparedNote(new PreparedNoteAudio(new[] { hClap, hFin }, 1.0f));
                if (sounds.PlayedCount - playedLayers != 2)
                    throw new Exception("Distinct sample layers in same hit must not suppress each other");

                // Regresión: un mapa SIN hitsounds propios pero con TimingPoint Volume=2 (5%) NO debe aplastar los hitsounds de la skin/default
                var lowTpNote = new Note
                {
                    StartTime = 562,
                    Samples = new[] { new HitSampleInfo("hitnormal", "normal", volume: 5) }
                };
                var lowTpPrepared = sounds.PrepareNoteAudio(lowTpNote);
                if (MathF.Abs(lowTpPrepared.VolumeMultiplier - 1.0f) > 0.001f)
                    throw new Exception($"Skin/default hitsound must not be crushed by map TimingPoint volume=5% (got {lowTpPrepared.VolumeMultiplier:F2})");

                // En cambio, un sample propio del beatmap (custom file) con OverrideMapHitsounds=false SÍ respeta su volumen
                sounds.OverrideMapHitsounds = false;
                var mapOwnedNote = new Note
                {
                    StartTime = 600,
                    SampleFileName = "track.wav",
                    Samples = new[] { new HitSampleInfo("hitnormal", "normal", volume: 75) }
                };
                var mapOwnedPrepared = sounds.PrepareNoteAudio(mapOwnedNote);
                if (MathF.Abs(mapOwnedPrepared.VolumeMultiplier - 0.75f) > 0.001f)
                    throw new Exception($"Beatmap-owned sample must respect sampleVolume=75% (got {mapOwnedPrepared.VolumeMultiplier:F2})");

                // Volumen 0% suprime reproducción sin error; 25%/50%/100% escalan limpiamente
                sounds.HitsoundVolume = 0f;
                int silentBefore = sounds.SilentSuppressedCount;
                sounds.PlayGameplaySfx("combobreak");
                if (sounds.SilentSuppressedCount <= silentBefore)
                    throw new Exception("0% HitsoundVolume should suppress playback cleanly");
                sounds.HitsoundVolume = 0.5f;
                sounds.PlayApplause();
                sounds.StopApplause();

                sounds.UseDefaultFallback = false;
                sounds.BaseDirectory = Path.Combine(dir, "different");
                if (sounds.PrepareSample("track") != 0) throw new Exception("Stale sample from previous map");

                Console.WriteLine($"[GameplayAudioTests] Audio telemetry: played={sounds.PlayedCount}, coalesced={sounds.CoalescedCount}, silent={sounds.SilentSuppressedCount}, dropped={sounds.DroppedCount}, cacheBytes={sounds.CacheMemoryBytes}");
            }

            using (var fallback = AudioEngine.OpenGameplayTrack(path, 0, CancellationToken.None, 0))
                if (fallback.InMemory) throw new Exception("Expected streaming on low memory");
            using var track = AudioEngine.OpenGameplayTrack(path, 0, CancellationToken.None, 128 << 20);
            prepared = PreparedManiaMap.From(parsedBeatmap, mods) with { Audio = track };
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
            Console.WriteLine("[GameplayAudioTests] Memory playback, hitsounds, SFX, coalescing and retry tests passed.");
        }
        finally
        {
            Bass.Free();
            try { Directory.Delete(dir, recursive: true); } catch { }
            try { Directory.Delete(skinDir, recursive: true); } catch { }
        }
    }

    private static void TestDefaultSoundBankQuality()
    {
        string[] expectedNames =
        {
            "normal-hitnormal", "normal-hitwhistle", "normal-hitfinish", "normal-hitclap",
            "soft-hitnormal", "soft-hitwhistle", "soft-hitfinish", "soft-hitclap",
            "drum-hitnormal", "drum-hitwhistle", "drum-hitfinish", "drum-hitclap",
            "combobreak", "failsound", "applause",
            "menuclick", "menuhit", "menuback", "select-difficulty"
        };

        float globalPeak = 0f;
        int clippingSamples = 0;
        foreach (string name in expectedNames)
        {
            byte[]? wav = DefaultSoundBank.TryBuildDefaultWav(name);
            if (wav == null || wav.Length <= 44)
                throw new Exception($"DefaultSoundBank missing or empty sound: {name}");

            int sampleCount = (wav.Length - 44) / 2;
            float peak = 0f;
            for (int i = 0; i < sampleCount; i++)
            {
                short s = BitConverter.ToInt16(wav, 44 + i * 2);
                float f = MathF.Abs(s / 32768f);
                if (f > peak) peak = f;
                if (f >= 0.999f) clippingSamples++;
            }
            if (peak <= 0.01f || peak > DefaultSoundBank.MaxGeneratedPeak + 0.02f)
                throw new Exception($"DefaultSoundBank '{name}' peak out of safe headroom range: {peak:F3}");

            float first = MathF.Abs(BitConverter.ToInt16(wav, 44) / 32768f);
            float last = MathF.Abs(BitConverter.ToInt16(wav, wav.Length - 2) / 32768f);
            if (first > 0.05f || last > 0.05f)
                throw new Exception($"DefaultSoundBank '{name}' has click at boundary (first={first:F3}, last={last:F3})");

            if (peak > globalPeak) globalPeak = peak;
        }
        if (clippingSamples > 0)
            throw new Exception($"DefaultSoundBank produced {clippingSamples} clipped samples");

        Console.WriteLine($"[GameplayAudioTests] DefaultSoundBank verified ({expectedNames.Length} sounds, maxPeak={globalPeak:F3}, clipping=0).");
    }

    private static void TestSampleInspectionAndResolution(string mapDir, string skinDir)
    {
        // 1. Archivo de 0 bytes -> IntentionalSilence
        string zeroFile = Path.Combine(skinDir, "zero.wav");
        File.WriteAllBytes(zeroFile, Array.Empty<byte>());
        if (DefaultSoundBank.InspectAudioFile(zeroFile) != SampleLoadStatus.IntentionalSilence)
            throw new Exception("0-byte file must be IntentionalSilence");

        // 2. WAV RIFF válido de 44 bytes con dataSize=0 -> IntentionalSilence
        string silent44 = Path.Combine(skinDir, "combobreak.wav");
        WriteSilentPcmWav(silent44, 0);
        if (new FileInfo(silent44).Length != 44 || DefaultSoundBank.InspectAudioFile(silent44) != SampleLoadStatus.IntentionalSilence)
            throw new Exception("44-byte valid empty RIFF WAV must be IntentionalSilence");

        // 3. Archivo de 44 bytes basura (NO RIFF) -> Corrupted (jamás confundido con silencio intencional)
        string corrupt44 = Path.Combine(skinDir, "normal-hitnormal.wav");
        File.WriteAllBytes(corrupt44, Enumerable.Repeat((byte)0xAB, 44).ToArray());
        if (DefaultSoundBank.InspectAudioFile(corrupt44) != SampleLoadStatus.Corrupted)
            throw new Exception("44-byte garbage file must be Corrupted, not IntentionalSilence");

        // 4. Formato no soportado -> UnsupportedFormat
        string txtFile = Path.Combine(skinDir, "bad.txt");
        File.WriteAllText(txtFile, "not audio");
        if (DefaultSoundBank.InspectAudioFile(txtFile) != SampleLoadStatus.UnsupportedFormat)
            throw new Exception(".txt must be UnsupportedFormat");

        // 5. Path traversal bloqueado
        if (HitSoundPlayer.TryResolveSafeRelative(mapDir, "../../Windows/System32/cmd.exe", out _))
            throw new Exception("Path traversal must be blocked");

        // 6. Verificar comportamiento en HitSoundPlayer:
        //    - combobreak (silencio intencional en skin) NO cae al default.
        //    - normal-hitnormal (corrupto en skin) SÍ cae al default para no dejar sin sonido al jugador.
        using var player = new HitSoundPlayer { BaseDirectory = mapDir, SkinDirectory = skinDir };
        player.Initialize();
        var cbEntry = player.ResolveSampleEntry("combobreak", AudioChannelKind.GameplaySfx, allowDefaultFallback: true);
        if (cbEntry.Status != SampleLoadStatus.IntentionalSilence || cbEntry.Handle != 0)
            throw new Exception("IntentionalSilence in skin must suppress default fallback");

        var hitEntry = player.ResolveSampleEntry("normal-hitnormal", AudioChannelKind.Hitsound, allowDefaultFallback: true);
        if (hitEntry.Status != SampleLoadStatus.Loaded || hitEntry.Handle == 0)
            throw new Exception("Corrupted skin hitsound should fall back cleanly to DefaultSoundBank");
    }

    private static void WriteSilentPcmWav(string path, int sampleCount)
    {
        int dataBytes = sampleCount * 2;
        using var wav = new BinaryWriter(File.Create(path));
        wav.Write("RIFF"u8);
        wav.Write(dataBytes + 36);
        wav.Write("WAVEfmt "u8);
        wav.Write(16);
        wav.Write((short)1);
        wav.Write((short)1);
        wav.Write(44100);
        wav.Write(88200);
        wav.Write((short)2);
        wav.Write((short)16);
        wav.Write("data"u8);
        wav.Write(dataBytes);
        if (dataBytes > 0)
            wav.Write(new byte[dataBytes]);
    }
}
