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
    private CancellationTokenSource? _scanCancellation;
    private Task<List<BeatmapSet>>? _scan;
    private string? _local;
    private string? _external;
    private bool _forceNextDiskScan;
    private BeatmapScanProgress _progress = new(BeatmapScanPhase.Discovering, 0, 0, TimeSpan.Zero, null);

    public BeatmapLibraryIndex(string? cachePath = null)
    {
        _cachePath = cachePath;
    }

    public BeatmapScanProgress Progress => Volatile.Read(ref _progress);

    public Task<List<BeatmapSet>> Load(string local, string? external)
    {
        if (_scan != null && !_scan.IsFaulted && _local == local && _external == external)
            return _scan;
        bool forceRescan = _forceNextDiskScan;
        Invalidate(rescanDisk: false);
        _local = local;
        _external = external;
        _scanCancellation = new CancellationTokenSource();
        Volatile.Write(ref _progress, new BeatmapScanProgress(BeatmapScanPhase.Discovering, 0, 0, TimeSpan.Zero, null));
        return _scan = LoadAsync(local, external, forceRescan, _scanCancellation.Token);
    }

    private async Task<List<BeatmapSet>> LoadAsync(string local, string? external, bool forceRescan, CancellationToken cancellation)
    {
        try
        {
            var result = await BeatmapScanner.ScanLibrariesAsync(local, external,
                cancellation: cancellation,
                detailedProgress: progress => Volatile.Write(ref _progress, progress),
                forceRescan: forceRescan,
                cachePath: _cachePath ?? BeatmapLibraryCache.DefaultPath);
            var last = Progress;
            Volatile.Write(ref _progress, last with
            {
                Phase = BeatmapScanPhase.Complete,
                Current = last.Total,
                EstimatedRemaining = TimeSpan.Zero
            });
            return result;
        }
        catch
        {
            var last = Progress;
            Volatile.Write(ref _progress, last with { Phase = BeatmapScanPhase.Complete });
            throw;
        }
    }

    public void Invalidate(bool rescanDisk = true)
    {
        if (_scan is { IsCompleted: false } scan)
            _ = scan.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        _scanCancellation?.Cancel();
        _scanCancellation?.Dispose();
        _scanCancellation = null;
        _scan = null;
        if (rescanDisk)
            _forceNextDiskScan = true;
    }
}
