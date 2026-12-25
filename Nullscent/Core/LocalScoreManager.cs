#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Nullscent.Core
{
    public class LocalScore
    {
        public string PlayerName { get; set; } = "Guest";
        public int Score { get; set; }
        public int MaxCombo { get; set; }
        public double Accuracy { get; set; }
        public string Grade { get; set; } = "D";
        public string Mods { get; set; } = "None";
        public DateTime Date { get; set; } = DateTime.Now;
        public bool IsScoreV1 { get; set; }
        public double Rate { get; set; } = 1.0;
        public int PerfectCount { get; set; }
        public int GreatCount { get; set; }
        public int GoodCount { get; set; }
        public int OkCount { get; set; }
        public int MehCount { get; set; }
        public int MissCount { get; set; }
        public double? UnstableRate { get; set; }
        public double? MeanOffsetMs { get; set; }
        public string? ReplayFile { get; set; }

        internal bool IsAuto => (Mods ?? string.Empty).Split(',', StringSplitOptions.TrimEntries)
            .Any(mod => mod.Equals("AT", StringComparison.OrdinalIgnoreCase));
    }

    public static class LocalScoreManager
    {
        private static readonly Store Scores = new(GetScoresPath());

        private static string GetScoresPath()
        {
            string localPath = Path.Combine(AppContext.BaseDirectory, "scores.json");

            try
            {
                string probePath = Path.Combine(AppContext.BaseDirectory, $".scores-{Guid.NewGuid():N}.tmp");
                using (new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1,
                    FileOptions.DeleteOnClose)) { }
                return localPath;
            }
            catch (UnauthorizedAccessException)
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Nullscent", "scores.json");
            }
            catch (IOException)
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Nullscent", "scores.json");
            }
        }

        public static bool AddScore(string beatmapPath, LocalScore score, string hash = "") =>
            Scores.AddScore(beatmapPath, score, hash);

        public static List<LocalScore> GetScores(string beatmapPath, string hash = "", bool scoreV1 = false) =>
            Scores.GetScores(beatmapPath, hash, scoreV1);

        internal sealed class Store(string path)
        {
            private readonly object _gate = new();
            private Dictionary<string, List<LocalScore>>? _cachedScores;
            private long _cachedLength = -1;
            private long _cachedWriteTicks = -1;

            private Dictionary<string, List<LocalScore>> Read(bool allowCache = false)
            {
                if (!File.Exists(path))
                {
                    _cachedScores = new();
                    _cachedLength = 0;
                    _cachedWriteTicks = 0;
                    return _cachedScores;
                }

                var info = new FileInfo(path);
                if (allowCache && _cachedScores != null &&
                    info.Length == _cachedLength && info.LastWriteTimeUtc.Ticks == _cachedWriteTicks)
                {
                    return _cachedScores;
                }

                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var scores = JsonSerializer.Deserialize<Dictionary<string, List<LocalScore>>>(stream)
                    ?? throw new JsonException("Empty score database.");
                if (scores.Values.Any(list => list == null || list.Any(score => score == null)))
                    throw new JsonException("Invalid score entry.");

                _cachedScores = scores;
                _cachedLength = info.Length;
                _cachedWriteTicks = info.LastWriteTimeUtc.Ticks;
                return scores;
            }

            private void Write(Dictionary<string, List<LocalScore>> scores)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temporary = path + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        JsonSerializer.Serialize(stream, scores, new JsonSerializerOptions { WriteIndented = true });
                        stream.Flush(flushToDisk: true);
                    }
                    File.Move(temporary, path, overwrite: true);
                    var info = new FileInfo(path);
                    _cachedScores = scores;
                    _cachedLength = info.Length;
                    _cachedWriteTicks = info.LastWriteTimeUtc.Ticks;
                }
                finally
                {
                    File.Delete(temporary);
                }
            }

            public bool AddScore(string beatmapPath, LocalScore score, string hash = "")
            {
                if (score.IsAuto || string.IsNullOrWhiteSpace(beatmapPath)) return false;

                lock (_gate)
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        // Serialize read/modify/replace across two running clients, not only threads.
                        using var writerLock = new FileStream(path + ".lock", FileMode.OpenOrCreate,
                            FileAccess.Write, FileShare.None);
                        var scores = Read(allowCache: false);
                        string key = KeyFor(beatmapPath, hash);
                        if (!scores.TryGetValue(key, out var existing))
                            existing = new List<LocalScore>();
                        scores[key] = existing.Where(entry => !entry.IsAuto && entry.IsScoreV1 == score.IsScoreV1).Append(score)
                            .OrderByDescending(entry => entry.Score).ThenByDescending(entry => entry.Accuracy).Take(50)
                            .Concat(existing.Where(entry => entry.IsAuto || entry.IsScoreV1 != score.IsScoreV1)).ToList();
                        Write(scores);
                        return true;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
                    {
                        Console.WriteLine($"[LocalScoreManager] Error saving scores: {ex.Message}");
                        return false;
                    }
                }
            }

            public List<LocalScore> GetScores(string beatmapPath, string hash = "", bool scoreV1 = false)
            {
                if (string.IsNullOrWhiteSpace(beatmapPath)) return new();
                lock (_gate)
                {
                    try
                    {
                        var scores = Read(allowCache: true);
                        if (!string.IsNullOrEmpty(hash) && scores.TryGetValue(KeyFor(beatmapPath, hash), out var hashed))
                        {
                            var manual = hashed.Where(entry => !entry.IsAuto && entry.IsScoreV1 == scoreV1).ToList();
                            if (manual.Count > 0) return manual;
                        }
                        return scores.TryGetValue(KeyFor(beatmapPath, ""), out var legacy)
                            ? legacy.Where(entry => !entry.IsAuto && entry.IsScoreV1 == scoreV1).ToList() : new();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                    {
                        Console.WriteLine($"[LocalScoreManager] Error loading scores: {ex.Message}");
                        return new();
                    }
                }
            }

            private static string KeyFor(string beatmapPath, string hash) =>
                (!string.IsNullOrEmpty(hash) ? hash : Path.GetFileName(beatmapPath)).ToLowerInvariant();
        }
    }
}
