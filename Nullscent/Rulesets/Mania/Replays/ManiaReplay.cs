#nullable enable

using System;
using System.Collections.Generic;
using Nullscent.Core.Analytics;
using Nullscent.Rulesets.Mania.Objects;

namespace Nullscent.Rulesets.Mania.Replays
{
    public readonly record struct ManiaReplayFrame(double TimeMs, int KeyBitmask);

    public sealed class ManiaReplay
    {
        public const int CurrentFormatVersion = 2;

        public int FormatVersion { get; set; } = CurrentFormatVersion;
        public string SourceFormat { get; set; } = "nsr";
        public string BeatmapHash { get; set; } = string.Empty;
        public string BeatmapTitle { get; set; } = string.Empty;
        public string BeatmapArtist { get; set; } = string.Empty;
        public string DifficultyName { get; set; } = string.Empty;
        public int KeyCount { get; set; } = 4;
        public string PlayerName { get; set; } = "Guest";
        public string Mods { get; set; } = "None";
        public double Rate { get; set; } = 1.0;
        public string Ruleset { get; set; } = "Lazer";
        public float OverallDifficulty { get; set; } = 8f;
        public bool IsScoreV1 { get; set; } = true;
        public bool IsAutoplay { get; set; }
        public long Score { get; set; }
        public int MaxCombo { get; set; }
        public double Accuracy { get; set; }
        public string Grade { get; set; } = "D";
        public int PerfectCount { get; set; }
        public int GreatCount { get; set; }
        public int GoodCount { get; set; }
        public int OkCount { get; set; }
        public int MehCount { get; set; }
        public int MissCount { get; set; }
        public double? UnstableRate { get; set; }
        public double? MeanOffsetMs { get; set; }
        public DateTime PlayedAtUtc { get; set; } = DateTime.UtcNow;
        public List<ManiaReplayFrame> Frames { get; set; } = new();
        public List<ReplayTimelineMarkerContract> Markers { get; set; } = new();
        public CompactTimingSnapshot? TimingSnapshot { get; set; }
    }

    /// <summary>
    /// Lightweight edge recorder for human gameplay. Only appends a frame when the column bitmask changes.
    /// </summary>
    internal sealed class ManiaReplayRecorder
    {
        private readonly List<ManiaReplayFrame> _frames = new(1024);
        private int _currentMask;

        public IReadOnlyList<ManiaReplayFrame> Frames => _frames;

        public void Record(int column, double timeMs, bool pressed)
        {
            if (column < 0 || column >= 18 || !double.IsFinite(timeMs))
                return;

            int bit = 1 << column;
            int nextMask = pressed ? (_currentMask | bit) : (_currentMask & ~bit);
            if (nextMask == _currentMask)
                return;

            _currentMask = nextMask;
            _frames.Add(new ManiaReplayFrame(timeMs, nextMask));
        }

        public List<ManiaReplayFrame> ToFrameList() => new(_frames);
    }

    /// <summary>
    /// Deterministic replay playback engine driving the exact same gameplay input pipeline as human input.
    /// Used identically for Autoplay replays, native .nsr replays, and imported .osr replays.
    /// </summary>
    internal sealed class ManiaReplayPlayer
    {
        private readonly IReadOnlyList<ManiaReplayFrame> _frames;
        private readonly int _keyCount;
        private int _nextIndex;
        private int _activeMask;

        public ManiaReplay Replay { get; }
        public int FrameIndex => _nextIndex;
        public int FrameCount => _frames.Count;
        public int ActiveMask => _activeMask;

        public ManiaReplayPlayer(ManiaReplay replay, int keyCount)
        {
            Replay = replay ?? throw new ArgumentNullException(nameof(replay));
            _frames = replay.Frames;
            _keyCount = Math.Clamp(keyCount, 1, 18);
        }

        public void Reset()
        {
            _nextIndex = 0;
            _activeMask = 0;
        }

        /// <summary>
        /// Seek determinista hacia adelante o hacia atrás en O(log N).
        /// Libera limpiamente cualquier columna activa para evitar teclas pegadas y reposiciona el cursor exacto.
        /// </summary>
        public void SeekTo(double targetTimeMs, Action<int, double, bool>? emitRelease = null)
        {
            if (_activeMask != 0 && emitRelease != null)
            {
                for (int col = 0; col < _keyCount; col++)
                {
                    if ((_activeMask & (1 << col)) != 0)
                        emitRelease(col, targetTimeMs, false);
                }
            }

            _activeMask = 0;
            if (_frames.Count == 0)
            {
                _nextIndex = 0;
                return;
            }

            // Búsqueda binaria del primer frame con TimeMs >= targetTimeMs
            int lo = 0, hi = _frames.Count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_frames[mid].TimeMs < targetTimeMs) lo = mid + 1;
                else hi = mid;
            }

