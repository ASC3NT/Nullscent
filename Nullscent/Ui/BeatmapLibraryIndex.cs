#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Nullscent.UI;

// Owned by Game1, not by the transient song-selection screen.
internal sealed class BeatmapLibraryIndex
{
    private readonly string? _cachePath;
    private readonly BeatmapScanActivity _activity = new();
    private readonly object _publication = new();
    private CancellationTokenSource? _scanCancellation;
    private Task<List<BeatmapSet>>? _scan;
    private string? _local;
    private string? _external;
    private string? _database;
    private bool _forceNextDiskScan;
    private List<BeatmapSet>? _snapshot;
    private BeatmapScanProgress _progress = new(BeatmapScanPhase.Discovering, 0, 0, TimeSpan.Zero, null);
    private bool _backgroundWarningShown;
    private bool _manualRefresh;
    private string? _summary;
    public string? Summary => Volatile.Read(ref _summary) ?? (_scan?.IsFaulted == true ? "Biblioteca no disponible" : null);
    public bool ShowIndexingProgress => IsRunning && !_manualRefresh;
    public void SetRatingsPaused(bool paused) => _activity.SetRatingsPaused(paused);

    public BeatmapLibraryIndex(string? cachePath = null) => _cachePath = cachePath;

    public BeatmapScanProgress Progress => Volatile.Read(ref _progress);
    public List<BeatmapSet>? Snapshot => Volatile.Read(ref _snapshot);
    internal bool IsWorking => _activity.IsWorking;
    public bool IsRunning => _scan is { IsCompleted: false };
    public bool HasCompleteSnapshot => _scan is { IsCompletedSuccessfully: true };

    public bool TakeBackgroundWarning()
    {
        if (_backgroundWarningShown || !ShowIndexingProgress || Progress.Elapsed < TimeSpan.FromSeconds(2))
            return false;
        _backgroundWarningShown = true;
        return true;
    }

    public Task Pause() => _activity.Pause();
    public void Resume() => _activity.Resume();
    public void Prioritize(string? path) => Volatile.Write(ref _activity.PriorityPath, path);

    public Task<List<BeatmapSet>> Load(string local, string? external, string? database = null)
    {
        bool sameLibrary = _local == local && _external == external && _database == database;
        if (sameLibrary && !_forceNextDiskScan && _scan != null && !_scan.IsFaulted && !_scan.IsCanceled)
            return _scan;

        bool forceRescan = _forceNextDiskScan;
        StopScan(keepSnapshot: sameLibrary && forceRescan);
        _manualRefresh = forceRescan && Snapshot != null;
        _forceNextDiskScan = false;
        _local = local;
        _external = external;
        _database = database;
        _scanCancellation = new CancellationTokenSource();
        var cancellation = _scanCancellation.Token;
        Volatile.Write(ref _progress, new BeatmapScanProgress(BeatmapScanPhase.Discovering, 0, 0, TimeSpan.Zero, null));
        return _scan = BeatmapScanner.ScanLibrariesAsync(local, external,
            cancellation: cancellation, forceRescan: forceRescan,
            detailedProgress: progress =>
            {
                lock (_publication)
                    if (!cancellation.IsCancellationRequested)
                        Volatile.Write(ref _progress, progress);
            },
            cachePath: _cachePath ?? BeatmapLibraryCache.ForLibrary(external),
            stableDatabase: database, activity: _activity, publish: sets =>
            {
                int maps = 0;
                foreach (var set in sets) maps += set.Difficulties.Count;
                string summary = $"{maps:N0} {(maps == 1 ? "mapa" : "mapas")}  ·  {sets.Count:N0} {(sets.Count == 1 ? "conjunto" : "conjuntos")}";
                lock (_publication)
                {
                    if (cancellation.IsCancellationRequested) return;
                    Volatile.Write(ref _summary, summary);
                    Volatile.Write(ref _snapshot, sets);
                }
            });
    }

    // Manual refreshes join a running scan. Imports must still discover files that
    // arrived after their directory was visited, even if a scan is already active.
    public bool RequestRefresh(bool imported = false)
    {
        if (!imported && (IsRunning || _forceNextDiskScan)) return false;
        _forceNextDiskScan = true;
        return true;
    }

    public void Invalidate()
    {
        _forceNextDiskScan = false;
        StopScan(keepSnapshot: false);
    }

    private void StopScan(bool keepSnapshot)
    {
        if (_scan is { } scan)
            _ = scan.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        lock (_publication)
        {
            _scanCancellation?.Cancel();
            if (!keepSnapshot)
            {
                Volatile.Write(ref _summary, null);
                Volatile.Write(ref _snapshot, null);
            }
        }
        _scanCancellation?.Dispose();
        _scanCancellation = null;
        _scan = null;
        _backgroundWarningShown = false;
        Prioritize(null);
    }
}
