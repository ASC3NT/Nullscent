#nullable enable

using System;
using System.IO;
using System.Text;

namespace Nullscent.Audio
{
    public enum SampleLoadStatus
    {
        Loaded,
        IntentionalSilence,
        NotFound,
        Corrupted,
        UnsupportedFormat,
        DecodeError,
        FileTooLarge,
        InvalidPath
    }

    public enum AudioChannelKind
    {
        Hitsound,
        GameplaySfx,
        InterfaceSfx
    }

    /// <summary>
    /// Banco predeterminado en memoria (PCM 44.1 kHz 16-bit mono) para hitsounds (normal/soft/drum)
    /// y SFX de gameplay/interfaz, sin dependencias externas ni archivos en disco.
    /// Todos los sonidos mantienen headroom controlado (pico <= 0.70 / -3.1 dBFS) y envolventes sin clics.
    /// </summary>
    internal static class DefaultSoundBank
    {
        public const int SampleRate = 44100;
        public const float MaxGeneratedPeak = 0.70f;
        public const long MaxSingleSampleFileBytes = 8L * 1024 * 1024; // 8 MiB

        public static readonly string[] SupportedExtensions = { ".wav", ".mp3", ".ogg" };

        /// <summary>
        /// Inspecciona un archivo de audio antes de pasarlo a BASS para diferenciar
        /// silencio intencional (0 bytes o WAV RIFF válido con chunk data de 0 bytes)
        /// de archivos corruptos, formatos no soportados o excesivamente grandes.
        /// </summary>
        public static SampleLoadStatus InspectAudioFile(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
                return SampleLoadStatus.NotFound;

            string ext = Path.GetExtension(fullPath);
            bool supported = false;
            for (int i = 0; i < SupportedExtensions.Length; i++)
            {
                if (ext.Equals(SupportedExtensions[i], StringComparison.OrdinalIgnoreCase))
                {
                    supported = true;
                    break;
                }
            }
            if (!supported)
                return SampleLoadStatus.UnsupportedFormat;

            FileInfo info;
            try { info = new FileInfo(fullPath); }
            catch { return SampleLoadStatus.Corrupted; }

            if (info.Length == 0)
                return SampleLoadStatus.IntentionalSilence;

            if (info.Length > MaxSingleSampleFileBytes)
                return SampleLoadStatus.FileTooLarge;

            if (ext.Equals(".wav", StringComparison.OrdinalIgnoreCase))
                return InspectWavStructure(fullPath, info.Length);

            return SampleLoadStatus.Loaded;
        }

        /// <summary>
        /// Verifica la cabecera RIFF/WAVE y sus chunks fmt/data.
        /// Un WAV bien formado con dataSize == 0 (p. ej. los clásicos WAV silenciosos de 44 bytes de skins osu!)
        /// se clasifica como IntentionalSilence; un archivo truncado o con cabecera inválida se clasifica como Corrupted.
        /// </summary>
        private static SampleLoadStatus InspectWavStructure(string fullPath, long fileLength)
        {
            if (fileLength < 12)
                return SampleLoadStatus.Corrupted;

            try
            {
                using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                Span<byte> header = stackalloc byte[12];
                if (fs.Read(header) < 12)
                    return SampleLoadStatus.Corrupted;

                if (header[0] != (byte)'R' || header[1] != (byte)'I' || header[2] != (byte)'F' || header[3] != (byte)'F' ||
                    header[8] != (byte)'W' || header[9] != (byte)'A' || header[10] != (byte)'V' || header[11] != (byte)'E')
                {
                    return SampleLoadStatus.Corrupted;
                }

                bool hasFmt = false;
                bool hasData = false;
                uint dataSize = 0;
                Span<byte> chunkHeader = stackalloc byte[8];

                while (fs.Position + 8 <= fileLength)
                {
                    if (fs.Read(chunkHeader) < 8)
                        break;

                    uint chunkSize = BitConverter.ToUInt32(chunkHeader[4..8]);
                    if (chunkHeader[0] == (byte)'f' && chunkHeader[1] == (byte)'m' && chunkHeader[2] == (byte)'t' && chunkHeader[3] == (byte)' ')
                    {
                        hasFmt = true;
                    }
                    else if (chunkHeader[0] == (byte)'d' && chunkHeader[1] == (byte)'a' && chunkHeader[2] == (byte)'t' && chunkHeader[3] == (byte)'a')
                    {
                        hasData = true;
                        dataSize = chunkSize;
                        break;
                    }

                    long nextPos = fs.Position + chunkSize + (chunkSize & 1);
                    if (nextPos > fileLength || nextPos < fs.Position)
                        return SampleLoadStatus.Corrupted;
                    fs.Position = nextPos;
                }

                if (!hasFmt || !hasData)
                    return SampleLoadStatus.Corrupted;

                return dataSize == 0 ? SampleLoadStatus.IntentionalSilence : SampleLoadStatus.Loaded;
            }
            catch
            {
                return SampleLoadStatus.Corrupted;
            }
        }

