#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Nullscent.Core.PlayerData
{
    public interface IPlayerHistoryStore : IDisposable
    {
        int PendingCount { get; }
        event Action<PlayAttemptRecord>? AttemptPersisted;
        bool EnqueueAttempt(PlayAttemptRecord record);
        void Flush(int timeoutMs = 5000);
        List<PlayAttemptRecord> ReadAll(out PlayerHistoryReadReport report);
        Dictionary<string, BeatmapPracticeAggregate> BuildBeatmapIndex();
    }

    /// <summary>
    /// Almacén JSONL append-only no bloqueante para el historial completo de intentos del jugador (Fase 2).
    /// - Cero escrituras bloqueantes durante gameplay: EnqueueAttempt encola en O(1) hacia un escritor en segundo plano.
    /// - Deduplicación por AttemptId en memoria y al leer (garantiza escritura exactamente una vez).
    /// - Bloqueo multiproceso (.lock) con reintentos acotados.
    /// - Tolerante a líneas truncadas/corruptas tras crashes (descarta solo la línea dañada).
    /// - Versionado de esquema con hook de migración no destructiva.
    /// </summary>
    public sealed class JsonlPlayerHistoryStore : IPlayerHistoryStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = false
        };

        private readonly string _filePath;
        private readonly string _lockPath;
        private readonly object _dedupGate = new();
        private readonly HashSet<Guid> _enqueuedIds = new();
        private readonly BlockingCollection<PlayAttemptRecord> _queue = new(boundedCapacity: 512);
        private readonly ManualResetEventSlim _idleSignal = new(initialState: true);
        private readonly Task _writerTask;
        private int _pendingCount;
        private long _writeFailureCount;
        private string? _lastWriteError;
        private bool _disposed;

        public string FilePath => _filePath;
        public int PendingCount => Math.Max(0, Volatile.Read(ref _pendingCount));
        public long WriteFailureCount => Interlocked.Read(ref _writeFailureCount);
        public string? LastWriteError => Volatile.Read(ref _lastWriteError);
        public event Action<string, Exception>? WriteFailed;
        public event Action<PlayAttemptRecord>? AttemptPersisted;

        public JsonlPlayerHistoryStore(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("File path must not be empty.", nameof(filePath));

            _filePath = filePath;
            _lockPath = filePath + ".lock";
            _writerTask = Task.Factory.StartNew(
                WriterLoop,
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }

        public bool EnqueueAttempt(PlayAttemptRecord record)
        {
            if (_disposed || !PlayerAttemptPolicy.ShouldRecord(record))
                return false;

            lock (_dedupGate)
            {
                if (!_enqueuedIds.Add(record.AttemptId))
                    return false;
            }

            if (record.SchemaVersion <= 0)
                record.SchemaVersion = PlayAttemptRecord.CurrentSchemaVersion;

            Interlocked.Increment(ref _pendingCount);
            _idleSignal.Reset();
            try
            {
                if (!_queue.TryAdd(record))
                {
                    // Cola saturada: degradar a espera acotada sin perder el registro
                    if (!_queue.TryAdd(record, 500))
                    {
                        DecrementPending();
                        return false;
                    }
                }
                return true;
            }
            catch (InvalidOperationException)
            {
                DecrementPending();
                return false;
            }
        }

        public void Flush(int timeoutMs = 5000)
        {
            if (_disposed)
                return;
            _idleSignal.Wait(Math.Max(0, timeoutMs));
        }

        public List<PlayAttemptRecord> ReadAll(out PlayerHistoryReadReport report)
        {
            var results = new List<PlayAttemptRecord>();
            int totalLines = 0;
            int corrupted = 0;
            int duplicates = 0;
            int migrated = 0;
            int futureSchema = 0;

            if (!File.Exists(_filePath))
            {
                report = default;
                return results;
            }

            var seen = new HashSet<Guid>();
            try
            {
                using var stream = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    totalLines++;
                    try
                    {
                        var rec = JsonSerializer.Deserialize<PlayAttemptRecord>(line, JsonOptions);
                        if (rec == null || rec.AttemptId == Guid.Empty)
                        {
                            corrupted++;
                            continue;
                        }

                        if (rec.SchemaVersion > PlayAttemptRecord.CurrentSchemaVersion)
                            futureSchema++;
                        else if (MigrateIfNeeded(rec))
                            migrated++;

                        if (!seen.Add(rec.AttemptId))
                        {
                            duplicates++;
                            continue;
                        }

                        results.Add(rec);
                    }
                    catch (JsonException)
                    {
                        corrupted++;
                    }
                }
            }
            catch (IOException ex)
            {
                Console.WriteLine($"[PlayerHistoryStore] Error reading history: {ex.Message}");
            }

            report = new PlayerHistoryReadReport(totalLines, results.Count, corrupted, duplicates, migrated, futureSchema);
            return results;
        }

        public Dictionary<string, BeatmapPracticeAggregate> BuildBeatmapIndex()
        {
            var records = ReadAll(out _);
            return BuildBeatmapIndex(records);
        }

        public static Dictionary<string, BeatmapPracticeAggregate> BuildBeatmapIndex(IReadOnlyList<PlayAttemptRecord> records)
        {
            var index = new Dictionary<string, BeatmapPracticeAggregate>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < records.Count; i++)
            {
                var r = records[i];
                if (r.SessionKind == PlaySessionKind.Replay || r.SessionKind == PlaySessionKind.Autoplay)
                    continue;

                string key = r.BeatmapIndexKey;
                if (string.IsNullOrEmpty(key))
                    continue;

                if (!index.TryGetValue(key, out var agg))
                {
                    agg = new BeatmapPracticeAggregate { BeatmapKey = key };
                    index[key] = agg;
                }

                agg.AttemptCount++;
                agg.TotalEffectivePracticeMs += Math.Max(0.0, r.EffectivePracticeMs);
                if (r.TimestampUtc > agg.LastPlayedUtc)
                    agg.LastPlayedUtc = r.TimestampUtc;
                if (!string.IsNullOrWhiteSpace(r.ReplayFile))
                    agg.HasReplay = true;

                if (r.Outcome == Rulesets.Mania.UI.PracticeAttemptOutcome.Completed)
                {
                    agg.CompletedCount++;
                    if (PlayerAttemptPolicy.IsEligibleForNormalRankings(r.SessionKind))
                    {
                        if (r.Accuracy > agg.BestAccuracy) agg.BestAccuracy = r.Accuracy;
                        if (r.Score > agg.BestScore) agg.BestScore = r.Score;
                        if (r.UnstableRate.HasValue && (!agg.BestUnstableRate.HasValue || r.UnstableRate.Value < agg.BestUnstableRate.Value))
                            agg.BestUnstableRate = r.UnstableRate.Value;
                    }
                }
                else if (r.Outcome == Rulesets.Mania.UI.PracticeAttemptOutcome.Failed)
                {
                    agg.FailedCount++;
                }
            }
            return index;
        }

        /// <summary>
        /// Hook de migración no destructiva en lectura para versiones de esquema futuras/antiguas.
        /// </summary>
        internal static bool MigrateIfNeeded(PlayAttemptRecord record)
        {
            bool changed = false;
            if (record.SchemaVersion < PlayAttemptRecord.CurrentSchemaVersion)
            {
                record.SchemaVersion = PlayAttemptRecord.CurrentSchemaVersion;
                if (string.IsNullOrWhiteSpace(record.DataOrigin))
                    record.DataOrigin = PlayAttemptRecord.OriginLive;
                if (record.InitialRate <= 0.0)
                    record.InitialRate = 1.0;
                if (record.FinalRate <= 0.0)
                    record.FinalRate = record.InitialRate;
                changed = true;
            }
            return changed;
        }

        private void WriterLoop()
        {
            foreach (var record in _queue.GetConsumingEnumerable())
            {
                try
                {
                    AppendLineLocked(record);
                    try { AttemptPersisted?.Invoke(record); } catch { }
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref _writeFailureCount);
                    Volatile.Write(ref _lastWriteError, $"{ex.GetType().Name}: {ex.Message}");
                    lock (_dedupGate)
                        _enqueuedIds.Remove(record.AttemptId);
                    Console.WriteLine($"[PlayerHistoryStore] Failed to persist attempt {record.AttemptId}: {ex.Message}");
                    try { WriteFailed?.Invoke($"Error persistiendo intento {record.AttemptId}", ex); } catch { }
                }
                finally
                {
                    DecrementPending();
                }
            }
        }

        private void DecrementPending()
        {
            if (Interlocked.Decrement(ref _pendingCount) <= 0)
            {
                Interlocked.Exchange(ref _pendingCount, 0);
                _idleSignal.Set();
            }
        }

        private void AppendLineLocked(PlayAttemptRecord record)
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string jsonLine = JsonSerializer.Serialize(record, JsonOptions) + "\n";
            byte[] payload = Encoding.UTF8.GetBytes(jsonLine);

            // Reintento acotado ante contención multiproceso (hasta ~500 ms)
            const int maxAttempts = 10;
            Exception? lastError = null;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    using var lockStream = new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                    using var dataStream = new FileStream(_filePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
                    if (dataStream.Length > 0)
                    {
                        dataStream.Seek(-1, SeekOrigin.End);
                        int lastByte = dataStream.ReadByte();
                        if (lastByte != '\n')
                            dataStream.WriteByte((byte)'\n');
                    }
                    else
                    {
                        dataStream.Seek(0, SeekOrigin.End);
                    }
                    dataStream.Write(payload, 0, payload.Length);
                    dataStream.Flush(flushToDisk: true);
                    return;
                }
                catch (IOException ex) when (attempt + 1 < maxAttempts)
                {
                    lastError = ex;
                    Thread.Sleep(50);
                }
            }
            if (lastError != null)
                throw lastError;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _queue.CompleteAdding();
            try { _writerTask.Wait(5000); } catch { }
            _queue.Dispose();
            _idleSignal.Dispose();
        }
    }

    public static class PlayerHistoryService
    {
        private static readonly Lazy<JsonlPlayerHistoryStore> StoreInstance =
            new(() => new JsonlPlayerHistoryStore(NullscentPaths.Current.PlayerHistoryFilePath));

        public static IPlayerHistoryStore Instance => StoreInstance.Value;

        public static bool RecordAttempt(PlayAttemptRecord record) => StoreInstance.Value.EnqueueAttempt(record);

        public static void FlushAndDispose()
        {
            if (StoreInstance.IsValueCreated)
            {
                StoreInstance.Value.Flush(3000);
                StoreInstance.Value.Dispose();
            }
        }
    }
}
