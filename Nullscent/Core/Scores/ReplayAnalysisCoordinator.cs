#nullable enable

using Nullscent.Beatmap;
using Nullscent.Rulesets.Mania.Scoring;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Nullscent.Core.Scores
{
    public enum ReplayAnalysisStage
    {
        Idle = 0,
        PreparingReplay = 1,
        ReconstructingTiming = 2,
        ComputingStatistics = 3,
        Completed = 4,
        Cancelled = 5,
        Failed = 6
    }

    public sealed record ReplayAnalysisProgress(
        string EntryStableId,
        ReplayAnalysisStage Stage,
        float Progress01,
        string StatusText,
        double ElapsedMs,
        IReadOnlyList<HitErrorSample>? Samples = null,
        string? ErrorMessage = null);

    /// <summary>
    /// Coordinador asíncrono modular para la reconstrucción pesada de replays externos y nativos (Fase 9N-B).
    /// - Nunca bloquea el hilo principal de MonoGame (Update/Draw/input permanecen libres).
    /// - Serializa el trabajo pesado (máximo 1 reconstrucción activa), con cancelación cooperativa y protección
    ///   contra resultados obsoletos mediante identificador de generación.
    /// - Cachea resultados reconstruidos por StableId (con límite acotado de memoria) para reutilización instantánea.
    /// </summary>
    internal sealed class ReplayAnalysisCoordinator : IDisposable
    {
        private const int MaxCachedReplays = 12;
        private const long MaxCachedBytes = 16L * 1024 * 1024; // Presupuesto de 16 MiB (Sección H)
        private const int BytesPerSampleEstimate = 32;

        private readonly object _gate = new();
        private readonly Dictionary<string, (IReadOnlyList<HitErrorSample> Samples, long EstBytes)> _sampleCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> _cacheOrder = new();
        private long _cachedBytesTotal;

        public long CachedBytesTotal { get { lock (_gate) return _cachedBytesTotal; } }
        public int CachedEntryCount { get { lock (_gate) return _sampleCache.Count; } }

        private static string BuildCacheKey(UnifiedScoreEntry entry)
        {
            var prof = Nullscent.Rulesets.Mania.Compatibility.ManiaCompatibilityResolver.ResolveForExternal(
                sourceFormat: entry.Origin == ScoreOrigin.OsuStable ? "osr" : null,
                isScoreV1Flag: entry.ScoreSystem is ScoreSystemKind.ScoreV1 or ScoreSystemKind.Classic,
                modsText: entry.Mods,
                isLazerOrigin: entry.Origin == ScoreOrigin.OsuLazer);

            string replayIdentity = !string.IsNullOrEmpty(entry.ReplayHash) ? entry.ReplayHash : (entry.ReplayPath ?? string.Empty);
            if (!string.IsNullOrEmpty(entry.ReplayPath) && System.IO.File.Exists(entry.ReplayPath))
            {
                try
                {
                    var fi = new System.IO.FileInfo(entry.ReplayPath);
                    long quickSig = ComputeQuickFileSignature(entry.ReplayPath, fi.Length);
                    replayIdentity = $"{replayIdentity}:{fi.Length}:{fi.LastWriteTimeUtc.Ticks}:{quickSig:X16}";
                }
                catch { }
            }
            return $"{entry.StableId}|{(int)prof.Profile}|{entry.BeatmapHash}|{replayIdentity}|{(int)entry.ScoreSystem}|{entry.Mods}|{entry.EffectiveRate:0.###}|v{UnifiedScoreCacheDocument.CurrentAlgorithmVersion}";
        }

        private static long ComputeQuickFileSignature(string path, long length)
        {
            using var fs = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read | System.IO.FileShare.Delete);
            Span<byte> buf = stackalloc byte[512];
            ulong hash = 14695981039346656037UL ^ (ulong)length;
            int n = fs.Read(buf);
            for (int i = 0; i < n; i++) hash = (hash ^ buf[i]) * 1099511628211UL;
            if (length > 512)
            {
                fs.Seek(-512, System.IO.SeekOrigin.End);
                n = fs.Read(buf);
                for (int i = 0; i < n; i++) hash = (hash ^ buf[i]) * 1099511628211UL;
            }
            return unchecked((long)hash);
        }

        private CancellationTokenSource? _cts;
        private long _generation;
        private ReplayAnalysisProgress _current = new(string.Empty, ReplayAnalysisStage.Idle, 0f, string.Empty, 0);

        public ReplayAnalysisProgress CurrentProgress
        {
            get { lock (_gate) return _current; }
        }

        public bool IsBusy
        {
            get
            {
                lock (_gate)
                    return _current.Stage is ReplayAnalysisStage.PreparingReplay
                        or ReplayAnalysisStage.ReconstructingTiming
                        or ReplayAnalysisStage.ComputingStatistics;
            }
        }

        public bool TryGetCachedSamples(UnifiedScoreEntry entry, out IReadOnlyList<HitErrorSample>? samples)
        {
            samples = null;
            if (entry == null) return false;
            string key = BuildCacheKey(entry);
            lock (_gate)
            {
                if (_sampleCache.TryGetValue(key, out var item))
                {
                    samples = item.Samples;
                    return true;
                }
                return false;
            }
        }

        public void CancelActive()
        {
            lock (_gate)
            {
                Interlocked.Increment(ref _generation);
                _cts?.Cancel();
                _cts?.Dispose();
                _cts = null;
                if (_current.Stage is ReplayAnalysisStage.PreparingReplay
                    or ReplayAnalysisStage.ReconstructingTiming
                    or ReplayAnalysisStage.ComputingStatistics)
                {
                    _current = _current with { Stage = ReplayAnalysisStage.Cancelled, StatusText = "Reconstrucción cancelada." };
                }
            }
        }

        /// <summary>
        /// Inicia (o reutiliza desde caché) la reconstrucción asíncrona de un replay.
        /// </summary>
        public void StartAnalysis(UnifiedScoreEntry entry, string beatmapPath, Action<ReplayAnalysisProgress>? onCompleted = null)
        {
            if (entry == null) return;

            string cacheKey = BuildCacheKey(entry);
            lock (_gate)
            {
                if (_sampleCache.TryGetValue(cacheKey, out var cached) && entry.HasReconstruction
                    && entry.ReconstructionAlgorithmVersion == UnifiedScoreCacheDocument.CurrentAlgorithmVersion)
                {
                    _current = new ReplayAnalysisProgress(
                        entry.StableId,
                        ReplayAnalysisStage.Completed,
                        1f,
                        $"Reutilizado desde caché ({cached.Samples.Count:N0} juicios · datos originales intactos).",
                        0,
                        cached.Samples);
                    onCompleted?.Invoke(_current);
                    return;
                }

                // Evitar lanzar trabajo duplicado sobre el mismo replay si ya está en curso
                if (_current.EntryStableId == entry.StableId && IsBusy)
                    return;

                _cts?.Cancel();
                _cts?.Dispose();
                _cts = new CancellationTokenSource();
            }

            long myGen = Interlocked.Increment(ref _generation);
            CancellationToken ct;
            lock (_gate)
            {
                ct = _cts!.Token;
                _current = new ReplayAnalysisProgress(entry.StableId, ReplayAnalysisStage.PreparingReplay, 0f, "Preparando beatmap y replay...", 0);
            }

            _ = Task.Factory.StartNew(() =>
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    ct.ThrowIfCancellationRequested();
                    var map = BeatmapParser.Parse(beatmapPath);
                    ct.ThrowIfCancellationRequested();

                    Publish(myGen, new ReplayAnalysisProgress(entry.StableId, ReplayAnalysisStage.ReconstructingTiming, 0.05f, "Reconstruyendo timing...", sw.Elapsed.TotalMilliseconds));

                    bool ok = UnifiedScoreLibraryService.Instance.TryReconstructTimingMetrics(
                        entry,
                        map,
                        out var rec,
                        out string? err,
                        ct,
                        p => Publish(myGen, new ReplayAnalysisProgress(
                            entry.StableId,
                            ReplayAnalysisStage.ReconstructingTiming,
                            0.05f + p * 0.85f,
                            $"Reconstruyendo timing... {(int)(p * 100f)}%",
                            sw.Elapsed.TotalMilliseconds)));

                    ct.ThrowIfCancellationRequested();

                    if (!ok || rec == null)
                    {
                        var fail = new ReplayAnalysisProgress(entry.StableId, ReplayAnalysisStage.Failed, 0f, err ?? "No se pudo reconstruir el replay.", sw.Elapsed.TotalMilliseconds, null, err);
                        Publish(myGen, fail);
                        onCompleted?.Invoke(fail);
                        return;
                    }

                    Publish(myGen, new ReplayAnalysisProgress(entry.StableId, ReplayAnalysisStage.ComputingStatistics, 0.95f, "Calculando estadísticas...", sw.Elapsed.TotalMilliseconds));

                    var frozenSamples = new List<HitErrorSample>(rec.Samples);
                    sw.Stop();

                    if (Volatile.Read(ref _generation) != myGen)
                        return; // Resultado obsoleto (el usuario cambió de mapa o canceló)

                    lock (_gate)
                    {
                        long estBytes = (long)frozenSamples.Count * BytesPerSampleEstimate;
                        if (_sampleCache.TryGetValue(cacheKey, out var prev))
                            _cachedBytesTotal -= prev.EstBytes;
                        else
                            _cacheOrder.Enqueue(cacheKey);

                        _sampleCache[cacheKey] = (frozenSamples, estBytes);
                        _cachedBytesTotal += estBytes;

                        while ((_cacheOrder.Count > MaxCachedReplays || _cachedBytesTotal > MaxCachedBytes) && _cacheOrder.Count > 1)
                        {
                            string oldest = _cacheOrder.Dequeue();
                            if (_sampleCache.Remove(oldest, out var evicted))
                                _cachedBytesTotal -= evicted.EstBytes;
                        }
                        _current = new ReplayAnalysisProgress(
                            entry.StableId,
                            ReplayAnalysisStage.Completed,
                            1f,
                            $"Reconstruido: {frozenSamples.Count:N0} juicios en {sw.Elapsed.TotalMilliseconds:F0} ms (original intacto).",
                            sw.Elapsed.TotalMilliseconds,
                            frozenSamples);
                    }

                    onCompleted?.Invoke(CurrentProgress);
                }
                catch (OperationCanceledException)
                {
                    Publish(myGen, new ReplayAnalysisProgress(entry.StableId, ReplayAnalysisStage.Cancelled, 0f, "Reconstrucción cancelada.", sw.Elapsed.TotalMilliseconds));
                }
                catch (Exception ex)
                {
                    var fail = new ReplayAnalysisProgress(entry.StableId, ReplayAnalysisStage.Failed, 0f, $"Error al reconstruir: {ex.Message}", sw.Elapsed.TotalMilliseconds, null, ex.Message);
                    Publish(myGen, fail);
                    onCompleted?.Invoke(fail);
                }
            }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private void Publish(long gen, ReplayAnalysisProgress progress)
        {
            if (Volatile.Read(ref _generation) != gen) return;
            lock (_gate)
            {
                if (Volatile.Read(ref _generation) == gen)
                    _current = progress;
            }
        }

        public void Dispose()
        {
            CancelActive();
        }
    }
}