        /// <summary>
        /// Intenta sintetizar un WAV PCM 16-bit en memoria para el nombre lógico solicitado.
        /// Devuelve null si el nombre no corresponde a un sonido predeterminado conocido.
        /// </summary>
        public static byte[]? TryBuildDefaultWav(string logicalName)
        {
            if (string.IsNullOrWhiteSpace(logicalName))
                return null;

            string key = logicalName.Trim().ToLowerInvariant();
            if (key.EndsWith(".wav", StringComparison.Ordinal)) key = key[..^4];

            float[]? samples = key switch
            {
                // Hitsounds — Normal (nítido, percusivo, equilibrado)
                "normal-hitnormal" or "hitnormal" => SynthHitNormal(baseFreq: 195f, clickFreq: 2100f, decayMs: 42f, gain: 0.62f),
                "normal-hitwhistle" or "hitwhistle" => SynthToneBurst(freqStart: 2250f, freqEnd: 2420f, durationMs: 70f, gain: 0.38f),
                "normal-hitfinish" or "hitfinish" => SynthFinish(durationMs: 175f, brightness: 0.65f, gain: 0.56f),
                "normal-hitclap" or "hitclap" => SynthClap(durationMs: 68f, centerFreq: 1550f, gain: 0.54f),

                // Hitsounds — Soft (cálido, menos agudo)
                "soft-hitnormal" => SynthHitNormal(baseFreq: 155f, clickFreq: 1350f, decayMs: 48f, gain: 0.56f),
                "soft-hitwhistle" => SynthToneBurst(freqStart: 1780f, freqEnd: 1860f, durationMs: 78f, gain: 0.34f),
                "soft-hitfinish" => SynthFinish(durationMs: 195f, brightness: 0.45f, gain: 0.50f),
                "soft-hitclap" => SynthClap(durationMs: 74f, centerFreq: 1120f, gain: 0.48f),

                // Hitsounds — Drum (cuerpo percusivo corto)
                "drum-hitnormal" => SynthHitNormal(baseFreq: 128f, clickFreq: 1750f, decayMs: 52f, gain: 0.64f),
                "drum-hitwhistle" => SynthToneBurst(freqStart: 1950f, freqEnd: 2050f, durationMs: 62f, gain: 0.38f),
                "drum-hitfinish" => SynthFinish(durationMs: 165f, brightness: 0.72f, gain: 0.58f),
                "drum-hitclap" => SynthClap(durationMs: 60f, centerFreq: 1850f, gain: 0.54f),

                // SFX Gameplay
                "combobreak" => SynthComboBreak(),

                // Metrónomo y Countdown (Fase 9G / 9I — precargados en RAM, 0 I/O en gameplay)
                "metronome-click-accent" => SynthHitNormal(baseFreq: 1650f, clickFreq: 3200f, decayMs: 22f, gain: 0.62f),
                "metronome-click-beat" => SynthHitNormal(baseFreq: 1120f, clickFreq: 2400f, decayMs: 20f, gain: 0.48f),
                "metronome-click-sub" => SynthHitNormal(baseFreq: 860f, clickFreq: 1900f, decayMs: 16f, gain: 0.34f),
                "metronome-wood-accent" => SynthToneBurst(freqStart: 1220f, freqEnd: 1180f, durationMs: 28f, gain: 0.60f),
                "metronome-wood-beat" => SynthToneBurst(freqStart: 880f, freqEnd: 850f, durationMs: 24f, gain: 0.46f),
                "metronome-wood-sub" => SynthToneBurst(freqStart: 660f, freqEnd: 640f, durationMs: 18f, gain: 0.32f),
                "metronome-beep-accent" => SynthToneBurst(freqStart: 1046f, freqEnd: 1046f, durationMs: 36f, gain: 0.50f),
                "metronome-beep-beat" => SynthToneBurst(freqStart: 784f, freqEnd: 784f, durationMs: 32f, gain: 0.40f),
                "metronome-beep-sub" => SynthToneBurst(freqStart: 587f, freqEnd: 587f, durationMs: 22f, gain: 0.28f),
                "countdown-tick" => SynthToneBurst(freqStart: 740f, freqEnd: 740f, durationMs: 55f, gain: 0.48f),
                "countdown-go" => SynthToneBurst(freqStart: 1175f, freqEnd: 1220f, durationMs: 90f, gain: 0.56f),
                "failsound" => SynthFailSound(),
                "applause" => SynthApplause(),

                // SFX Interfaz
                "menuclick" => SynthUiClick(freq: 1480f, durationMs: 22f, gain: 0.34f),
                "menuhit" => SynthUiConfirm(),
                "menuback" => SynthUiBack(),
                "select-difficulty" => SynthUiClick(freq: 1180f, durationMs: 30f, gain: 0.36f),

                _ => null
            };

            if (samples == null)
                return null;

            ApplySafePeakLimit(samples, MaxGeneratedPeak);
            return EncodeWavPcm16Mono(samples, SampleRate);
        }

