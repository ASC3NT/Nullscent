#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Nullscent.Core.PlayerData;
using Nullscent.UI;

namespace Nullscent.Core.Library
{
    public sealed record LibraryQueryResult(
        long Generation,
        string Query,
        LibrarySortMode SortMode,
        List<BeatmapSet> FilteredSets,
        int PreservedSetIndex,
        int PreservedDifficultyIndex,
        double ElapsedMs);

    /// <summary>
    /// Motor asíncrono de búsqueda, filtrado avanzado y ordenamiento para Song Select (Fase 6).
    /// Soporta cancelación por generación, snapshots inmutables, preservación de selección
    /// e integración O(1) con el índice en memoria de PlayerData (BeatmapPracticeAggregate).
    /// </summary>
    internal sealed class AsyncLibraryQueryEngine : IDisposable
    {
        private readonly object _gate = new();
        private CancellationTokenSource? _activeCts;
        private long _generation;

        public long CurrentGeneration => Interlocked.Read(ref _generation);

        public Task<LibraryQueryResult> QueryAsync(
            IReadOnlyList<BeatmapSet> sourceSets,
            string query,
            double rate,
            LibrarySortMode sortMode,
            IReadOnlyDictionary<string, BeatmapPracticeAggregate>? practiceIndex,
            string? selectedDifficultyHash,
            string? selectedDifficultyPath,
            string? selectedSetGroupKey,
            int previousDifficultyIndex)
        {
            long gen = Interlocked.Increment(ref _generation);
            CancellationToken token;
            lock (_gate)
            {
                try { _activeCts?.Cancel(); } catch { }
                _activeCts?.Dispose();
                _activeCts = new CancellationTokenSource();
                token = _activeCts.Token;
            }

            return Task.Run(() => ExecuteQuery(
                sourceSets, query, rate, sortMode, practiceIndex,
                selectedDifficultyHash, selectedDifficultyPath, selectedSetGroupKey,
                previousDifficultyIndex, gen, token), token);
        }

        internal static LibraryQueryResult ExecuteQuery(
            IReadOnlyList<BeatmapSet> sourceSets,
            string query,
            double rate,
            LibrarySortMode sortMode,
            IReadOnlyDictionary<string, BeatmapPracticeAggregate>? practiceIndex,
            string? selectedDifficultyHash,
            string? selectedDifficultyPath,
            string? selectedSetGroupKey,
            int previousDifficultyIndex,
            long generation = 0,
            CancellationToken ct = default)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var filtered = new List<BeatmapSet>(sourceSets.Count);

            if (string.IsNullOrWhiteSpace(query))
            {
                for (int i = 0; i < sourceSets.Count; i++)
                {
                    if ((i & 511) == 0) ct.ThrowIfCancellationRequested();
                    filtered.Add(sourceSets[i]);
                }
            }
            else
            {
                var search = new BeatmapSearch(query, rate, practiceIndex);
                for (int i = 0; i < sourceSets.Count; i++)
                {
                    if ((i & 255) == 0) ct.ThrowIfCancellationRequested();
                    var match = sourceSets[i].Filter(search);
                    if (match != null)
                        filtered.Add(match);
                }
            }

            ct.ThrowIfCancellationRequested();
            SortSets(filtered, sortMode, rate, practiceIndex);
            ct.ThrowIfCancellationRequested();

            var (setIdx, diffIdx) = ResolveSelection(
                filtered, selectedDifficultyHash, selectedDifficultyPath, selectedSetGroupKey, previousDifficultyIndex);

            sw.Stop();
            return new LibraryQueryResult(generation, query, sortMode, filtered, setIdx, diffIdx, sw.Elapsed.TotalMilliseconds);
        }

