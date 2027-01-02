#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Nullscent.Core.Analytics
{
    /// <summary>
    /// Almacén append-only versionado (v1) para CompactTimingSnapshot en caché local.
    /// Permite recuperar histogramas, heatmaps y desglose Tap/LN tras reiniciar Nullscent sin bloquear gameplay.
    /// </summary>
    public sealed class CompactTimingSnapshotStore : IDisposable
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
        private readonly string _filePath;
        private readonly BlockingCollection<CompactTimingSnapshot> _queue = new(boundedCapacity: 128);
        private readonly ManualResetEventSlim _idle = new(initialState: true);
        private readonly Task _writerTask;
        private int _pending;
        private bool _disposed;

        public string FilePath => _filePath;
        public int PendingCount => Math.Max(0, Volatile.Read(ref _pending));

        public CompactTimingSnapshotStore(string filePath)
        {
            _filePath = filePath;
            _writerTask = Task.Factory.StartNew(WriterLoop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public bool Enqueue(CompactTimingSnapshot snapshot)
        {
            if (_disposed || snapshot.AttemptId == Guid.Empty) return false;
            Interlocked.Increment(ref _pending);
            _idle.Reset();
            try
            {
                if (_queue.TryAdd(snapshot)) return true;
                DecrementPending();
                return false;
            }
            catch
            {
                DecrementPending();
                return false;
            }
        }

        public void Flush(int timeoutMs = 3000)
        {
            if (!_disposed) _idle.Wait(Math.Max(0, timeoutMs));
        }

        public Dictionary<Guid, CompactTimingSnapshot> ReadIndex()
        {
            var map = new Dictionary<Guid, CompactTimingSnapshot>();
            if (PendingCount > 0) Flush(500);
            if (!File.Exists(_filePath)) return map;

            try
            {
                using var fs = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs, Encoding.UTF8);
                string? line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var snap = JsonSerializer.Deserialize<CompactTimingSnapshot>(line, JsonOptions);
                        if (snap != null && snap.AttemptId != Guid.Empty && snap.SchemaVersion <= CompactTimingSnapshot.CurrentSchemaVersion)
                            map[snap.AttemptId] = snap;
                    }
                    catch { /* Ignorar línea truncada/corrupta */ }
                }
            }
            catch { }

            return map;
        }

        public CompactTimingSnapshot? FindLatest(Guid? attemptId, string? beatmapIndexKey = null)
        {
            var all = ReadIndex();
            if (attemptId.HasValue && all.TryGetValue(attemptId.Value, out var exact))
                return exact;

            CompactTimingSnapshot? latest = null;
            foreach (var snap in all.Values)
            {
                if (!string.IsNullOrWhiteSpace(beatmapIndexKey) &&
                    !string.Equals(snap.BeatmapIndexKey, beatmapIndexKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (latest == null || snap.TimestampUtc > latest.TimestampUtc)
                    latest = snap;
            }
            return latest;
        }

        private void WriterLoop()
        {
            foreach (var snap in _queue.GetConsumingEnumerable())
            {
                try
                {
                    string? dir = Path.GetDirectoryName(_filePath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    string line = JsonSerializer.Serialize(snap, JsonOptions) + "\n";
                    byte[] bytes = Encoding.UTF8.GetBytes(line);
                    using var fs = new FileStream(_filePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
                    if (fs.Length > 0)
                    {
                        fs.Seek(-1, SeekOrigin.End);
                        if (fs.ReadByte() != '\n') fs.WriteByte((byte)'\n');
                    }
                    else
                    {
                        fs.Seek(0, SeekOrigin.End);
                    }
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[CompactTimingSnapshotStore] Persist warning: {ex.Message}");
                }
                finally
                {
                    DecrementPending();
                }
            }
        }

        private void DecrementPending()
        {
            if (Interlocked.Decrement(ref _pending) <= 0)
            {
                Interlocked.Exchange(ref _pending, 0);
                _idle.Set();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _queue.CompleteAdding();
            try { _writerTask.Wait(3000); } catch { }
            _queue.Dispose();
            _idle.Dispose();
        }
    }

    public static class TimingSnapshotService
    {
        private static readonly Lazy<CompactTimingSnapshotStore> StoreInstance = new(() =>
            new CompactTimingSnapshotStore(Path.Combine(NullscentPaths.Current.CacheDirectory, "Analytics", "timing_snapshots_v1.jsonl")));

        public static CompactTimingSnapshotStore Instance => StoreInstance.Value;

        public static void FlushAndDispose()
        {
            if (StoreInstance.IsValueCreated)
            {
                StoreInstance.Value.Flush(2000);
                StoreInstance.Value.Dispose();
            }
        }
    }
}