        private static float[] SynthHitNormal(float baseFreq, float clickFreq, float decayMs, float gain)
        {
            int count = (int)(SampleRate * (decayMs / 1000f));
            var buf = new float[count];
            float attackSamples = SampleRate * 0.0012f; // 1.2 ms anti-click ramp

            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                float attack = i < attackSamples ? i / attackSamples : 1f;
                float envBody = MathF.Exp(-t * (1000f / (decayMs * 0.28f)));
                float envClick = MathF.Exp(-t * 360f);

                // Pitch drop corto de percusión
                float pitch = baseFreq * (1f + 0.85f * MathF.Exp(-t * 180f));
                float body = MathF.Sin(2f * MathF.PI * pitch * t) * envBody;
                float click = MathF.Sin(2f * MathF.PI * clickFreq * t) * envClick * 0.45f;
                buf[i] = (body * 0.72f + click) * attack * gain;
            }
            ApplyTailFade(buf, 64);
            return buf;
        }

        private static float[] SynthToneBurst(float freqStart, float freqEnd, float durationMs, float gain)
        {
            int count = (int)(SampleRate * (durationMs / 1000f));
            var buf = new float[count];
            float phase = 0f;
            float attackSamples = SampleRate * 0.0025f;

            for (int i = 0; i < count; i++)
            {
                float norm = i / (float)count;
                float attack = i < attackSamples ? i / attackSamples : 1f;
                float env = MathF.Exp(-norm * 4.2f) * attack;
                float freq = freqStart + (freqEnd - freqStart) * norm;
                phase += 2f * MathF.PI * freq / SampleRate;
                float s = MathF.Sin(phase) * 0.75f + MathF.Sin(phase * 2f) * 0.25f;
                buf[i] = s * env * gain;
            }
            ApplyTailFade(buf, 96);
            return buf;
        }