            _nextIndex = lo;
            if (lo > 0)
            {
                int priorMask = _frames[lo - 1].KeyBitmask & ((1 << _keyCount) - 1);
                _activeMask = priorMask;
            }
        }

        public void Advance(double currentTimeMs, Action<int, double, bool> emitInput)
        {
            while (_nextIndex < _frames.Count && _frames[_nextIndex].TimeMs <= currentTimeMs)
            {
                var frame = _frames[_nextIndex++];
                int targetMask = frame.KeyBitmask & ((1 << _keyCount) - 1);
                int changed = _activeMask ^ targetMask;
                if (changed == 0) continue;

                // Emit releases before presses at the same timestamp so adjacent notes/LNs never clip.
                int released = _activeMask & ~targetMask;
                int pressed = targetMask & ~_activeMask;

                for (int col = 0; col < _keyCount; col++)
                {
                    if ((released & (1 << col)) != 0)
                        emitInput(col, frame.TimeMs, false);
                }
                for (int col = 0; col < _keyCount; col++)
                {
                    if ((pressed & (1 << col)) != 0)
                        emitInput(col, frame.TimeMs, true);
                }

                _activeMask = targetMask;
            }
        }

        /// <summary>
        /// Generates a standard ManiaReplay from chart objects so Autoplay executes through the
        /// exact same replay playback pipeline as human and imported replays.
        /// </summary>
        public static ManiaReplay GenerateAutoReplay(
            IEnumerable<ManiaHitObject> notes,
            int keyCount,
            string beatmapHash = "",
            string title = "",
            string artist = "",
            string difficultyName = "",
            double rate = 1.0)
        {
            int clampedKeys = Math.Clamp(keyCount, 1, 18);
            var edges = new List<(double Time, bool Pressed, int Column)>();
            var perColumn = new List<ManiaHitObject>[clampedKeys];
            for (int i = 0; i < clampedKeys; i++) perColumn[i] = new List<ManiaHitObject>();

            foreach (var note in notes)
            {
                if (note.Column < 0 || note.Column >= clampedKeys) continue;
                perColumn[note.Column].Add(note);
            }

            for (int col = 0; col < clampedKeys; col++)
            {
                var colNotes = perColumn[col];
                colNotes.Sort((a, b) => a.StartTime.CompareTo(b.StartTime));
                for (int i = 0; i < colNotes.Count; i++)
                {
                    var obj = colNotes[i];
                    double releaseTime;
                    if (obj is HoldNote hold)
                    {
                        releaseTime = hold.EndTime > hold.StartTime ? hold.EndTime : hold.StartTime + 1.0;
                    }
                    else
                    {
                        releaseTime = obj.StartTime + 20.0;
                        if (i + 1 < colNotes.Count && colNotes[i + 1].StartTime <= releaseTime)
                            releaseTime = obj.StartTime + Math.Max(1.0, (colNotes[i + 1].StartTime - obj.StartTime) * 0.9);
                    }
                    edges.Add((obj.StartTime, true, col));
                    edges.Add((releaseTime, false, col));
                }
            }

            // Sort chronologically; releases precede presses at identical timestamps.
            edges.Sort((a, b) =>
            {
                int cmp = a.Time.CompareTo(b.Time);
                return cmp != 0 ? cmp : a.Pressed.CompareTo(b.Pressed);
            });

            var frames = new List<ManiaReplayFrame>(edges.Count);
            int mask = 0;
            int idx = 0;
            while (idx < edges.Count)
            {
                double t = edges[idx].Time;
                int releaseMask = 0;
                int pressMask = 0;
                while (idx < edges.Count && Math.Abs(edges[idx].Time - t) < 1e-6)
                {
                    int bit = 1 << edges[idx].Column;
                    if (edges[idx].Pressed) pressMask |= bit;
                    else releaseMask |= bit;
                    idx++;
                }

                // If a column both releases and presses at the exact same timestamp, emit the release frame first.
                int overlap = releaseMask & pressMask;
                if (overlap != 0 && (mask & overlap) != 0)
                {
                    mask &= ~overlap;
                    frames.Add(new ManiaReplayFrame(t, mask));
                }

                int nextMask = (mask & ~releaseMask) | pressMask;
                if (nextMask != mask || frames.Count == 0)
                {
                    mask = nextMask;
                    frames.Add(new ManiaReplayFrame(t, mask));
                }
            }

            return new ManiaReplay
            {
                FormatVersion = 1,
                SourceFormat = "auto",
                BeatmapHash = beatmapHash,
                BeatmapTitle = title,
                BeatmapArtist = artist,
                DifficultyName = difficultyName,
                KeyCount = clampedKeys,
                PlayerName = "Autoplay",
                Mods = "AT",
                Rate = rate,
                IsAutoplay = true,
                Frames = frames
            };
        }
    }
}
