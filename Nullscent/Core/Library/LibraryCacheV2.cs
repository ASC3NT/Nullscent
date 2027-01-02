#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Nullscent.UI;

namespace Nullscent.Core.Library
{
    /// <summary>
    /// Caché binaria persistente, versionada e incremental (v2) para bibliotecas de beatmaps.
    /// Reemplaza el cuello de botella de serialización JSON en bibliotecas de 10k-100k dificultades,
    /// manteniendo migración automática no destructiva desde v1 JSON (BeatmapLibraryCache).
    /// </summary>
    internal static class LibraryCacheV2
    {
        private const uint Magic = 0x434C534E; // "NSLC"
        public const int FormatVersion = 2;

        public static string GetBinaryPath(string cachePath) => cachePath;

        public static PersistentBeatmapCache? TryLoad(string cachePath, string? external, out long bytesRead, out bool loadedFromV2)
        {
            bytesRead = 0;
            loadedFromV2 = false;
            if (!string.IsNullOrWhiteSpace(cachePath) && File.Exists(cachePath) && IsBinaryV2File(cachePath))
            {
                var v2 = TryReadBinary(cachePath, out bytesRead);
                if (v2 != null)
                {
                    loadedFromV2 = true;
                    return v2;
                }
            }

            // Migración no destructiva desde v1 JSON existente
            var v1 = BeatmapLibraryCache.TryLoad(cachePath, external);
            if (v1 != null && File.Exists(cachePath))
            {
                try { bytesRead = new FileInfo(cachePath).Length; } catch { }
            }
            return v1;
        }

