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
// This is a hint for files found on disk, not a replacement for chart validation.
internal static class StableBeatmapDatabase
{
    internal static Dictionary<string, CachedBeatmapEntry> Read(string database, string songs, CancellationToken cancellation)
    {
        var entries = new Dictionary<string, CachedBeatmapEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var stream = new FileStream(database, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, bufferSize: 128 * 1024, FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream, Encoding.UTF8);
            int version = reader.ReadInt32();
            // The entry-size prefix disappeared in November 2019. Refuse layouts
            // newer than the latest verified format rather than trusting shifted fields.
            if (version is < 20191107 or > 20261118)
                return entries;
            int starPairSize = version >= 20250108 ? 10 : 14;
            Skip(reader, 13); // Folder count and account state.
            SkipString(reader); // Player name is not needed.
            int count = ReadCount(reader, 1_000_000);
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
                reader.ReadByte(); // Ranked status.
                entry.ObjectCount = reader.ReadUInt16() + reader.ReadUInt16() + reader.ReadUInt16();
                entry.LastWriteTimeUtcTicks = reader.ReadInt64();
                reader.ReadSingle(); // AR.
                float keys = reader.ReadSingle();
                entry.HPDrainRate = reader.ReadSingle();
                entry.OverallDifficulty = reader.ReadSingle();
                reader.ReadDouble(); // Slider velocity.
                for (int mode = 0; mode < 4; mode++)
                    Skip(reader, ReadCount(reader, 100_000) * starPairSize); // Do not use stable's stars.

                reader.ReadInt32(); // Drain time.
                entry.Length = Math.Max(0, reader.ReadInt32());
                entry.PreviewTime = reader.ReadInt32();
                int pointCount = ReadCount(reader, 1_000_000);
                // Mode is stored after the timing array. Remember the range and
                // read tempos only for Mania, without losing our entry boundary.
                long pointsStart = stream.Position;
                Skip(reader, pointCount * 17);
                entry.BeatmapID = reader.ReadInt32();
                entry.BeatmapSetID = reader.ReadInt32();
                Skip(reader, 14); // Thread ID, grades, local offset, stack leniency.
                entry.Mode = reader.ReadByte();
                if (entry.Mode is < 0 or > 3)
                    throw new InvalidDataException("Invalid osu!.db beatmap mode.");
                SkipString(reader); // Source.
                entry.Tags = ReadString(reader);
                Skip(reader, 2); // Online offset.
                SkipString(reader); // Title font.
                Skip(reader, 10); // Play state and package flag.
                string folder = ReadString(reader);
                Skip(reader, 18); // Last check, overrides and scroll speed.

                if (!IsFileName(folder) || folder.StartsWith(".import-", StringComparison.OrdinalIgnoreCase) ||
                    !IsFileName(filename) || !filename.EndsWith(".osu", StringComparison.OrdinalIgnoreCase) ||
                    hash.Length != 32 || !hash.AsSpan().ContainsOnlyHex())
                    continue;

                entry.Directory = Path.Combine(songs, folder);
                entry.FilePath = Path.Combine(entry.Directory, filename);
                if (entry.Mode == 3)
                {
                    // Raw chart parsing replaces this summary when calculating stars.
                    entry.Hash = hash;
                    entry.AudioFilename = IsFileName(audio) ? audio : string.Empty;
                    entry.KeyCount = float.IsFinite(keys) && keys is >= 1 and <= 18 ? (int)Math.Round(keys) : 0;
                    long end = stream.Position;
                    stream.Position = pointsStart;
                    var tempos = new List<TimingPoint>();
                    for (int point = 0; point < pointCount; point++)
                    {
                        double beatLength = reader.ReadDouble();
                        double offset = reader.ReadDouble();
                        bool uninherited = reader.ReadBoolean();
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
            reader.ReadInt32(); // Permissions.
            if (stream.Position != stream.Length)
                throw new InvalidDataException("Unexpected osu!.db data after last entry.");
            return entries;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            if (ex is not FileNotFoundException and not DirectoryNotFoundException)
                Console.WriteLine($"[BeatmapScanner] osu!.db unavailable ({ex.GetType().Name}); using files.");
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

    private static string ReadString(BinaryReader reader)
    {
        int bytes = ReadStringSize(reader);
        if (bytes is < 0 or > 65_536)
            throw new InvalidDataException("Invalid osu!.db string size.");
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
