#nullable enable

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Nullscent.UI;

// Owned by Game1, not by the transient song-selection screen.
internal sealed class BeatmapLibraryIndex
{
    private CancellationTokenSource? _scanCancellation;
    private Task<List<BeatmapSet>>? _scan;
    private string? _local;
    private string? _external;

    public Task<List<BeatmapSet>> Load(string local, string? external)
    {
        if (_scan != null && !_scan.IsFaulted && _local == local && _external == external)
            return _scan;
        Invalidate();
        _local = local;
        _external = external;
        _scanCancellation = new CancellationTokenSource();
        return _scan = BeatmapScanner.ScanLibrariesAsync(local, external, cancellation: _scanCancellation.Token);
    }

    public void Invalidate()
    {
        if (_scan is { IsCompleted: false } scan)
            _ = scan.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        _scanCancellation?.Cancel();
        _scanCancellation?.Dispose();
        _scanCancellation = null;
        _scan = null;
    }
}
