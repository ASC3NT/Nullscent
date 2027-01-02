#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Nullscent.Core.Practice
{
    public sealed class BeatmapPracticeRecord
    {
        public string BeatmapHash { get; set; } = string.Empty;
        public string? BeatmapTitle { get; set; }
        public string? DifficultyName { get; set; }
        public List<BeatmapBookmark> Bookmarks { get; set; } = new();
        public List<PracticeSegment> Segments { get; set; } = new();
        public List<PracticeGoal> Goals { get; set; } = new();
    }

    public sealed class PracticeDataDocument
    {
        public const int CurrentSchemaVersion = 1;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public Dictionary<string, BeatmapPracticeRecord> Beatmaps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<PracticeGoal> SessionGoals { get; set; } = new();
    }

    /// <summary>
    /// Paquete portable de exportación/importación para bookmarks, segmentos y objetivos de un beatmap.
    /// No incluye rutas personales del sistema de archivos (identidad basada en BeatmapHash).
    /// </summary>
    public sealed class PracticeExportBundle
    {
        public int SchemaVersion { get; set; } = PracticeDataDocument.CurrentSchemaVersion;
        public string BeatmapHash { get; set; } = string.Empty;
        public string? BeatmapTitle { get; set; }
        public string? DifficultyName { get; set; }
        public List<BeatmapBookmark> Bookmarks { get; set; } = new();
        public List<PracticeSegment> Segments { get; set; } = new();
        public List<PracticeGoal> Goals { get; set; } = new();
    }

    /// <summary>
    /// Almacén persistente versionado, atómico y recuperable ante corrupción para bookmarks,
    /// segmentos A/B y objetivos de práctica (Fase 9B/9C/9F).
    /// </summary>
    public sealed class PracticeDataStore
    {
        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

        private readonly object _gate = new();
        private readonly string _filePath;
        private PracticeDataDocument _doc = new();
        private bool _loaded;

        public string FilePath => _filePath;
        public bool RecoveredFromCorruption { get; private set; }

        public PracticeDataStore(string? filePath = null)
        {
            _filePath = string.IsNullOrWhiteSpace(filePath)
                ? NullscentPaths.Current.PracticeDataFilePath
                : filePath;
        }

        public void EnsureLoaded()
        {
            lock (_gate)
            {
                if (_loaded) return;
                LoadUnlocked();
            }
        }

        public BeatmapPracticeRecord GetRecord(string beatmapHash)
        {
            lock (_gate)
            {
                if (!_loaded) LoadUnlocked();
                string key = NormalizeHash(beatmapHash);
                if (key.Length == 0) return new BeatmapPracticeRecord();
                if (!_doc.Beatmaps.TryGetValue(key, out var rec))
                    return new BeatmapPracticeRecord { BeatmapHash = key };
                return CloneRecord(rec);
            }
        }

        public BeatmapBookmark AddOrUpdateBookmark(string beatmapHash, BeatmapBookmark bookmark, string? title = null, string? diffName = null)
        {
            if (bookmark == null) throw new ArgumentNullException(nameof(bookmark));
            if (!double.IsFinite(bookmark.TimeMs) || bookmark.TimeMs < 0.0)
                throw new ArgumentOutOfRangeException(nameof(bookmark), "Bookmark TimeMs must be finite and >= 0.");

            lock (_gate)
            {
                if (!_loaded) LoadUnlocked();
                var rec = GetOrCreateRecordUnlocked(beatmapHash, title, diffName);
                var copy = bookmark.Clone();
                copy.Label = string.IsNullOrWhiteSpace(copy.Label) ? "Bookmark" : copy.Label.Trim();
                int idx = rec.Bookmarks.FindIndex(b => string.Equals(b.Id, copy.Id, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0) rec.Bookmarks[idx] = copy;
                else rec.Bookmarks.Add(copy);
                rec.Bookmarks.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
                SaveUnlocked();
                return copy.Clone();
            }
        }

        public bool RemoveBookmark(string beatmapHash, string bookmarkId)
        {
            lock (_gate)
            {
                if (!_loaded) LoadUnlocked();
                string key = NormalizeHash(beatmapHash);
                if (key.Length == 0 || !_doc.Beatmaps.TryGetValue(key, out var rec)) return false;
                int removed = rec.Bookmarks.RemoveAll(b => string.Equals(b.Id, bookmarkId, StringComparison.OrdinalIgnoreCase));
                if (removed > 0) SaveUnlocked();
                return removed > 0;
            }
        }

        public BeatmapBookmark? NavigateBookmark(string beatmapHash, double currentTimeMs, bool forward)
        {
            lock (_gate)
            {
                if (!_loaded) LoadUnlocked();
                string key = NormalizeHash(beatmapHash);
                if (key.Length == 0 || !_doc.Beatmaps.TryGetValue(key, out var rec) || rec.Bookmarks.Count == 0)
                    return null;

                if (forward)
                {
                    for (int i = 0; i < rec.Bookmarks.Count; i++)
                    {
                        if (rec.Bookmarks[i].TimeMs > currentTimeMs + 250.0)
                            return rec.Bookmarks[i].Clone();
                    }
                    return rec.Bookmarks[0].Clone();
                }
                else
                {
                    for (int i = rec.Bookmarks.Count - 1; i >= 0; i--)
                    {
                        if (rec.Bookmarks[i].TimeMs < currentTimeMs - 1000.0)
                            return rec.Bookmarks[i].Clone();
                    }
                    return rec.Bookmarks[^1].Clone();
                }
            }
        }

        public PracticeSegment AddOrUpdateSegment(string beatmapHash, PracticeSegment segment, string? title = null, string? diffName = null)
        {
            if (segment == null) throw new ArgumentNullException(nameof(segment));
            if (!segment.IsValid)
                throw new ArgumentException("Segment interval is invalid (requires Start >= 0 and End >= Start + 1000ms).", nameof(segment));

            lock (_gate)
            {
                if (!_loaded) LoadUnlocked();
                var rec = GetOrCreateRecordUnlocked(beatmapHash, title, diffName);
                var copy = segment.Clone();
                copy.Name = string.IsNullOrWhiteSpace(copy.Name) ? "Segmento" : copy.Name.Trim();
                int idx = rec.Segments.FindIndex(s => string.Equals(s.Id, copy.Id, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0) rec.Segments[idx] = copy;
                else rec.Segments.Add(copy);
                rec.Segments.Sort((a, b) => a.StartTimeMs.CompareTo(b.StartTimeMs));
                SaveUnlocked();
                return copy.Clone();
            }
        }

        public bool RemoveSegment(string beatmapHash, string segmentId)
        {
            lock (_gate)
            {
                if (!_loaded) LoadUnlocked();
                string key = NormalizeHash(beatmapHash);
                if (key.Length == 0 || !_doc.Beatmaps.TryGetValue(key, out var rec)) return false;
                int removed = rec.Segments.RemoveAll(s => string.Equals(s.Id, segmentId, StringComparison.OrdinalIgnoreCase));
                if (removed > 0) SaveUnlocked();
                return removed > 0;
            }
        }

        public PracticeGoal AddOrUpdateGoal(string? beatmapHash, PracticeGoal goal, string? title = null, string? diffName = null)
        {
            if (goal == null) throw new ArgumentNullException(nameof(goal));
            if (!double.IsFinite(goal.TargetValue))
                throw new ArgumentException("Goal target value must be finite.", nameof(goal));

            lock (_gate)
            {
                if (!_loaded) LoadUnlocked();
                var copy = goal.Clone();
                copy.Name = string.IsNullOrWhiteSpace(copy.Name) ? "Objetivo" : copy.Name.Trim();

                if (copy.Scope == PracticeGoalScope.Session || string.IsNullOrWhiteSpace(beatmapHash))
                {
                    int idx = _doc.SessionGoals.FindIndex(g => string.Equals(g.Id, copy.Id, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0) _doc.SessionGoals[idx] = copy;
                    else _doc.SessionGoals.Add(copy);
                }
                else
                {
                    var rec = GetOrCreateRecordUnlocked(beatmapHash, title, diffName);
                    int idx = rec.Goals.FindIndex(g => string.Equals(g.Id, copy.Id, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0) rec.Goals[idx] = copy;
                    else rec.Goals.Add(copy);
                }
                SaveUnlocked();
                return copy.Clone();
            }
        }

        public bool RemoveGoal(string? beatmapHash, string goalId)
        {
            lock (_gate)
            {
                if (!_loaded) LoadUnlocked();
                int removed = _doc.SessionGoals.RemoveAll(g => string.Equals(g.Id, goalId, StringComparison.OrdinalIgnoreCase));
                string key = NormalizeHash(beatmapHash);
                if (key.Length > 0 && _doc.Beatmaps.TryGetValue(key, out var rec))
                    removed += rec.Goals.RemoveAll(g => string.Equals(g.Id, goalId, StringComparison.OrdinalIgnoreCase));
                if (removed > 0) SaveUnlocked();
                return removed > 0;
            }
        }

        public List<PracticeGoal> GetActiveGoals(string? beatmapHash, string? segmentId = null)
        {
            lock (_gate)
            {
                if (!_loaded) LoadUnlocked();
                var list = new List<PracticeGoal>();
                foreach (var g in _doc.SessionGoals)
                    if (g.Enabled) list.Add(g.Clone());
                string key = NormalizeHash(beatmapHash);
                if (key.Length > 0 && _doc.Beatmaps.TryGetValue(key, out var rec))
                {
                    foreach (var g in rec.Goals)
                    {
                        if (!g.Enabled) continue;
                        if (g.Scope == PracticeGoalScope.Segment && !string.Equals(g.SegmentId, segmentId, StringComparison.OrdinalIgnoreCase))
                            continue;
                        list.Add(g.Clone());
                    }
                }
                return list;
            }
        }

        public string ExportBeatmapBundleJson(string beatmapHash)
        {
            var rec = GetRecord(beatmapHash);
            var bundle = new PracticeExportBundle
            {
                SchemaVersion = PracticeDataDocument.CurrentSchemaVersion,
                BeatmapHash = rec.BeatmapHash,
                BeatmapTitle = rec.BeatmapTitle,
                DifficultyName = rec.DifficultyName,
                Bookmarks = rec.Bookmarks,
                Segments = rec.Segments,
                Goals = rec.Goals
            };
            return JsonSerializer.Serialize(bundle, JsonOpts);
        }

        public bool TryImportBeatmapBundleJson(string json, out int importedBookmarks, out int importedSegments, out int importedGoals)
        {
            importedBookmarks = 0;
            importedSegments = 0;
            importedGoals = 0;
            try
            {
                var bundle = JsonSerializer.Deserialize<PracticeExportBundle>(json);
                string key = NormalizeHash(bundle?.BeatmapHash);
                if (bundle == null || key.Length == 0) return false;

                lock (_gate)
                {
                    if (!_loaded) LoadUnlocked();
                    var rec = GetOrCreateRecordUnlocked(key, bundle.BeatmapTitle, bundle.DifficultyName);
                    if (bundle.Bookmarks != null)
                    {
                        foreach (var b in bundle.Bookmarks)
                        {
                            if (b == null || !double.IsFinite(b.TimeMs) || b.TimeMs < 0.0) continue;
                            if (!rec.Bookmarks.Any(x => Math.Abs(x.TimeMs - b.TimeMs) < 10.0 && string.Equals(x.Label, b.Label, StringComparison.OrdinalIgnoreCase)))
                            {
                                rec.Bookmarks.Add(b.Clone());
                                importedBookmarks++;
                            }
                        }
                        rec.Bookmarks.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
                    }
                    if (bundle.Segments != null)
                    {
                        foreach (var s in bundle.Segments)
                        {
                            if (s == null || !s.IsValid) continue;
                            if (!rec.Segments.Any(x => Math.Abs(x.StartTimeMs - s.StartTimeMs) < 10.0 && Math.Abs(x.EndTimeMs - s.EndTimeMs) < 10.0))
                            {
                                rec.Segments.Add(s.Clone());
                                importedSegments++;
                            }
                        }
                        rec.Segments.Sort((a, b) => a.StartTimeMs.CompareTo(b.StartTimeMs));
                    }
                    if (bundle.Goals != null)
                    {
                        foreach (var g in bundle.Goals)
                        {
                            if (g == null || !double.IsFinite(g.TargetValue)) continue;
                            if (!rec.Goals.Any(x => string.Equals(x.Id, g.Id, StringComparison.OrdinalIgnoreCase)))
                            {
                                rec.Goals.Add(g.Clone());
                                importedGoals++;
                            }
                        }
                    }
                    SaveUnlocked();
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private BeatmapPracticeRecord GetOrCreateRecordUnlocked(string beatmapHash, string? title, string? diffName)
        {
            string key = NormalizeHash(beatmapHash);
            if (key.Length == 0)
                throw new ArgumentException("BeatmapHash is required.", nameof(beatmapHash));

            if (!_doc.Beatmaps.TryGetValue(key, out var rec))
            {
                rec = new BeatmapPracticeRecord { BeatmapHash = key };
                _doc.Beatmaps[key] = rec;
            }
            if (!string.IsNullOrWhiteSpace(title)) rec.BeatmapTitle = title.Trim();
            if (!string.IsNullOrWhiteSpace(diffName)) rec.DifficultyName = diffName.Trim();
            return rec;
        }

        private void LoadUnlocked()
        {
            _loaded = true;
            if (!File.Exists(_filePath))
            {
                _doc = new PracticeDataDocument();
                return;
            }

            try
            {
                string json = File.ReadAllText(_filePath);
                var parsed = JsonSerializer.Deserialize<PracticeDataDocument>(json);
                if (parsed == null)
                    throw new InvalidDataException("Null practice-data.json document.");

                _doc = SanitizeDocument(parsed);
            }
            catch
            {
                RecoveredFromCorruption = true;
                try
                {
                    string backup = _filePath + ".corrupt";
                    File.Copy(_filePath, backup, overwrite: true);
                }
                catch { }
                _doc = new PracticeDataDocument();
            }
        }

        private static PracticeDataDocument SanitizeDocument(PracticeDataDocument raw)
        {
            var clean = new PracticeDataDocument { SchemaVersion = PracticeDataDocument.CurrentSchemaVersion };
            if (raw.SessionGoals != null)
            {
                foreach (var g in raw.SessionGoals)
                    if (g != null && double.IsFinite(g.TargetValue))
                        clean.SessionGoals.Add(g.Clone());
            }
            if (raw.Beatmaps != null)
            {
                foreach (var kv in raw.Beatmaps)
                {
                    string key = NormalizeHash(kv.Key);
                    if (key.Length == 0 || kv.Value == null) continue;
                    var rec = new BeatmapPracticeRecord
                    {
                        BeatmapHash = key,
                        BeatmapTitle = kv.Value.BeatmapTitle,
                        DifficultyName = kv.Value.DifficultyName
                    };
                    if (kv.Value.Bookmarks != null)
                        foreach (var b in kv.Value.Bookmarks)
                            if (b != null && double.IsFinite(b.TimeMs) && b.TimeMs >= 0.0)
                                rec.Bookmarks.Add(b.Clone());
                    if (kv.Value.Segments != null)
                        foreach (var s in kv.Value.Segments)
                            if (s != null && s.IsValid)
                                rec.Segments.Add(s.Clone());
                    if (kv.Value.Goals != null)
                        foreach (var g in kv.Value.Goals)
                            if (g != null && double.IsFinite(g.TargetValue))
                                rec.Goals.Add(g.Clone());

                    rec.Bookmarks.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
                    rec.Segments.Sort((a, b) => a.StartTimeMs.CompareTo(b.StartTimeMs));
                    clean.Beatmaps[key] = rec;
                }
            }
            return clean;
        }

        private void SaveUnlocked()
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string tmp = _filePath + ".tmp";
            string json = JsonSerializer.Serialize(_doc, JsonOpts);
            File.WriteAllText(tmp, json);
            if (File.Exists(_filePath))
                File.Replace(tmp, _filePath, null);
            else
                File.Move(tmp, _filePath);
        }

        private static BeatmapPracticeRecord CloneRecord(BeatmapPracticeRecord r) => new()
        {
            BeatmapHash = r.BeatmapHash,
            BeatmapTitle = r.BeatmapTitle,
            DifficultyName = r.DifficultyName,
            Bookmarks = r.Bookmarks.Select(b => b.Clone()).ToList(),
            Segments = r.Segments.Select(s => s.Clone()).ToList(),
            Goals = r.Goals.Select(g => g.Clone()).ToList()
        };

        private static string NormalizeHash(string? hash) =>
            string.IsNullOrWhiteSpace(hash) ? string.Empty : hash.Trim().ToLowerInvariant();
    }
}
