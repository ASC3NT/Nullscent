#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Nullscent.Rulesets.Mania.Replays
{
    /// <summary>
    /// Decodes legacy osu!mania (.osr) replay files into Nullscent's ManiaReplay format.
    /// Reads binary header, decompresses LZMA payload, and converts w|x|y|z frames into column bitmasks.
    /// </summary>
    internal static class OsrReplayDecoder
    {
        public static ManiaReplay Load(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return Decode(fs);
        }

        public static ManiaReplay Decode(Stream stream)
        {
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

            byte gameMode = reader.ReadByte();
            if (gameMode != 3)
                throw new InvalidDataException($"El replay .osr corresponde al modo {gameMode}, no a osu!mania (modo 3).");

            int version = reader.ReadInt32();
            string beatmapHash = ReadOsuString(reader);
            string playerName = ReadOsuString(reader);
            _ = ReadOsuString(reader); // replay hash

            ushort count300 = reader.ReadUInt16();
            ushort count100 = reader.ReadUInt16();
            ushort count50 = reader.ReadUInt16();
            ushort countGeki = reader.ReadUInt16(); // MAX (300g)
            ushort countKatu = reader.ReadUInt16(); // 200
            ushort countMiss = reader.ReadUInt16();

            int totalScore = reader.ReadInt32();
            ushort maxCombo = reader.ReadUInt16();
            _ = reader.ReadByte(); // perfect combo flag
            int legacyMods = reader.ReadInt32();
            _ = ReadOsuString(reader); // life bar graph
            long timestampTicks = reader.ReadInt64();

            int compressedLength = reader.ReadInt32();
            var frames = new List<ManiaReplayFrame>();
            if (compressedLength > 0)
            {
                byte[] compressed = reader.ReadBytes(compressedLength);
                if (compressed.Length != compressedLength)
                    throw new EndOfStreamException("Payload LZMA truncado en archivo .osr.");

                byte[] rawBytes = LzmaDecoder.Decompress(compressed);
                string payload = Encoding.UTF8.GetString(rawBytes);
                ParseFrames(payload, frames);
            }

            var (modsText, rate, isScoreV2, isAuto) = DecodeLegacyMods(legacyMods);
            int totalHits = countGeki + count300 + countKatu + count100 + count50 + countMiss;
            double acc = totalHits > 0
                ? ((countGeki + count300) * 300.0 + countKatu * 200.0 + count100 * 100.0 + count50 * 50.0) / (totalHits * 300.0) * 100.0
                : 0.0;

            DateTime playedUtc = timestampTicks >= DateTime.MinValue.Ticks && timestampTicks <= DateTime.MaxValue.Ticks
                ? new DateTime(timestampTicks, DateTimeKind.Utc)
                : DateTime.UtcNow;

            return new ManiaReplay
            {
                FormatVersion = 1,
                SourceFormat = "osr",
                BeatmapHash = beatmapHash,
                PlayerName = string.IsNullOrWhiteSpace(playerName) ? "osu! Player" : playerName,
                Mods = modsText,
                Rate = rate,
                IsScoreV1 = !isScoreV2,
                IsAutoplay = isAuto,
                Score = totalScore,
                MaxCombo = maxCombo,
                Accuracy = acc,
                Grade = ComputeGrade(acc, countMiss),
                PerfectCount = countGeki,
                GreatCount = count300,
                GoodCount = countKatu,
                OkCount = count100,
                MehCount = count50,
                MissCount = countMiss,
                PlayedAtUtc = playedUtc,
                Frames = frames
            };
        }

        internal static void ParseFrames(string payload, List<ManiaReplayFrame> destination)
        {
            if (string.IsNullOrWhiteSpace(payload)) return;

            double currentTime = 0.0;
            double lastAcceptedTime = double.NegativeInfinity;
            int lastMask = -1;
            int index = 0;

            foreach (string entry in payload.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = entry.Split('|');
                if (parts.Length < 4) continue;
                if (!long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long delta))
                    continue;

                // osu! RNG seed sentinel frame
                if (delta == -12345) continue;

                currentTime += delta;
                if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double x))
                    continue;
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double y);

                // Ignore osu!stable's initial dummy frames (256, -500) before gameplay begins
                if (index < 2 && Math.Abs(x - 256.0) < 0.01 && Math.Abs(y - (-500.0)) < 0.01)
                {
                    index++;
                    continue;
                }
                index++;

                if (currentTime < lastAcceptedTime)
                    continue;

                int bitmask = Math.Max(0, (int)Math.Round(x)) & ((1 << 18) - 1);
                if (bitmask == lastMask && destination.Count > 0)
                    continue;

                lastAcceptedTime = currentTime;
                lastMask = bitmask;
                destination.Add(new ManiaReplayFrame(currentTime, bitmask));
            }
        }

        private static string ReadOsuString(BinaryReader reader)
        {
            byte marker = reader.ReadByte();
            if (marker == 0x00) return string.Empty;
            if (marker != 0x0B)
                throw new InvalidDataException($"Marcador de string .osr inválido: 0x{marker:X2}");

            int length = reader.Read7BitEncodedInt();
            if (length < 0 || length > 65536)
                throw new InvalidDataException($"Longitud de string .osr inválida: {length}");
            byte[] bytes = reader.ReadBytes(length);
            return Encoding.UTF8.GetString(bytes);
        }

        private static (string Mods, double Rate, bool IsScoreV2, bool IsAuto) DecodeLegacyMods(int flags)
        {
            var list = new List<string>();
            if ((flags & (1 << 0)) != 0) list.Add("NF");
            if ((flags & (1 << 1)) != 0) list.Add("EZ");
            if ((flags & (1 << 3)) != 0) list.Add("HD");
            if ((flags & (1 << 4)) != 0) list.Add("HR");
            if ((flags & (1 << 5)) != 0) list.Add("SD");
            if ((flags & (1 << 9)) != 0) list.Add("NC");
            else if ((flags & (1 << 6)) != 0) list.Add("DT");
            if ((flags & (1 << 8)) != 0) list.Add("HT");
            if ((flags & (1 << 10)) != 0) list.Add("FL");
            if ((flags & (1 << 11)) != 0) list.Add("AT");
            if ((flags & (1 << 14)) != 0) list.Add("PF");
            if ((flags & (1 << 20)) != 0) list.Add("FI");
            if ((flags & (1 << 21)) != 0) list.Add("RD");
            if ((flags & (1 << 25)) != 0) list.Add("CO");
            if ((flags & (1 << 29)) != 0) list.Add("V2");
            if ((flags & (1 << 30)) != 0) list.Add("MR");

            double rate = ((flags & (1 << 6)) != 0 || (flags & (1 << 9)) != 0) ? 1.5
                : (flags & (1 << 8)) != 0 ? 0.75 : 1.0;
            bool isScoreV2 = (flags & (1 << 29)) != 0;
            bool isAuto = (flags & (1 << 11)) != 0;
            return (list.Count > 0 ? string.Join(",", list) : "None", rate, isScoreV2, isAuto);
        }

        private static string ComputeGrade(double acc, int misses)
        {
            if (acc >= 100.0) return "SS";
            if (acc >= 95.0) return "S";
            if (acc >= 90.0) return "A";
            if (acc >= 80.0) return "B";
            if (acc >= 70.0) return "C";
            return misses == 0 && acc >= 95.0 ? "S" : "D";
        }
    }
}
