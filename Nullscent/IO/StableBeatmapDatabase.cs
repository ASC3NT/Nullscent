#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Nullscent.Beatmap;
using Nullscent.UI;

namespace Nullscent.IO;

// Binary layout: https://github.com/ppy/osu/wiki/Legacy-database-file-structure#osudb
// Verified versions: 20191107..20261217 (both Int-Double pre-20250108 and Int-Float >=20250108 star pairs).
// Strictly read-only: never modifies, migrates or exclusively locks osu!.db.
internal static class StableBeatmapDatabase
{
    private const int MinSupportedVersion = 20191107; // Entry byte-size prefix was removed in Nov 2019.
    private const int MaxBeatmaps = 1_000_000;
    private const int MaxStarPairsPerMode = 100_000;
    private const int MaxTimingPoints = 1_000_000;
    private const int MaxStringBytes = 65_536;

    internal static Dictionary<string, CachedBeatmapEntry> Read(string database, string songs, CancellationToken cancellation)
    {
        var entries = new Dictionary<string, CachedBeatmapEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var startInfo = new FileInfo(database);
            if (!startInfo.Exists)
                return entries;
            long startLength = startInfo.Length;
            DateTime startWriteUtc = startInfo.LastWriteTimeUtc;

            using var stream = new FileStream(database, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, bufferSize: 128 * 1024, FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream, Encoding.UTF8);
            if (stream.Length < 22)
                throw new InvalidDataException("osu!.db file is too small.");

            int version = reader.ReadInt32();
            if (version < MinSupportedVersion)
            {
                Console.WriteLine($"[StableBeatmapDatabase] Unsupported legacy osu!.db version {version} (< {MinSupportedVersion}, entry-size prefix layout); using files.");
                return entries;
            }

            int folderCount = ReadCount(reader, MaxBeatmaps);
            _ = ReadStrictBool(reader, "AccountUnlocked");
            Skip(reader, 8); // Account unlock DateTime ticks.
            SkipString(reader); // Player name is not needed.
            int count = ReadCount(reader, MaxBeatmaps);
            int maniaCount = 0;

            for (int i = 0; i < count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var entry = new CachedBeatmapEntry
                {
                    Artist = ReadString(reader),
                    ArtistUnicode = ReadString(reader),
                    Title = ReadString(reader),
                    TitleUnicode = ReadString(reader),
                    Creator = ReadString(reader),
                    DifficultyName = ReadString(reader)
                };
                string audio = ReadString(reader);
                string hash = ReadString(reader);
                string filename = ReadString(reader);
                byte rankedStatus = reader.ReadByte();
                if (rankedStatus > 7)
                    throw new InvalidDataException($"Invalid osu!.db ranked status {rankedStatus}.");

                ushort circles = reader.ReadUInt16();
                ushort sliders = reader.ReadUInt16();
                ushort spinners = reader.ReadUInt16();
                entry.ObjectCount = circles + sliders + spinners;
                entry.LastWriteTimeUtcTicks = reader.ReadInt64();
                float ar = reader.ReadSingle();
                float keys = reader.ReadSingle();
                float hp = reader.ReadSingle();
                float od = reader.ReadSingle();
                double sliderVelocity = reader.ReadDouble();
                if (!float.IsFinite(ar) || !float.IsFinite(keys) || !float.IsFinite(hp) ||
                    !float.IsFinite(od) || !double.IsFinite(sliderVelocity))
                    throw new InvalidDataException("Non-finite difficulty attributes in osu!.db.");
                entry.HPDrainRate = hp;
                entry.OverallDifficulty = od;

                // Structural validation of Int-Float (0x08/0x0C) and Int-Double (0x08/0x0D) star-rating pairs
                // instead of blind byte-skipping: detects future layout shifts immediately.
                for (int mode = 0; mode < 4; mode++)
                {
                    int pairCount = ReadCount(reader, MaxStarPairsPerMode);
                    for (int p = 0; p < pairCount; p++)
                    {
                        byte keyTag = reader.ReadByte();
                        if (keyTag != 0x08)
                            throw new InvalidDataException($"Unexpected star-pair key tag 0x{keyTag:X2}.");
                        Skip(reader, 4); // Int32 mods bitmask.
                        byte valTag = reader.ReadByte();
                        if (valTag == 0x0C)
                            Skip(reader, 4); // Single (osu!.db >= 20250108).
                        else if (valTag == 0x0D)
                            Skip(reader, 8); // Double (osu!.db 20140609..20250107).
                        else
                            throw new InvalidDataException($"Unexpected star-pair value tag 0x{valTag:X2}.");
                    }
                }

                _ = reader.ReadInt32(); // Drain time (seconds).
                entry.Length = Math.Max(0, reader.ReadInt32());
                entry.PreviewTime = reader.ReadInt32();
                int pointCount = ReadCount(reader, MaxTimingPoints);
                if (pointCount * 17L > stream.Length - stream.Position)
                    throw new EndOfStreamException("Timing points exceed remaining osu!.db stream.");

                long pointsStart = stream.Position;
                Skip(reader, pointCount * 17);
                entry.BeatmapID = reader.ReadInt32();
                entry.BeatmapSetID = reader.ReadInt32();
                Skip(reader, 14); // Thread ID, grades (4 bytes), local offset (2), stack leniency (4).
                entry.Mode = reader.ReadByte();
                if (entry.Mode is < 0 or > 3)
                    throw new InvalidDataException($"Invalid osu!.db beatmap mode {entry.Mode}.");
                SkipString(reader); // Source.
                entry.Tags = ReadString(reader);
                Skip(reader, 2); // Online offset.
                SkipString(reader); // Title font.
                _ = ReadStrictBool(reader, "IsUnplayed");
                Skip(reader, 8); // Last played DateTime ticks.
                _ = ReadStrictBool(reader, "IsOsz2");
                string folder = ReadString(reader);
                Skip(reader, 8); // Last online check DateTime ticks.
                _ = ReadStrictBool(reader, "IgnoreHitSounds");
                _ = ReadStrictBool(reader, "IgnoreSkin");
                _ = ReadStrictBool(reader, "DisableStoryboard");
                _ = ReadStrictBool(reader, "DisableVideo");
                _ = ReadStrictBool(reader, "VisualOverride");
                Skip(reader, 4); // Legacy last modified int.
                _ = reader.ReadByte(); // Mania scroll speed.

                if (!IsFileName(folder) || folder.StartsWith(".import-", StringComparison.OrdinalIgnoreCase) ||
                    !IsFileName(filename) || !filename.EndsWith(".osu", StringComparison.OrdinalIgnoreCase) ||
                    hash.Length != 32 || !hash.AsSpan().ContainsOnlyHex())
                    continue;

                entry.Directory = Path.Combine(songs, folder);
                entry.FilePath = Path.Combine(entry.Directory, filename);
                if (entry.Mode == 3)
                {
                    maniaCount++;
                    // En osu!.db para Mode=3 (mania): circles = Tap Notes, sliders = Long Notes (cada LN = 1 objeto).
                    entry.TapNoteCount = circles;
                    entry.LongNoteCount = sliders;
                    // Raw chart parsing replaces this summary when calculating stars.
                    entry.Hash = hash;
                    entry.AudioFilename = IsFileName(audio) ? audio : string.Empty;
                    entry.KeyCount = keys is >= 1 and <= 18 ? (int)Math.Round(keys) : 0;
                    long end = stream.Position;
                    stream.Position = pointsStart;
                    var tempos = new List<TimingPoint>();
                    for (int point = 0; point < pointCount; point++)
                    {
                        double beatLength = reader.ReadDouble();
                        double offset = reader.ReadDouble();
                        bool uninherited = ReadStrictBool(reader, "TimingPoint.Uninherited");
                        if (uninherited && double.IsFinite(beatLength) && beatLength > 0 && double.IsFinite(offset))
                            tempos.Add(new TimingPoint { BeatLength = beatLength, Offset = offset, Uninherited = true });
                    }
                    stream.Position = end;
                    entry.BPM = 60000 / new ManiaScrollTimeline(tempos, entry.Length).MainBeatLength;
                }
                // An ambiguous path in the DB should be parsed from the real file.
                if (entries.TryGetValue(entry.FilePath, out var previous))
                    previous.LastWriteTimeUtcTicks = 0;
                else
                    entries.Add(entry.FilePath, entry);
            }
            reader.ReadInt32(); // User permissions.
            if (stream.Position != stream.Length)
                throw new InvalidDataException("Unexpected osu!.db data after last entry.");

            // Detección de modificación concurrente por osu!stable durante la lectura (solo lectura)
            var endInfo = new FileInfo(database);
            if (!endInfo.Exists || endInfo.Length != startLength || endInfo.LastWriteTimeUtc != startWriteUtc)
                throw new InvalidDataException("osu!.db was modified concurrently during read.");

            Console.WriteLine($"[StableBeatmapDatabase] Loaded {entries.Count} entries ({maniaCount} mania, {folderCount} folders) from osu!.db v{version} in {sw.ElapsedMilliseconds}ms.");
            return entries;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            if (ex is not FileNotFoundException and not DirectoryNotFoundException)
                Console.WriteLine($"[BeatmapScanner] osu!.db unavailable ({ex.GetType().Name}: {ex.Message}); using files.");
            entries.Clear();
            return entries;
        }
    }

    private static bool IsFileName(string name) =>
        name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        name[^1] is not '.' and not ' ';

    private static bool ContainsOnlyHex(this ReadOnlySpan<char> text)
    {
        foreach (char character in text)
            if (!char.IsAsciiHexDigit(character))
                return false;
        return true;
    }

    private static int ReadCount(BinaryReader reader, int limit)
    {
        int count = reader.ReadInt32();
        return count >= 0 && count <= limit ? count : throw new InvalidDataException("Invalid osu!.db count.");
    }

    private static int ReadStringSize(BinaryReader reader) => reader.ReadByte() switch
    {
        0 => 0,
        0x0B => reader.Read7BitEncodedInt(),
        _ => throw new InvalidDataException("Invalid osu!.db string marker.")
    };

    private static bool ReadStrictBool(BinaryReader reader, string field)
    {
        byte b = reader.ReadByte();
        if (b is not (0 or 1))
            throw new InvalidDataException($"Invalid osu!.db boolean 0x{b:X2} for {field}.");
        return b == 1;
    }

    private static string ReadString(BinaryReader reader)
    {
        int bytes = ReadStringSize(reader);
        Stream stream = reader.BaseStream;
        if (bytes < 0 || bytes > MaxStringBytes || bytes > stream.Length - stream.Position)
            throw new InvalidDataException("Invalid osu!.db string size.");
        if (bytes == 0) return string.Empty;
        byte[] value = reader.ReadBytes(bytes);
        return value.Length == bytes ? Encoding.UTF8.GetString(value) : throw new EndOfStreamException();
    }

    private static void SkipString(BinaryReader reader) => Skip(reader, ReadStringSize(reader));

    private static void Skip(BinaryReader reader, int bytes)
    {
        Stream stream = reader.BaseStream;
        if (bytes < 0 || bytes > stream.Length - stream.Position)
            throw new EndOfStreamException();
        stream.Seek(bytes, SeekOrigin.Current);
    }
}