        private static void SortSets(
            List<BeatmapSet> sets,
            LibrarySortMode mode,
            double rate,
            IReadOnlyDictionary<string, BeatmapPracticeAggregate>? practice)
        {
            if (sets.Count <= 1) return;

            static int CompareArtistTitle(BeatmapSet a, BeatmapSet b)
            {
                int c = string.Compare(a.DisplayArtist, b.DisplayArtist, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.Compare(a.DisplayTitle, b.DisplayTitle, StringComparison.OrdinalIgnoreCase);
            }

            switch (mode)
            {
                case LibrarySortMode.Artist:
                    sets.Sort(CompareArtistTitle);
                    break;
                case LibrarySortMode.Title:
                    sets.Sort((a, b) =>
                    {
                        int c = string.Compare(a.DisplayTitle, b.DisplayTitle, StringComparison.OrdinalIgnoreCase);
                        return c != 0 ? c : string.Compare(a.DisplayArtist, b.DisplayArtist, StringComparison.OrdinalIgnoreCase);
                    });
                    break;
                case LibrarySortMode.DifficultyAsc:
                    sets.Sort((a, b) =>
                    {
                        double sa = a.MaxStarsAt(rate) ?? double.PositiveInfinity;
                        double sb = b.MaxStarsAt(rate) ?? double.PositiveInfinity;
                        int c = sa.CompareTo(sb);
                        return c != 0 ? c : CompareArtistTitle(a, b);
                    });
                    break;
                case LibrarySortMode.DifficultyDesc:
                    sets.Sort((a, b) =>
                    {
                        double sa = a.MaxStarsAt(rate) ?? double.NegativeInfinity;
                        double sb = b.MaxStarsAt(rate) ?? double.NegativeInfinity;
                        int c = sb.CompareTo(sa);
                        return c != 0 ? c : CompareArtistTitle(a, b);
                    });
                    break;
                case LibrarySortMode.BpmDesc:
                    sets.Sort((a, b) =>
                    {
                        double ba = a.Difficulties.Count > 0 ? a.Difficulties[0].BPM : 0;
                        double bb = b.Difficulties.Count > 0 ? b.Difficulties[0].BPM : 0;
                        int c = bb.CompareTo(ba);
                        return c != 0 ? c : CompareArtistTitle(a, b);
                    });
                    break;
                case LibrarySortMode.LengthAsc:
                    sets.Sort((a, b) =>
                    {
                        int la = a.Difficulties.Count > 0 ? a.Difficulties[0].Length : int.MaxValue;
                        int lb = b.Difficulties.Count > 0 ? b.Difficulties[0].Length : int.MaxValue;
                        int c = la.CompareTo(lb);
                        return c != 0 ? c : CompareArtistTitle(a, b);
                    });
                    break;
                case LibrarySortMode.RecentlyPlayed:
                    sets.Sort((a, b) =>
                    {
                        DateTimeOffset ta = GetBestPracticeLastPlayed(a, practice);
                        DateTimeOffset tb = GetBestPracticeLastPlayed(b, practice);
                        int c = tb.CompareTo(ta);
                        return c != 0 ? c : CompareArtistTitle(a, b);
                    });
                    break;
                case LibrarySortMode.BestAccuracy:
                    sets.Sort((a, b) =>
                    {
                        double aa = GetBestPracticeAccuracy(a, practice);
                        double ab = GetBestPracticeAccuracy(b, practice);
                        int c = ab.CompareTo(aa);
                        return c != 0 ? c : CompareArtistTitle(a, b);
                    });
                    break;
                case LibrarySortMode.MostPlayed:
                    sets.Sort((a, b) =>
                    {
                        int pa = GetTotalPracticeAttempts(a, practice);
                        int pb = GetTotalPracticeAttempts(b, practice);
                        int c = pb.CompareTo(pa);
                        return c != 0 ? c : CompareArtistTitle(a, b);
                    });
                    break;
            }
        }

        private static DateTimeOffset GetBestPracticeLastPlayed(BeatmapSet set, IReadOnlyDictionary<string, BeatmapPracticeAggregate>? practice)
        {
            if (practice == null || practice.Count == 0) return DateTimeOffset.MinValue;
            DateTimeOffset latest = DateTimeOffset.MinValue;
            for (int i = 0; i < set.Difficulties.Count; i++)
            {
                if (TryLookupPractice(set.Difficulties[i], practice, out var agg) && agg.LastPlayedUtc > latest)
                    latest = agg.LastPlayedUtc;
            }
            return latest;
        }

        private static double GetBestPracticeAccuracy(BeatmapSet set, IReadOnlyDictionary<string, BeatmapPracticeAggregate>? practice)
        {
            if (practice == null || practice.Count == 0) return -1.0;
            double best = -1.0;
            for (int i = 0; i < set.Difficulties.Count; i++)
            {
                if (TryLookupPractice(set.Difficulties[i], practice, out var agg) && agg.BestAccuracy > best)
                    best = agg.BestAccuracy;
            }
            return best;
        }

        private static int GetTotalPracticeAttempts(BeatmapSet set, IReadOnlyDictionary<string, BeatmapPracticeAggregate>? practice)
        {
            if (practice == null || practice.Count == 0) return 0;
            int total = 0;
            for (int i = 0; i < set.Difficulties.Count; i++)
            {
                if (TryLookupPractice(set.Difficulties[i], practice, out var agg))
                    total += agg.AttemptCount;
            }
            return total;
        }

        internal static bool TryLookupPractice(
            BeatmapDifficulty diff,
            IReadOnlyDictionary<string, BeatmapPracticeAggregate>? practice,
            out BeatmapPracticeAggregate aggregate)
        {
            aggregate = null!;
            if (practice == null || practice.Count == 0) return false;
            if (!string.IsNullOrEmpty(diff.Hash) && practice.TryGetValue(diff.Hash, out aggregate!))
                return true;
            if (!string.IsNullOrEmpty(diff.FilePath) && practice.TryGetValue(diff.FilePath, out aggregate!))
                return true;
            return false;
        }

        private static (int SetIndex, int DiffIndex) ResolveSelection(
            List<BeatmapSet> sets,
            string? selectedHash,
            string? selectedPath,
            string? selectedGroupKey,
            int previousDiffIndex)
        {
            if (sets.Count == 0) return (0, 0);

            if (!string.IsNullOrEmpty(selectedHash) || !string.IsNullOrEmpty(selectedPath))
            {
                for (int s = 0; s < sets.Count; s++)
                {
                    var diffs = sets[s].Difficulties;
                    for (int d = 0; d < diffs.Count; d++)
                    {
                        if ((!string.IsNullOrEmpty(selectedHash) && string.Equals(diffs[d].Hash, selectedHash, StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrEmpty(selectedPath) && string.Equals(diffs[d].FilePath, selectedPath, StringComparison.OrdinalIgnoreCase)))
                            return (s, d);
                    }
                }
            }

            if (!string.IsNullOrEmpty(selectedGroupKey))
            {
                for (int s = 0; s < sets.Count; s++)
                {
                    if (sets[s].GroupKey == selectedGroupKey)
                        return (s, Math.Clamp(previousDiffIndex, 0, Math.Max(0, sets[s].Difficulties.Count - 1)));
                }
            }

            return (0, 0);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                try { _activeCts?.Cancel(); } catch { }
                _activeCts?.Dispose();
                _activeCts = null;
            }
        }
    }
}
