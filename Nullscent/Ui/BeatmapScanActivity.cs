#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;

namespace Nullscent.UI;

// Only the current unit of work may finish after Pause; gameplay waits for it,
// not for the remaining library queue.
internal sealed class BeatmapScanActivity
{
    private readonly object _gate = new();
    private bool _paused;
    private bool _ratingsPaused;

    public void SetRatingsPaused(bool paused)
    {
        lock (_gate)
        {
            _ratingsPaused = paused;
            if (!paused) Monitor.PulseAll(_gate);
        }
    }
    private volatile bool _running;
    internal bool IsWorking => _running;
    private TaskCompletionSource<bool>? _drained;
    public string? PriorityPath;

    public Task Pause()
    {
        lock (_gate)
        {
            _paused = true;
            if (!_running)
                return Task.CompletedTask;
            return (_drained ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
    }

    public void WaitUntilReady(CancellationToken cancellation)
    {
        lock (_gate)
        {
            WaitLocked(cancellation, requireIdle: false, rating: true);
        }
    }

    // Caller owns _gate. Wake only for a state change, including invalidation
    // while paused. Unregister must not block on a callback waiting for this lock.
    private void WaitLocked(CancellationToken cancellation, bool requireIdle, bool rating = false)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!_paused && (!rating || !_ratingsPaused) && (!requireIdle || !_running)) return;
        var registration = cancellation.UnsafeRegister(static gate =>
        {
            lock (gate!) Monitor.PulseAll(gate!);
        }, _gate);
        try
        {
            while (_paused || (rating && _ratingsPaused) || (requireIdle && _running))
            {
                cancellation.ThrowIfCancellationRequested();
                Monitor.Wait(_gate);
            }
            cancellation.ThrowIfCancellationRequested();
        }
        finally { registration.Unregister(); }
    }

    public void Resume()
    {
        lock (_gate)
        {
            _paused = false;
            Monitor.PulseAll(_gate);
        }
    }

    public void Run(Action action, CancellationToken cancellation)
    {
        lock (_gate)
        {
            WaitLocked(cancellation, requireIdle: true);
            _running = true;
        }
        try { action(); }
        finally
        {
            lock (_gate)
            {
                _running = false;
                _drained?.SetResult(true);
                _drained = null;
                Monitor.PulseAll(_gate);
            }
        }
    }
}

