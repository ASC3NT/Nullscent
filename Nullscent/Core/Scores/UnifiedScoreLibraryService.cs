#nullable enable

using Nullscent.Rulesets.Mania.Replays;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Nullscent.Core.Scores
{
    /// <summary>
    /// Servicio central de Unified Score Library (Fase 9N-C / 9N-F / 9N-I).
    /// Unifica puntuaciones de Nullscent, osu!stable (scores.db), osu!lazer (.osr exportados) y replays .osr importados.
    /// - Sincronización incremental en segundo plano con FileSystemWatcher + debounce + cancelación.
    /// - Pausa total de E/S durante gameplay (SetGameplayActive(true)).
    /// - Deduplicación exacta por StableId y firma de replay (conservando partidas distintas con resultados idénticos).
    /// - Caché local versionada y recuperable (unified-scores-cache.json).
    /// </summary>
    public sealed class UnifiedScoreLibraryService : IDisposable
    {
        private static readonly Lazy<UnifiedScoreLibraryService> LazyInstance = new(() => new UnifiedScoreLibraryService());
        public static UnifiedScoreLibraryService Instance => LazyInstance.Value;

        private readonly object _gate = new();
        private readonly NullscentScoreProvider _nullscentProvider = new();
        private readonly Dictionary<string, List<UnifiedScoreEntry>> _externalByBeatmapHash = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, UnifiedScoreEntry> _externalByStableId = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, UnifiedScoreEntry> _manualImportsByStableId = new(StringComparer.OrdinalIgnoreCase);

        private FileSystemWatcher? _stableWatcher;
        private Timer? _debounceTimer;
        private CancellationTokenSource? _syncCts;
        private volatile bool _gameplayActive;
        private volatile bool _pendingSyncAfterGameplay;
        private volatile bool _isSyncing;
        private volatile bool _enabled = true;
        private bool _configuredOnce;
        private Task? _activeSyncTask;

        private string _cachePath;
        private string? _osuStableDir;
        private string? _lazerExportsDir;
        private string? _importedReplaysDir;
        private long _lastScoresDbLen = -1;
        private long _lastScoresDbTicks = -1;
        private DateTime? _lastSyncUtc;
        private string _statusMessage = "Sin sincronizar";
        private string? _lastError;
        private int _versionCounter;

        public event Action? ScoresUpdated;

        public int DataVersion => Volatile.Read(ref _versionCounter);

        public UnifiedScoreLibraryService(string? customCachePath = null)
        {
            _cachePath = customCachePath ?? Path.Combine(NullscentPaths.Current.CacheDirectory, "unified-scores-cache.json");
        }

        public void Configure(bool enabled, string? osuStableDir, string? lazerExportsDir = null, string? importedReplaysDir = null)
        {
            bool changed;
            bool firstRun;
            lock (_gate)
            {
                firstRun = !_configuredOnce;
                _configuredOnce = true;
                changed = firstRun
                    || _enabled != enabled
                    || !string.Equals(_osuStableDir, osuStableDir, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(_lazerExportsDir, lazerExportsDir, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(_importedReplaysDir, importedReplaysDir, StringComparison.OrdinalIgnoreCase);

                _enabled = enabled;
                _osuStableDir = osuStableDir;
                _lazerExportsDir = lazerExportsDir;
                _importedReplaysDir = importedReplaysDir;
            }

            if (!enabled)
            {
                StopWatcher();
                lock (_gate)
                {
                    _syncCts?.Cancel();
                    _statusMessage = "Integración externa desactivada";
                    _lastError = null;
                }
                return;
            }

            if (changed)
            {
                LoadCacheSafe();
                SetupWatcher(osuStableDir);
                bool hasExternalSource = !string.IsNullOrWhiteSpace(osuStableDir)
                    || !string.IsNullOrWhiteSpace(lazerExportsDir)
                    || !string.IsNullOrWhiteSpace(importedReplaysDir)
                    || OsuLazerScoreProvider.DetectDefaultLazerDirectory() != null;
                if (hasExternalSource)
                    RequestSync(forceFull: false);
                else
                {
                    lock (_gate)
                    {
                        _statusMessage = "Sin carpeta de osu! conectada aún";
                        _lastError = null;
                    }
                }
            }
        }

        /// <summary>Pausa toda sincronización y acceso a disco durante gameplay activo.</summary>
        public void SetGameplayActive(bool active)
        {
            _gameplayActive = active;
            if (active)
            {
                _syncCts?.Cancel();
            }
            else if (_pendingSyncAfterGameplay && _enabled)
            {
                _pendingSyncAfterGameplay = false;
                RequestSync(forceFull: false);
            }
        }

        public ScoreSyncStatus GetStatus()
        {
            lock (_gate)
            {
                int stable = 0, lazer = 0, ext = 0, matchedReplays = 0;
                foreach (var e in _externalByStableId.Values)
                {
                    if (e.Origin == ScoreOrigin.OsuStable) stable++;
                    else if (e.Origin == ScoreOrigin.OsuLazer) lazer++;
                    else if (e.Origin == ScoreOrigin.ExternalReplay) ext++;
                    if (e.HasReplay) matchedReplays++;
                }
                return new ScoreSyncStatus(_isSyncing, _lastSyncUtc, 0, stable, lazer, ext, matchedReplays, _statusMessage, _lastError);
            }
        }

        public void RequestSync(bool forceFull = false)
        {
            if (!_enabled) return;
            if (_gameplayActive)
            {
                _pendingSyncAfterGameplay = true;
                return;
            }

            CancellationTokenSource cts;
            lock (_gate)
            {
                _syncCts?.Cancel();
                _syncCts?.Dispose();
                _syncCts = new CancellationTokenSource();
                cts = _syncCts;
                _activeSyncTask = Task.Run(() => RunSyncCore(forceFull, cts.Token), cts.Token);
            }
        }

        /// <summary>Asocia manualmente un archivo .osr a una puntuación existente verificando BeatmapHash, modo y coherencia.</summary>
        public bool TryAttachManualOsr(UnifiedScoreEntry targetEntry, string osrPath, out string message)
        {
            if (!ExternalReplayScoreProvider.TryParseOsrFile(osrPath, out var parsed, out string? err) || parsed == null)
            {
                message = err ?? "El archivo .osr no es válido o no corresponde a osu!mania.";
                return false;
            }

            if (!string.IsNullOrEmpty(targetEntry.BeatmapHash) && !string.IsNullOrEmpty(parsed.BeatmapHash)
                && !string.Equals(targetEntry.BeatmapHash, parsed.BeatmapHash, StringComparison.OrdinalIgnoreCase))
            {
                message = "El replay seleccionado pertenece a otro beatmap (hash incompatible).";
                return false;
            }

            bool exactScoreMatch = parsed.OriginalScore == targetEntry.OriginalScore && parsed.MaxCombo == targetEntry.MaxCombo;

            lock (_gate)
            {
                targetEntry.ReplayPath = parsed.ReplayPath;
                targetEntry.ReplayHash = string.IsNullOrEmpty(targetEntry.ReplayHash) ? parsed.ReplayHash : targetEntry.ReplayHash;
                targetEntry.HasReplay = true;
                targetEntry.CanReconstruct = true;
                targetEntry.ReplayStatus = ReplayResolutionStatus.FoundCompatible;
                targetEntry.AnalysisLimitationNote = exactScoreMatch
                    ? "Replay .osr asociado manualmente (coincidencia exacta de puntuación y combo)."
                    : $"Replay .osr asociado manualmente del mismo mapa (aviso: el .osr registra {parsed.OriginalScore:N0} / {parsed.MaxCombo}x frente a {targetEntry.OriginalScore:N0} / {targetEntry.MaxCombo}x).";
                Interlocked.Increment(ref _versionCounter);
            }
            SaveCacheSafe();
            ScoresUpdated?.Invoke();
            message = exactScoreMatch
                ? "Replay asociado correctamente (coincidencia exacta)."
                : "Replay asociado (mismo mapa, distinta puntuación/combo; los valores originales se mantienen intactos).";
            return true;
        }

        /// <summary>Sincronización síncrona para pruebas deterministas y benchmarks.</summary>
        public void SyncNow(bool forceFull = true, CancellationToken ct = default)
        {
            RunSyncCore(forceFull, ct);
        }

        private void RunSyncCore(bool forceFull, CancellationToken ct)
        {
            if (_gameplayActive)
            {
                _pendingSyncAfterGameplay = true;
                return;
            }

            _isSyncing = true;
            try
            {
                string? stableDir;
                string? lazerDir;
                string? importedDir;
                lock (_gate)
                {
                    stableDir = _osuStableDir;
                    lazerDir = _lazerExportsDir;
                    importedDir = _importedReplaysDir;
                    _statusMessage = "Sincronizando puntuaciones externas...";
                }

                var fresh = new List<UnifiedScoreEntry>();
                bool stableChanged = forceFull;
                long dbLen = -1, dbTicks = -1;
                string? stableDbPath = !string.IsNullOrWhiteSpace(stableDir) ? Path.Combine(stableDir, "scores.db") : null;

                if (!string.IsNullOrEmpty(stableDbPath) && File.Exists(stableDbPath))
                {
                    var fi = new FileInfo(stableDbPath);
                    dbLen = fi.Length;
                    dbTicks = fi.LastWriteTimeUtc.Ticks;
                    if (!forceFull && dbLen == _lastScoresDbLen && dbTicks == _lastScoresDbTicks)
                        stableChanged = false;
                    else
                        stableChanged = true;
                }

                if (stableChanged && !string.IsNullOrEmpty(stableDbPath) && File.Exists(stableDbPath))
                {
                    var stableProvider = new OsuStableScoreProvider(() => stableDir);
                    fresh.AddRange(stableProvider.LoadScores(ct));
                }
                else
                {
                    // Reutilizar entradas de osu!stable ya cacheadas si scores.db no cambió
                    lock (_gate)
                    {
                        foreach (var e in _externalByStableId.Values)
                            if (e.Origin == ScoreOrigin.OsuStable) fresh.Add(e);
                    }
                }

                var lazerProvider = new OsuLazerScoreProvider(() => lazerDir);
                fresh.AddRange(lazerProvider.LoadScores(ct));

                var extProvider = new ExternalReplayScoreProvider(() => importedDir);
                fresh.AddRange(extProvider.LoadScores(ct));

                ct.ThrowIfCancellationRequested();

                lock (_gate)
                {
                    // Preservar reconstrucciones previas e importaciones manuales
                    var prevRecon = new Dictionary<string, UnifiedScoreEntry>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in _externalByStableId)
                        if (kv.Value.HasReconstruction) prevRecon[kv.Key] = kv.Value;

                    _externalByStableId.Clear();
                    _externalByBeatmapHash.Clear();

                    foreach (var e in fresh)
                        InsertDeduplicatedLocked(e, prevRecon);

                    foreach (var m in _manualImportsByStableId.Values)
                        InsertDeduplicatedLocked(m, prevRecon);

                    _lastScoresDbLen = dbLen;
                    _lastScoresDbTicks = dbTicks;
                    _lastSyncUtc = DateTime.UtcNow;
                    _lastError = null;
                    _statusMessage = _externalByStableId.Count > 0
                        ? $"Sincronizado: {_externalByStableId.Count} puntuaciones externas"
                        : "Conectado (sin puntuaciones externas de mania aún)";
                    Interlocked.Increment(ref _versionCounter);
                }

                SaveCacheSafe();
                ScoresUpdated?.Invoke();
            }
            catch (OperationCanceledException)
            {
                // Cancelación limpia (ej. entrada a gameplay)
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    _lastError = ex.Message;
                    _statusMessage = $"Error de sincronización: {ex.Message}";
                }
            }
            finally
            {
                _isSyncing = false;
            }
        }

        private void InsertDeduplicatedLocked(UnifiedScoreEntry entry, Dictionary<string, UnifiedScoreEntry>? prevRecon)
        {
            if (prevRecon != null && prevRecon.TryGetValue(entry.StableId, out var old) && !entry.HasReconstruction)
            {
                entry.ReconstructedScore = old.ReconstructedScore;
                entry.ReconstructedAccuracy = old.ReconstructedAccuracy;
                entry.ReconstructedUnstableRate = old.ReconstructedUnstableRate;
                entry.ReconstructedMeanOffsetMs = old.ReconstructedMeanOffsetMs;
                entry.ReconstructedMaPaRatio = old.ReconstructedMaPaRatio;
                entry.ReconstructedEarlyCount = old.ReconstructedEarlyCount;
                entry.ReconstructedLateCount = old.ReconstructedLateCount;
            }

            // Evitar duplicados si un .osr importado manualmente ya fue detectado por scores.db (mismo BeatmapHash + ReplayHash no vacío)
            if (!string.IsNullOrEmpty(entry.ReplayHash) && _externalByBeatmapHash.TryGetValue(entry.BeatmapHash, out var bucket))
            {
                for (int i = 0; i < bucket.Count; i++)
                {
                    var existing = bucket[i];
                    if (!string.IsNullOrEmpty(existing.ReplayHash)
                        && existing.ReplayHash.Equals(entry.ReplayHash, StringComparison.OrdinalIgnoreCase))
                    {
                        // Si el nuevo trae ruta de replay local y el anterior no, enriquecer reemplazando
                        if (!existing.HasReplay && entry.HasReplay)
                        {
                            _externalByStableId.Remove(existing.StableId);
                            bucket[i] = entry;
                            _externalByStableId[entry.StableId] = entry;
                        }
                        return;
                    }
                }
            }

            if (!_externalByStableId.TryAdd(entry.StableId, entry))
                return;

            string key = entry.BeatmapHash ?? string.Empty;
            if (!_externalByBeatmapHash.TryGetValue(key, out var list))
            {
                list = new List<UnifiedScoreEntry>();
                _externalByBeatmapHash[key] = list;
            }
            list.Add(entry);
        }

        /// <summary>
        /// Importa uno o varios archivos .osr manualmente (drag & drop o diálogo) sin duplicar entradas existentes.
        /// </summary>
        public (int Imported, int SkippedDuplicates, List<string> Errors) ImportOsrFiles(IEnumerable<string> paths)
        {
            int imported = 0, skipped = 0;
            var errors = new List<string>();

            foreach (string path in paths)
            {
                if (!ExternalReplayScoreProvider.TryParseOsrFile(path, out var entry, out string? err) || entry == null)
                {
                    errors.Add($"{Path.GetFileName(path)}: {err ?? "Formato inválido"}");
                    continue;
                }

                lock (_gate)
                {
                    int before = _externalByStableId.Count;
                    _manualImportsByStableId[entry.StableId] = entry;
                    InsertDeduplicatedLocked(entry, null);
                    if (_externalByStableId.Count > before) imported++;
                    else skipped++;
                }
            }

            if (imported > 0)
            {
                Interlocked.Increment(ref _versionCounter);
                SaveCacheSafe();
                ScoresUpdated?.Invoke();
            }

            return (imported, skipped, errors);
        }

        /// <summary>
        /// Consulta unificada para un beatmap específico con filtrado y ordenamiento determinista.
        /// </summary>
        public List<UnifiedScoreEntry> QueryForBeatmap(
            string beatmapPath,
            string beatmapHash,
            UnifiedScoreFilter? filter = null,
            ScoreSortField sortBy = ScoreSortField.Score,
            bool descending = true)
        {
            var combined = new List<UnifiedScoreEntry>();
            combined.AddRange(_nullscentProvider.LoadForBeatmap(beatmapPath, beatmapHash));

            if (_enabled && !string.IsNullOrWhiteSpace(beatmapHash))
            {
                string key = beatmapHash.Trim().ToLowerInvariant();
                lock (_gate)
                {
                    if (_externalByBeatmapHash.TryGetValue(key, out var extList))
                        combined.AddRange(extList);
                }
            }

            return ApplyFilterAndSort(combined, filter, sortBy, descending);
        }

        public static List<UnifiedScoreEntry> ApplyFilterAndSort(
            IReadOnlyList<UnifiedScoreEntry> source,
            UnifiedScoreFilter? filter,
            ScoreSortField sortBy,
            bool descending)
        {
            var result = new List<UnifiedScoreEntry>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                var e = source[i];
                if (filter != null)
                {
                    if (filter.Origin.HasValue && e.Origin != filter.Origin.Value) continue;
                    if (filter.ScoreSystem.HasValue && e.ScoreSystem != filter.ScoreSystem.Value) continue;
                    if (filter.Completion.HasValue && e.Completion != filter.Completion.Value) continue;
                    if (filter.OnlyWithReplay == true && !e.HasReplay) continue;
                    if (!string.IsNullOrWhiteSpace(filter.ModContains) &&
                        !e.Mods.Contains(filter.ModContains, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrWhiteSpace(filter.SearchText))
                    {
                        string q = filter.SearchText.Trim();
                        bool hit = e.Mods.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || e.Grade.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || e.OriginShortTag.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || e.ScoreSystemLabel.Contains(q, StringComparison.OrdinalIgnoreCase);
                        if (!hit) continue;
                    }
                }
                result.Add(e);
            }

            result.Sort((a, b) =>
            {
                int cmp = sortBy switch
                {
                    ScoreSortField.Score => a.OriginalScore.CompareTo(b.OriginalScore),
                    ScoreSortField.Accuracy => a.OriginalAccuracy.CompareTo(b.OriginalAccuracy),
                    ScoreSortField.Date => a.PlayedAtUtc.CompareTo(b.PlayedAtUtc),
                    ScoreSortField.MaxCombo => a.MaxCombo.CompareTo(b.MaxCombo),
                    ScoreSortField.UnstableRate => CompareNullableDouble(a.EffectiveUnstableRate, b.EffectiveUnstableRate, descending),
                    ScoreSortField.Rate => a.EffectiveRate.CompareTo(b.EffectiveRate),
                    _ => a.OriginalScore.CompareTo(b.OriginalScore)
                };
                if (cmp == 0) cmp = a.OriginalAccuracy.CompareTo(b.OriginalAccuracy);
                if (cmp == 0) cmp = a.PlayedAtUtc.CompareTo(b.PlayedAtUtc);
                return descending ? -cmp : cmp;
            });

            return result;
        }

        private static int CompareNullableDouble(double? a, double? b, bool descending)
        {
            // Puntuaciones sin UR siempre van al final independientemente del sentido
            if (!a.HasValue && !b.HasValue) return 0;
            if (!a.HasValue) return descending ? -1 : 1;
            if (!b.HasValue) return descending ? 1 : -1;
            // En UR menor es mejor cuando se ordena "mejor primero" (descending=true)
            return b.Value.CompareTo(a.Value);
        }

        /// <summary>
        /// Reconstruye métricas de timing reales desde el replay asociado usando DeterministicManiaSimulator en una sola pasada lineal O(F+N).
        /// Preserva intactos OriginalScore y OriginalAccuracy; usa los mods reales del replay (nunca inyecta NoFail 0.5x).
        /// </summary>
        internal bool TryReconstructTimingMetrics(
            UnifiedScoreEntry entry,
            Nullscent.Beatmap.Beatmap beatmap,
            out DeterministicManiaSimulator? reconstructor,
            out string? error,
            CancellationToken ct = default,
            Action<float>? onProgress = null)
        {
            reconstructor = null;
            error = null;

            if (!entry.HasReplay || string.IsNullOrEmpty(entry.ReplayPath) || !File.Exists(entry.ReplayPath))
            {
                error = entry.AnalysisLimitationNote ?? "No hay un archivo de replay disponible para reconstruir el timing.";
                return false;
            }

            try
            {
                ct.ThrowIfCancellationRequested();
                ManiaReplay replay = entry.ReplayPath.EndsWith(".osr", StringComparison.OrdinalIgnoreCase)
                    ? OsrReplayDecoder.Load(entry.ReplayPath)
                    : NsrReplayCodec.Load(entry.ReplayPath);

                if (replay.Frames == null || replay.Frames.Count == 0)
                {
                    error = "El archivo de replay no contiene frames de entrada.";
                    return false;
                }

                bool useClassic = entry.ScoreSystem is ScoreSystemKind.ScoreV1 or ScoreSystemKind.Classic;
                var ruleset = useClassic ? Nullscent.Config.ManiaGameplayRuleset.Stable : Nullscent.Config.ManiaGameplayRuleset.Lazer;
                double rate = entry.EffectiveRate > 0 ? entry.EffectiveRate : (replay.Rate > 0 ? replay.Rate : 1.0);
                var mods = BuildRealModsFromText(entry.Mods);
                bool hasMirror = mods.Exists(m => m is Nullscent.Rulesets.Mania.Mods.ManiaModMirror);
                double diffMult = mods.Exists(m => m is Nullscent.Rulesets.Mania.Mods.ManiaModHardRock)
                    ? 1.4
                    : (mods.Exists(m => m is Nullscent.Rulesets.Mania.Mods.ManiaModEasy) ? 0.5 : 1.0);

                var hitObjects = new List<Nullscent.Rulesets.Mania.Objects.ManiaHitObject>(beatmap.HitObjects.Count);
                int kc = Math.Clamp(beatmap.KeyCount, 1, 18);
                foreach (var ho in beatmap.HitObjects)
                {
                    // Mirror (MR) en osu!mania es determinista sin semilla: col = keyCount - 1 - col
                    // (en keycount impar la columna central permanece invariante).
                    int col = hasMirror ? (kc - 1 - ho.Column) : ho.Column;
                    if (ho.IsLongNote)
                        hitObjects.Add(new Nullscent.Rulesets.Mania.Objects.LongNote(ho.Time, ho.EndTime, col, beatmap.OverallDifficulty));
                    else
                        hitObjects.Add(new Nullscent.Rulesets.Mania.Objects.Note { StartTime = ho.Time, Column = col });
                }

                var rec = new DeterministicManiaSimulator(
                    hitObjects,
                    beatmap.KeyCount,
                    beatmap.OverallDifficulty,
                    beatmap.HPDrainRate,
                    healthDrainEnabled: false,
                    activeMods: mods,
                    ruleset: ruleset,
                    playbackRate: rate,
                    difficultyMultiplier: diffMult,
                    replay: replay);

                rec.SimulateLinearToEnd(ct, onProgress);

                // Calcular UR, Offset medio, Early/Late y MA:PA desde los samples reales reconstruidos
                double sum = 0;
                int count = 0, early = 0, late = 0;
                var samples = rec.Samples;
                for (int i = 0; i < samples.Count; i++)
                {
                    double off = samples[i].OffsetMs;
                    if (!double.IsFinite(off)) continue;
                    sum += off;
                    count++;
                    if (off < -0.5) early++;
                    else if (off > 0.5) late++;
                }

                double? mean = count > 0 ? sum / count : null;
                double? ur = null;
                if (count > 1 && mean.HasValue)
                {
                    double sumSq = 0;
                    for (int i = 0; i < samples.Count; i++)
                    {
                        double off = samples[i].OffsetMs;
                        if (!double.IsFinite(off)) continue;
                        double d = off - mean.Value;
                        sumSq += d * d;
                    }
                    ur = Math.Sqrt(sumSq / count) * 10.0;
                }

                var sp = rec.ScoreProcessor;
                int perfCount = sp.Statistics.TryGetValue(Nullscent.Rulesets.Mania.Judgements.HitResult.Perfect, out int pc) ? pc : 0;
                int greatCount = sp.Statistics.TryGetValue(Nullscent.Rulesets.Mania.Judgements.HitResult.Great, out int gc) ? gc : 0;
                int goodCount = sp.Statistics.TryGetValue(Nullscent.Rulesets.Mania.Judgements.HitResult.Good, out int gdc) ? gdc : 0;
                int okCount = sp.Statistics.TryGetValue(Nullscent.Rulesets.Mania.Judgements.HitResult.Ok, out int okc) ? okc : 0;
                int mehCount = sp.Statistics.TryGetValue(Nullscent.Rulesets.Mania.Judgements.HitResult.Meh, out int mc) ? mc : 0;
                int missCount = sp.Statistics.TryGetValue(Nullscent.Rulesets.Mania.Judgements.HitResult.Miss, out int msc) ? msc : 0;
                entry.ReconstructedScore = sp.Score;
                entry.ReconstructedAccuracy = sp.AccuracyPercent;
                entry.ReconstructedMaxCombo = sp.MaxCombo;
                entry.ReconstructedCountPerfect = perfCount;
                entry.ReconstructedCountGreat = greatCount;
                entry.ReconstructedCountGood = goodCount;
                entry.ReconstructedCountOk = okCount;
                entry.ReconstructedCountMeh = mehCount;
                entry.ReconstructedCountMiss = missCount;
                entry.ReconstructedUnstableRate = ur;
                entry.ReconstructedMeanOffsetMs = mean;
                entry.ReconstructedEarlyCount = early;
                entry.ReconstructedLateCount = late;
                entry.ReconstructedMaPaRatio = greatCount > 0
                    ? (double)perfCount / greatCount
                    : (perfCount > 0 ? perfCount : null);
                entry.ReconstructionAlgorithmVersion = UnifiedScoreCacheDocument.CurrentAlgorithmVersion;

                reconstructor = rec;
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException)
            {
                error = $"No se pudo reconstruir el replay: {ex.Message}";
                return false;
            }
        }

        private static List<Nullscent.Rulesets.Mania.Mods.ManiaMod> BuildRealModsFromText(string? modsText)
        {
            var list = new List<Nullscent.Rulesets.Mania.Mods.ManiaMod>();
            if (string.IsNullOrWhiteSpace(modsText) || modsText.Equals("None", StringComparison.OrdinalIgnoreCase))
                return list;
            foreach (string token in modsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (token.Equals("NF", StringComparison.OrdinalIgnoreCase)) list.Add(new Nullscent.Rulesets.Mania.Mods.ManiaModNoFail());
                else if (token.Equals("EZ", StringComparison.OrdinalIgnoreCase)) list.Add(new Nullscent.Rulesets.Mania.Mods.ManiaModEasy());
                else if (token.Equals("HR", StringComparison.OrdinalIgnoreCase)) list.Add(new Nullscent.Rulesets.Mania.Mods.ManiaModHardRock());
                else if (token.Equals("DT", StringComparison.OrdinalIgnoreCase) || token.Equals("NC", StringComparison.OrdinalIgnoreCase)) list.Add(new Nullscent.Rulesets.Mania.Mods.ManiaModDoubleTime());
                else if (token.Equals("HT", StringComparison.OrdinalIgnoreCase)) list.Add(new Nullscent.Rulesets.Mania.Mods.ManiaModHalfTime());
                else if (token.Equals("HD", StringComparison.OrdinalIgnoreCase)) list.Add(new Nullscent.Rulesets.Mania.Mods.ManiaModHidden());
                else if (token.Equals("MR", StringComparison.OrdinalIgnoreCase)) list.Add(new Nullscent.Rulesets.Mania.Mods.ManiaModMirror());
            }
            return list;
        }

        private void SetupWatcher(string? stableDir)
        {
            StopWatcher();
            if (string.IsNullOrWhiteSpace(stableDir) || !Directory.Exists(stableDir)) return;
            try
            {
                var w = new FileSystemWatcher(stableDir, "scores.db")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                    IncludeSubdirectories = false,
                    EnableRaisingEvents = true
                };
                w.Changed += OnStableScoresChanged;
                w.Created += OnStableScoresChanged;
                w.Renamed += OnStableScoresChanged;
                _stableWatcher = w;
            }
            catch
            {
                // Si el sistema de archivos no admite FileSystemWatcher (ej. unidad de red), degradar silenciosamente
            }
        }

        private void OnStableScoresChanged(object sender, FileSystemEventArgs e)
        {
            if (!_enabled) return;
            if (_gameplayActive)
            {
                _pendingSyncAfterGameplay = true;
                return;
            }
            lock (_gate)
            {
                _debounceTimer?.Dispose();
                _debounceTimer = new Timer(_ => RequestSync(forceFull: false), null, 600, Timeout.Infinite);
            }
        }

        private void StopWatcher()
        {
            lock (_gate)
            {
                _debounceTimer?.Dispose();
                _debounceTimer = null;
                if (_stableWatcher != null)
                {
                    _stableWatcher.EnableRaisingEvents = false;
                    _stableWatcher.Dispose();
                    _stableWatcher = null;
                }
            }
        }

        private void LoadCacheSafe()
        {
            try
            {
                if (!File.Exists(_cachePath)) return;
                string json = File.ReadAllText(_cachePath);
                var doc = JsonSerializer.Deserialize<UnifiedScoreCacheDocument>(json);
                if (doc == null || doc.SchemaVersion != 3 || doc.AlgorithmVersion != UnifiedScoreCacheDocument.CurrentAlgorithmVersion || doc.ExternalScores == null) return;

                lock (_gate)
                {
                    _lastScoresDbLen = doc.StableScoresDbLength;
                    _lastScoresDbTicks = doc.StableScoresDbWriteTicks;
                    _externalByStableId.Clear();
                    _externalByBeatmapHash.Clear();
                    foreach (var e in doc.ExternalScores)
                    {
                        if (e == null || string.IsNullOrEmpty(e.StableId)) continue;
                        InsertDeduplicatedLocked(e, null);
                    }
                    Interlocked.Increment(ref _versionCounter);
                }
            }
            catch
            {
                // Caché corrupta: ignorar limpiamente y reconstruir en la siguiente sincronización
            }
        }

        private void SaveCacheSafe()
        {
            try
            {
                UnifiedScoreCacheDocument doc;
                lock (_gate)
                {
                    doc = new UnifiedScoreCacheDocument
                    {
                        SchemaVersion = 3,
                        AlgorithmVersion = UnifiedScoreCacheDocument.CurrentAlgorithmVersion,
                        UpdatedAtUtc = DateTime.UtcNow,
                        StableScoresDbPath = string.Empty, // No persistir rutas personales innecesarias
                        StableScoresDbLength = _lastScoresDbLen,
                        StableScoresDbWriteTicks = _lastScoresDbTicks,
                        ExternalScores = _externalByStableId.Values.ToList()
                    };
                }

                string? dir = Path.GetDirectoryName(_cachePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = _cachePath + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    File.WriteAllText(tmp, JsonSerializer.Serialize(doc));
                    File.Move(tmp, _cachePath, overwrite: true);
                }
                finally
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                }
            }
            catch
            {
                // Nunca fallar por error al guardar caché auxiliar
            }
        }

        public void Dispose()
        {
            StopWatcher();
            lock (_gate)
            {
                _syncCts?.Cancel();
                _syncCts?.Dispose();
                _syncCts = null;
            }
        }
    }
}
