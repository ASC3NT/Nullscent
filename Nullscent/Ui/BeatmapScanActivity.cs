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
    private bool _running;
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
            while (_paused)
            {
                cancellation.ThrowIfCancellationRequested();
                Monitor.Wait(_gate, 50);
            }
            cancellation.ThrowIfCancellationRequested();
        }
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
            while (_paused || _running)
            {
                cancellation.ThrowIfCancellationRequested();
                Monitor.Wait(_gate, 50);
            }
            cancellation.ThrowIfCancellationRequested();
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