        public static bool IsBinaryV2File(string path)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (fs.Length < 8) return false;
                Span<byte> hdr = stackalloc byte[4];
                if (fs.Read(hdr) != 4) return false;
                uint m = BitConverter.ToUInt32(hdr);
                return m == Magic;
            }
            catch { return false; }
        }

        public static bool TrySave(string cachePath, PersistentBeatmapCache cache)
        {
            if (string.IsNullOrWhiteSpace(cachePath))
                return false;
            return TryWriteBinary(cachePath, cache);
        }

        public static PersistentBeatmapCache? TryReadBinary(string path, out long bytesRead)
        {
            bytesRead = 0;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete, bufferSize: 128 * 1024, FileOptions.SequentialScan);
                bytesRead = stream.Length;
                using var reader = new BinaryReader(stream, Encoding.UTF8);

                if (bytesRead < 16)
                    return null;

                uint magic = reader.ReadUInt32();
                int version = reader.ReadInt32();
                if (magic != Magic || version != FormatVersion)
                    return null;

                int ratingVersion = reader.ReadInt32();
                string localRoot = reader.ReadString();
                bool hasExternal = reader.ReadBoolean();
                string? externalRoot = hasExternal ? reader.ReadString() : null;
                int count = reader.ReadInt32();
                if (count < 0 || count > 2_000_000)
                    return null;

                var entries = new List<CachedBeatmapEntry>(count);
                for (int i = 0; i < count; i++)
                {
                    var e = new CachedBeatmapEntry
                    {
                        FilePath = reader.ReadString(),
                        FileLength = reader.ReadInt64(),
                        LastWriteTimeUtcTicks = reader.ReadInt64(),
                        Mode = reader.ReadByte()
                    };

                    if (e.Mode == 3)
                    {
                        e.Hash = reader.ReadString();
                        e.BeatmapSetID = reader.ReadInt32();
                        e.Directory = reader.ReadString();
                        e.Title = reader.ReadString();
                        e.TitleUnicode = reader.ReadString();
                        e.Artist = reader.ReadString();
                        e.ArtistUnicode = reader.ReadString();
                        e.Creator = reader.ReadString();
                        e.DifficultyName = reader.ReadString();
                        e.KeyCount = reader.ReadByte();
                        e.OverallDifficulty = reader.ReadSingle();
                        e.HPDrainRate = reader.ReadSingle();
                        e.BPM = reader.ReadDouble();
                        e.Length = reader.ReadInt32();
                        e.ObjectCount = reader.ReadInt32();
                        e.BeatmapID = reader.ReadInt32();
                        e.AudioFilename = reader.ReadString();
                        byte flags = reader.ReadByte();
                        e.BackgroundFilename = (flags & 1) != 0 ? reader.ReadString() : null;
                        e.Tags = (flags & 2) != 0 ? reader.ReadString() : null;
                        e.PreviewTime = reader.ReadInt32();
                        e.RatingChecked = (flags & 4) != 0;
                        if ((flags & 8) != 0)
                        {
                            e.StarNormal = reader.ReadDouble();
                            e.StarHalfTime = reader.ReadDouble();
                            e.StarDoubleTime = reader.ReadDouble();
                        }
                        if ((flags & 16) != 0)
                        {
                            e.TapNoteCount = reader.ReadInt32();
                            e.LongNoteCount = reader.ReadInt32();
                        }
                    }

                    entries.Add(e);
                }

                return new PersistentBeatmapCache
                {
                    Version = PersistentBeatmapCache.CurrentVersion,
                    RatingAlgorithmVersion = ratingVersion,
                    LocalRoot = localRoot,
                    ExternalRoot = externalRoot,
                    Entries = entries
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LibraryCacheV2] Corrupt or unreadable binary cache ({ex.GetType().Name}); falling back.");
                return null;
            }
        }

        public static bool TryWriteBinary(string path, PersistentBeatmapCache cache)
        {
            string? temporary = null;
            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                temporary = path + $".{Guid.NewGuid():N}.tmp";
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 128 * 1024))
                using (var writer = new BinaryWriter(stream, Encoding.UTF8))
                {
                    writer.Write(Magic);
                    writer.Write(FormatVersion);
                    writer.Write(cache.RatingAlgorithmVersion);
                    writer.Write(cache.LocalRoot ?? string.Empty);
                    bool hasExternal = !string.IsNullOrWhiteSpace(cache.ExternalRoot);
                    writer.Write(hasExternal);
                    if (hasExternal) writer.Write(cache.ExternalRoot!);

                    var entries = cache.Entries ?? new List<CachedBeatmapEntry>();
                    writer.Write(entries.Count);
                    for (int i = 0; i < entries.Count; i++)
                    {
                        var e = entries[i];
                        writer.Write(e.FilePath ?? string.Empty);
                        writer.Write(e.FileLength);
                        writer.Write(e.LastWriteTimeUtcTicks);
                        writer.Write((byte)Math.Clamp(e.Mode, 0, 255));

                        if (e.Mode == 3)
                        {
                            writer.Write(e.Hash ?? string.Empty);
                            writer.Write(e.BeatmapSetID);
                            writer.Write(e.Directory ?? string.Empty);
                            writer.Write(e.Title ?? string.Empty);
                            writer.Write(e.TitleUnicode ?? string.Empty);
                            writer.Write(e.Artist ?? string.Empty);
                            writer.Write(e.ArtistUnicode ?? string.Empty);
                            writer.Write(e.Creator ?? string.Empty);
                            writer.Write(e.DifficultyName ?? string.Empty);
                            writer.Write((byte)Math.Clamp(e.KeyCount, 0, 255));
                            writer.Write(e.OverallDifficulty);
                            writer.Write(e.HPDrainRate);
                            writer.Write(e.BPM);
                            writer.Write(e.Length);
                            writer.Write(e.ObjectCount);
                            writer.Write(e.BeatmapID);
                            writer.Write(e.AudioFilename ?? string.Empty);

                            bool hasBg = e.BackgroundFilename != null;
                            bool hasTags = e.Tags != null;
                            bool hasStars = e.StarNormal.HasValue && e.StarHalfTime.HasValue && e.StarDoubleTime.HasValue;
                            bool hasComposition = e.TapNoteCount.HasValue && e.LongNoteCount.HasValue;
                            byte flags = (byte)((hasBg ? 1 : 0) | (hasTags ? 2 : 0) | (e.RatingChecked ? 4 : 0) | (hasStars ? 8 : 0) | (hasComposition ? 16 : 0));
                            writer.Write(flags);
                            if (hasBg) writer.Write(e.BackgroundFilename!);
                            if (hasTags) writer.Write(e.Tags!);
                            writer.Write(e.PreviewTime);
                            if (hasStars)
                            {
                                writer.Write(e.StarNormal!.Value);
                                writer.Write(e.StarHalfTime!.Value);
                                writer.Write(e.StarDoubleTime!.Value);
                            }
                            if (hasComposition)
                            {
                                writer.Write(e.TapNoteCount!.Value);
                                writer.Write(e.LongNoteCount!.Value);
                            }
                        }
                    }

                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temporary, path, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LibraryCacheV2] Failed to save binary cache: {ex.Message}");
                try { if (temporary != null && File.Exists(temporary)) File.Delete(temporary); } catch { }
                return false;
            }
        }
    }
}