        private static float[] SynthFinish(float durationMs, float brightness, float gain)
        {
            int count = (int)(SampleRate * (durationMs / 1000f));
            var buf = new float[count];
            uint rng = 0x5A17C3u;
            float lp = 0f;
            float attackSamples = SampleRate * 0.002f;

            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                float attack = i < attackSamples ? i / attackSamples : 1f;
                float envLow = MathF.Exp(-t * 18f);
                float envNoise = MathF.Exp(-t * 14f);

                float noise = NextNoise(ref rng);
                lp += (noise - lp) * Math.Clamp(brightness, 0.2f, 0.9f);
                float hp = noise - lp * 0.55f;
                float sub = MathF.Sin(2f * MathF.PI * 110f * t) * envLow * 0.65f;
                buf[i] = (sub + hp * envNoise * 0.45f) * attack * gain;
            }
            ApplyTailFade(buf, 220);
            return buf;
        }

        private static float[] SynthClap(float durationMs, float centerFreq, float gain)
        {
            int count = (int)(SampleRate * (durationMs / 1000f));
            var buf = new float[count];
            uint rng = 0x9E3779B9u;
            float lp = 0f;
            float alpha = Math.Clamp(centerFreq / 4000f, 0.15f, 0.75f);

            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                // Doble micro-transiente suave de palma
                float burst1 = MathF.Exp(-t * 95f);
                float burst2 = t >= 0.009f ? MathF.Exp(-(t - 0.009f) * 65f) * 0.75f : 0f;
                float env = MathF.Min(1f, burst1 + burst2);
                float attack = i < 40 ? i / 40f : 1f;
                float n = NextNoise(ref rng);
                lp += (n - lp) * alpha;
                float band = lp - lp * 0.25f;
                float tone = MathF.Sin(2f * MathF.PI * centerFreq * 0.45f * t) * MathF.Exp(-t * 120f) * 0.25f;
                buf[i] = (band * 0.85f + tone) * env * attack * gain;
            }
            ApplyTailFade(buf, 96);
            return buf;
        }

        private static float[] SynthComboBreak()
        {
            int count = (int)(SampleRate * 0.26f);
            var buf = new float[count];
            float phase = 0f;
            float attackSamples = SampleRate * 0.004f;

            for (int i = 0; i < count; i++)
            {
                float norm = i / (float)count;
                float attack = i < attackSamples ? i / attackSamples : 1f;
                float env = MathF.Exp(-norm * 3.4f) * attack;
                float freq = 340f * MathF.Pow(0.46f, norm);
                phase += 2f * MathF.PI * freq / SampleRate;
                float s = MathF.Sin(phase) * 0.75f + MathF.Sin(phase * 1.5f) * 0.25f;
                buf[i] = s * env * 0.52f;
            }
            ApplyTailFade(buf, 256);
            return buf;
        }

        private static float[] SynthFailSound()
        {
            int count = (int)(SampleRate * 0.52f);
            var buf = new float[count];
            float phase1 = 0f;
            float phase2 = 0f;
            float attackSamples = SampleRate * 0.008f;

            for (int i = 0; i < count; i++)
            {
                float norm = i / (float)count;
                float attack = i < attackSamples ? i / attackSamples : 1f;
                float env = MathF.Exp(-norm * 2.8f) * attack;
                float freq = 220f * MathF.Pow(0.38f, norm);
                phase1 += 2f * MathF.PI * freq / SampleRate;
                phase2 += 2f * MathF.PI * (freq * 1.498f) / SampleRate;
                buf[i] = (MathF.Sin(phase1) * 0.65f + MathF.Sin(phase2) * 0.35f) * env * 0.54f;
            }
            ApplyTailFade(buf, 512);
            return buf;
        }

        private static float[] SynthApplause()
        {
            int count = (int)(SampleRate * 1.35f);
            var buf = new float[count];
            uint rng = 0x13579BDFu;
            float lp = 0f;
            float attackSamples = SampleRate * 0.08f;

            for (int i = 0; i < count; i++)
            {
                float norm = i / (float)count;
                float attack = i < attackSamples ? i / attackSamples : 1f;
                float env = MathF.Sin(MathF.Min(1f, norm) * MathF.PI * 0.5f + MathF.PI * 0.5f);
                env = MathF.Pow(MathF.Max(0f, env), 1.35f) * attack;

                // Modulación orgánica suave de palmas
                float mod = 0.72f + 0.28f * MathF.Sin(2f * MathF.PI * 11.5f * (i / (float)SampleRate));
                float n = NextNoise(ref rng);
                lp += (n - lp) * 0.22f;
                buf[i] = lp * env * mod * 0.48f;
            }
            ApplyTailFade(buf, 1024);
            return buf;
        }

        private static float[] SynthUiClick(float freq, float durationMs, float gain)
        {
            int count = (int)(SampleRate * (durationMs / 1000f));
            var buf = new float[count];
            float attackSamples = SampleRate * 0.0015f;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                float attack = i < attackSamples ? i / attackSamples : 1f;
                float env = MathF.Exp(-t * (1000f / (durationMs * 0.30f))) * attack;
                buf[i] = MathF.Sin(2f * MathF.PI * freq * t) * env * gain;
            }
            ApplyTailFade(buf, 48);
            return buf;
        }

        private static float[] SynthUiConfirm()
        {
            int count = (int)(SampleRate * 0.075f);
            var buf = new float[count];
            float phase = 0f;
            for (int i = 0; i < count; i++)
            {
                float norm = i / (float)count;
                float attack = i < 64 ? i / 64f : 1f;
                float env = MathF.Exp(-norm * 3.8f) * attack;
                float freq = norm < 0.38f ? 660f : 880f;
                phase += 2f * MathF.PI * freq / SampleRate;
                buf[i] = MathF.Sin(phase) * env * 0.40f;
            }
            ApplyTailFade(buf, 96);
            return buf;
        }

        private static float[] SynthUiBack()
        {
            int count = (int)(SampleRate * 0.068f);
            var buf = new float[count];
            float phase = 0f;
            for (int i = 0; i < count; i++)
            {
                float norm = i / (float)count;
                float attack = i < 64 ? i / 64f : 1f;
                float env = MathF.Exp(-norm * 4.0f) * attack;
                float freq = 580f - 210f * norm;
                phase += 2f * MathF.PI * freq / SampleRate;
                buf[i] = MathF.Sin(phase) * env * 0.38f;
            }
            ApplyTailFade(buf, 96);
            return buf;
        }

        private static float NextNoise(ref uint state)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return (state & 0xFFFF) / 32767.5f - 1f;
        }

        private static void ApplyTailFade(float[] samples, int fadeSamples)
        {
            int n = Math.Min(fadeSamples, samples.Length);
            for (int i = 0; i < n; i++)
            {
                float factor = 1f - (i / (float)n);
                samples[samples.Length - n + i] *= factor;
            }
        }

        private static void ApplySafePeakLimit(float[] samples, float maxPeak)
        {
            float peak = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float a = MathF.Abs(samples[i]);
                if (a > peak) peak = a;
            }
            if (peak > maxPeak && peak > 1e-6f)
            {
                float scale = maxPeak / peak;
                for (int i = 0; i < samples.Length; i++)
                    samples[i] *= scale;
            }
        }

        public static byte[] EncodeWavPcm16Mono(float[] samples, int sampleRate)
        {
            int dataBytes = samples.Length * 2;
            using var ms = new MemoryStream(44 + dataBytes);
            using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
            bw.Write("RIFF"u8);
            bw.Write(36 + dataBytes);
            bw.Write("WAVEfmt "u8);
            bw.Write(16);
            bw.Write((short)1); // PCM
            bw.Write((short)1); // Mono
            bw.Write(sampleRate);
            bw.Write(sampleRate * 2);
            bw.Write((short)2);
            bw.Write((short)16);
            bw.Write("data"u8);
            bw.Write(dataBytes);
            for (int i = 0; i < samples.Length; i++)
            {
                short pcm = (short)Math.Clamp((int)MathF.Round(samples[i] * 32767f), short.MinValue, short.MaxValue);
                bw.Write(pcm);
            }
            bw.Flush();
            return ms.ToArray();
        }
    }
}
