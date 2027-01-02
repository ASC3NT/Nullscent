#nullable enable

using Nullscent.Rulesets.Mania.Difficulty;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Nullscent.UI
{
    internal sealed class PersistentBeatmapCache
    {
        public const int CurrentVersion = 1;
        public const int LegacyV1RatingAlgorithmVersion = 20241007;
        public const int CurrentRatingAlgorithmVersion = 20241007;

        public int Version { get; set; } = CurrentVersion;
        // Kept separate from the file format version so metadata from v1 caches
        // remains useful when only the star calculation changes.
        public int RatingAlgorithmVersion { get; set; } = LegacyV1RatingAlgorithmVersion;
        public string LocalRoot { get; set; } = string.Empty;
        public string? ExternalRoot { get; set; }
        public List<CachedBeatmapEntry> Entries { get; set; } = new();
    }

    internal sealed class CachedBeatmapEntry
    {
        public string FilePath { get; set; } = string.Empty;
        public long FileLength { get; set; }
        public long LastWriteTimeUtcTicks { get; set; }
        public int Mode { get; set; }
        public string Hash { get; set; } = string.Empty;
        public int BeatmapSetID { get; set; }
        public string Directory { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string TitleUnicode { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string ArtistUnicode { get; set; } = string.Empty;
        public string Creator { get; set; } = string.Empty;
        public string DifficultyName { get; set; } = string.Empty;
        public int KeyCount { get; set; }
        public float OverallDifficulty { get; set; }
        public float HPDrainRate { get; set; }
        public double BPM { get; set; }
        public int Length { get; set; }
        public int ObjectCount { get; set; }
        public int? TapNoteCount { get; set; }
        public int? LongNoteCount { get; set; }
        public int BeatmapID { get; set; }
        public string AudioFilename { get; set; } = string.Empty;
        public string? BackgroundFilename { get; set; }
        public string? Tags { get; set; }
        public int PreviewTime { get; set; } = -1;
        public double? StarNormal { get; set; }
        public double? StarHalfTime { get; set; }
        public double? StarDoubleTime { get; set; }
        public bool RatingChecked { get; set; }

        public ManiaStarRatings? ToStarRatings() =>
            StarNormal.HasValue && StarHalfTime.HasValue && StarDoubleTime.HasValue
                ? new ManiaStarRatings(StarNormal.Value, StarHalfTime.Value, StarDoubleTime.Value)
                : null;

        public static CachedBeatmapEntry FromBeatmap(string filePath, long fileLength, DateTime writeTimeUtc,
            Beatmap.Beatmap map, ManiaStarRatings? stars, bool ratingChecked = true)
        {
            var entry = new CachedBeatmapEntry
            {
                FilePath = filePath,
                FileLength = fileLength,
                LastWriteTimeUtcTicks = writeTimeUtc.Ticks,
                Mode = map.Metadata.Mode
            };

            if (map.Metadata.Mode != 3)
                return entry;

            entry.Hash = map.Hash;
            entry.BeatmapSetID = map.Metadata.BeatmapSetID;
            entry.Directory = map.Directory;
            entry.Title = map.Metadata.Title;
            entry.TitleUnicode = map.Metadata.TitleUnicode;
            entry.Artist = map.Metadata.Artist;
            entry.ArtistUnicode = map.Metadata.ArtistUnicode;
            entry.Creator = map.Metadata.Creator;
            entry.DifficultyName = map.Metadata.Version;
            entry.KeyCount = map.KeyCount;
            entry.OverallDifficulty = map.OverallDifficulty;
            entry.HPDrainRate = map.HPDrainRate;
            entry.BPM = map.MostCommonBPM;
            entry.Length = map.TotalLength;
            entry.ObjectCount = map.QuickObjectCount ?? map.HitObjects.Count;
            if (map.QuickTapCount.HasValue && map.QuickLongNoteCount.HasValue)
            {
                entry.TapNoteCount = map.QuickTapCount.Value;
                entry.LongNoteCount = map.QuickLongNoteCount.Value;
            }
            else if (map.HitObjects.Count > 0)
            {
                int lnCount = 0;
                for (int i = 0; i < map.HitObjects.Count; i++)
                    if (map.HitObjects[i].IsLongNote) lnCount++;
                entry.LongNoteCount = lnCount;
                entry.TapNoteCount = map.HitObjects.Count - lnCount;
            }
            entry.BeatmapID = map.Metadata.BeatmapID;
            entry.AudioFilename = map.Metadata.AudioFilename;
            entry.BackgroundFilename = map.Metadata.BackgroundFilename;
            entry.Tags = map.Metadata.Tags;
            entry.PreviewTime = map.Metadata.PreviewTime;
            entry.RatingChecked = ratingChecked;
            if (stars is { } rating)
            {
                entry.StarNormal = rating.Normal;
                entry.StarHalfTime = rating.HalfTime;
                entry.StarDoubleTime = rating.DoubleTime;
            }
            return entry;
        }
    }

    internal static class BeatmapLibraryCache
    {
        private static readonly JsonSerializerOptions CompactJson = new() { WriteIndented = false };

        public static string DefaultPath => Nullscent.Core.NullscentPaths.Current.DefaultBeatmapCachePath;

        // Opening a fresh installation before linking stable must not overwrite its cache.
        public static string ForLibrary(string? external)
        {
            if (string.IsNullOrWhiteSpace(external)) return DefaultPath;
            string root = NormalizeRoot(external).ToUpperInvariant();
            byte[] key = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root));
            return Path.Combine(Path.GetDirectoryName(DefaultPath)!, $"beatmap-cache-{Convert.ToHexString(key, 0, 12)}.json");
        }

        public static PersistentBeatmapCache? TryLoad(string path, string? external = null)
        {
            try
            {
                // Detectar caché binaria v2 por cabecera mágica NSLC en el mismo archivo
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path) &&
                    Nullscent.Core.Library.LibraryCacheV2.IsBinaryV2File(path))
                {
                    var v2 = Nullscent.Core.Library.LibraryCacheV2.TryReadBinary(path, out _);
                    if (v2 != null)
                        return v2;
                }

                // v1 builds stored the cache beside the executable. Read that location
                // as a one-way migration source when the stable user-data cache is empty.
                bool fromLegacy = false;
                string destination = path;
                if (!File.Exists(path) && string.Equals(path, ForLibrary(external), StringComparison.OrdinalIgnoreCase))
                {
                    string legacyPath = Path.Combine(AppContext.BaseDirectory, "beatmap-cache.json");
                    if (!File.Exists(legacyPath))
                        legacyPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            "Nullscent", "beatmap-cache.json");
                    if (File.Exists(legacyPath))
                    {
                        path = legacyPath;
                        fromLegacy = true;
                    }
                }
                if (!File.Exists(path)) return null;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var cache = JsonSerializer.Deserialize<PersistentBeatmapCache>(stream);
                if (cache == null || cache.Version != PersistentBeatmapCache.CurrentVersion || cache.Entries == null)
                    return null;
                if (fromLegacy)
                {
                    if (!string.Equals(cache.ExternalRoot, external, StringComparison.OrdinalIgnoreCase))
                        return null;
                    TrySave(destination, cache);
                }
                return cache;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BeatmapLibraryCache] Failed to load cache: {ex.Message}");
                return null;
            }
        }

        public static bool TrySave(string path, PersistentBeatmapCache cache)
        {
            string? temporary = null;
            try
            {
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                temporary = path + $".{Guid.NewGuid():N}.tmp";
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, cache, CompactJson);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, path, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BeatmapLibraryCache] Failed to save cache: {ex.Message}");
                try { if (temporary != null && File.Exists(temporary)) File.Delete(temporary); } catch { }
                return false;
            }
        }

        public static string NormalizeRoot(string root) =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

        public static bool MatchesRoots(PersistentBeatmapCache cache, string local, string? external)
        {
            string normalizedLocal = NormalizeRoot(local);
            string? normalizedExternal = string.IsNullOrWhiteSpace(external) ? null : NormalizeRoot(external);
            return string.Equals(cache.LocalRoot, normalizedLocal, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(cache.ExternalRoot, normalizedExternal, StringComparison.OrdinalIgnoreCase);
        }
    }
}
