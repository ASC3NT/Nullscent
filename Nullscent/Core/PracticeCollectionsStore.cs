#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Nullscent.UI;

namespace Nullscent.Core
{
    internal sealed class PracticeCollectionsData
    {
        public int Version { get; set; } = 1;
        public List<string> Favorites { get; set; } = new();
        public Dictionary<string, List<string>> Lists { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Stores local Favorites and Practice Lists exclusively inside Nullscent's own data directory.
    /// Never reads or writes inside osu!stable folders.
    /// </summary>
    internal sealed class PracticeCollectionsStore
    {
        public const string DefaultPracticeList = "Práctica";
        public static PracticeCollectionsStore Instance { get; } = new(ResolvePath());

        private readonly string _path;
        private readonly object _gate = new();
        private HashSet<string> _favorites = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, HashSet<string>> _lists = new(StringComparer.OrdinalIgnoreCase);
        private bool _loaded;

        internal PracticeCollectionsStore(string path)
        {
            _path = path;
        }

        private static string ResolvePath()
        {
            string localPath = Path.Combine(AppContext.BaseDirectory, "practice-collections.json");
            try
            {
                string probe = Path.Combine(AppContext.BaseDirectory, $".collections-{Guid.NewGuid():N}.tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return localPath;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Nullscent", "practice-collections.json");
            }
        }

        internal static string KeyFor(BeatmapDifficulty diff) =>
            !string.IsNullOrWhiteSpace(diff.Hash)
                ? diff.Hash.Trim().ToLowerInvariant()
                : Path.GetFileName(diff.FilePath ?? string.Empty).ToLowerInvariant();

        private void EnsureLoadedLocked()
        {
            if (_loaded) return;
            _loaded = true;
            _favorites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _lists = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
            {
                [DefaultPracticeList] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            };

            if (!File.Exists(_path)) return;
            try
            {
                using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var data = JsonSerializer.Deserialize<PracticeCollectionsData>(stream);
                if (data == null) return;
                if (data.Favorites != null)
                {
                    foreach (string key in data.Favorites)
                        if (!string.IsNullOrWhiteSpace(key)) _favorites.Add(key);
                }
                if (data.Lists != null)
                {
                    foreach (var (name, items) in data.Lists)
                    {
                        if (string.IsNullOrWhiteSpace(name) || items == null) continue;
                        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (string item in items)
                            if (!string.IsNullOrWhiteSpace(item)) set.Add(item);
                        _lists[name.Trim()] = set;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Console.WriteLine($"[PracticeCollections] Failed to load collections: {ex.Message}");
            }
        }

        private void SaveLocked()
        {
            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = _path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                var data = new PracticeCollectionsData
                {
                    Version = 1,
                    Favorites = _favorites.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList(),
                    Lists = _lists.ToDictionary(
                        kvp => kvp.Key,
                        kvp => kvp.Value.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList(),
                        StringComparer.OrdinalIgnoreCase)
                };
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, data, new JsonSerializerOptions { WriteIndented = true });
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[PracticeCollections] Failed to save collections: {ex.Message}");
            }
            finally
            {
                if (File.Exists(temp))
                    try { File.Delete(temp); } catch { }
            }
        }

        public bool IsFavorite(BeatmapDifficulty? diff)
        {
            if (diff == null) return false;
            string key = KeyFor(diff);
            if (key.Length == 0) return false;
            lock (_gate)
            {
                EnsureLoadedLocked();
                return _favorites.Contains(key);
            }
        }

        public bool HasAnyFavorite(BeatmapSet set)
        {
            lock (_gate)
            {
                EnsureLoadedLocked();
                for (int i = 0; i < set.Difficulties.Count; i++)
                {
                    string key = KeyFor(set.Difficulties[i]);
                    if (key.Length > 0 && _favorites.Contains(key)) return true;
                }
                return false;
            }
        }

        public bool ToggleFavorite(BeatmapDifficulty diff)
        {
            string key = KeyFor(diff);
            if (key.Length == 0) return false;
            lock (_gate)
            {
                EnsureLoadedLocked();
                bool added = _favorites.Add(key);
                if (!added) _favorites.Remove(key);
                SaveLocked();
                return added;
            }
        }

        public bool IsInList(string listName, BeatmapDifficulty? diff)
        {
            if (diff == null || string.IsNullOrWhiteSpace(listName)) return false;
            string key = KeyFor(diff);
            if (key.Length == 0) return false;
            lock (_gate)
            {
                EnsureLoadedLocked();
                return _lists.TryGetValue(listName.Trim(), out var items) && items.Contains(key);
            }
        }

        public bool ToggleInList(string listName, BeatmapDifficulty diff)
        {
            if (string.IsNullOrWhiteSpace(listName)) return false;
            string key = KeyFor(diff);
            if (key.Length == 0) return false;
            string normalized = listName.Trim();
            lock (_gate)
            {
                EnsureLoadedLocked();
                if (!_lists.TryGetValue(normalized, out var items))
                    _lists[normalized] = items = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool added = items.Add(key);
                if (!added) items.Remove(key);
                SaveLocked();
                return added;
            }
        }

        public string? FirstListFor(BeatmapSet set)
        {
            lock (_gate)
            {
                EnsureLoadedLocked();
                foreach (var (name, items) in _lists)
                {
                    if (items.Count == 0) continue;
                    for (int i = 0; i < set.Difficulties.Count; i++)
                    {
                        string key = KeyFor(set.Difficulties[i]);
                        if (key.Length > 0 && items.Contains(key))
                            return name;
                    }
                }
                return null;
            }
        }
    }
}
