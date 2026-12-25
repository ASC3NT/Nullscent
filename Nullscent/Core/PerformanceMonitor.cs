#nullable enable

using System;
using System.Diagnostics;

namespace Nullscent.Core
{
    /// <summary>
    /// Immutable snapshot of real frame timing, percentile stability, Update/Draw/Present breakdown,
    /// and GC collection telemetry over the rolling sample window.
    /// </summary>
    public readonly record struct PerformanceSnapshot(
        int SampleCount,
        double DisplayedFps,
        double DisplayedFrameTimeMs,
        double AverageFrameTimeMs,
        double MedianFrameTimeMs,
        double P95FrameTimeMs,
        double P99FrameTimeMs,
        double OnePercentLowFps,
        double MaxFrameTimeMs,
        double JitterStdDevMs,
        int SpikeCount,
        double AvgUpdateMs,
        double P99UpdateMs,
        double AvgDrawMs,
        double P99DrawMs,
        double AvgPresentMs,
        double P99PresentMs,
        int WindowGcGen0,
        int WindowGcGen1,
        int WindowGcGen2,
        bool LastSpikeHadGc,
        double TargetFps,
        bool HighlightActive);

    public readonly record struct FrameSample(
        double FrameMs,
        double UpdateMs,
        double DrawMs,
        double PresentMs,
        bool HadGc,
        bool IsSpike);

    // Keep only counters and the worst sample. No logging or allocation in the render loop.
    internal sealed class MenuFrameSummary
    {
        internal int Frames, Above16, Above33, WithGc, WithBackgroundWork;
        internal FrameSample Worst;
        private bool _busyAtPeak;
        private double _limitAtPeak;

        internal void Add(FrameSample sample, bool busy, double limit)
        {
            Frames++;
            if (sample.FrameMs > 16)
            {
                Above16++;
                if (sample.FrameMs > 33) Above33++;
                if (sample.HadGc) WithGc++;
                if (busy) WithBackgroundWork++;
            }
            if (sample.FrameMs <= Worst.FrameMs) return;
            Worst = sample;
            _busyAtPeak = busy;
            _limitAtPeak = limit;
        }

        internal void Report(string screen)
        {
            if (Frames == 0) return;
            Console.WriteLine($"[Perf] {screen} foreground frames={Frames} >16ms={Above16} >33ms={Above33} " +
                $"over16WithGC={WithGc} over16WithLibraryWork={WithBackgroundWork} worst={Worst.FrameMs:F2}ms " +
                $"update={Worst.UpdateMs:F2} draw={Worst.DrawMs:F2} present={Worst.PresentMs:F2} " +
                $"gc={Worst.HadGc} library={_busyAtPeak} limit={_limitAtPeak:F1}");
        }
    }

    /// <summary>
    /// Low-overhead, zero-per-frame-allocation performance monitor inspired by osu!lazer's FPSCounter
    /// and adapted to MonoGame's sequential Update -> Draw -> EndDraw(Present) loop.
    /// Measures real Stopwatch durations (never estimates) and computes rolling percentiles (P50/P95/P99),
    /// 1% Low FPS, jitter (StdDev), stutter spikes, and GC correlations.
    /// </summary>
    public sealed class PerformanceMonitor
    {
        public const int DefaultWindowSize = 240;
        public const double SpikeThresholdMs = 20.0;
        public const double SuspendedIgnoreThresholdMs = 10_000.0;
        private const double DampTimeMs = 100.0;
        private const double HighlightHoldMs = 2000.0;
        private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

        private readonly int _capacity;
        private readonly FrameSample[] _ring;
        private readonly double[] _sortScratch;

        private int _writeIndex;
        private int _count;

        private bool _hasLastFrameTick;
        private long _lastFrameEndTicks;

        // Pending per-frame stage measurements accumulated across Update -> Draw -> EndDraw
        private double _pendingUpdateMs;
        private double _pendingDrawMs;
        private double _pendingPresentMs;

        // Spike-aware damped display state (mirrors osu!lazer's FPSCounter smoothing)
        private double _displayedFps;
        private double _displayedFrameTimeMs;
        private double _highlightRemainingMs;
        private bool _lastSpikeHadGc;

        // GC collection tracking
        private int _prevGen0;
        private int _prevGen1;
        private int _prevGen2;
        private readonly int[] _ringGc0;
        private readonly int[] _ringGc1;
        private readonly int[] _ringGc2;

        public int Capacity => _capacity;
        public int SampleCount => _count;

        public PerformanceMonitor(int windowSize = DefaultWindowSize)
        {
            _capacity = Math.Clamp(windowSize, 16, 1024);
            _ring = new FrameSample[_capacity];
            _sortScratch = new double[_capacity];
            _ringGc0 = new int[_capacity];
            _ringGc1 = new int[_capacity];
            _ringGc2 = new int[_capacity];
            _prevGen0 = GC.CollectionCount(0);
            _prevGen1 = GC.CollectionCount(1);
            _prevGen2 = GC.CollectionCount(2);
        }

        public void RecordUpdateTicks(long elapsedTicks)
        {
            if (elapsedTicks > 0)
                _pendingUpdateMs += elapsedTicks * TicksToMs;
        }

        public void RecordDrawTicks(long elapsedTicks)
        {
            if (elapsedTicks > 0)
                _pendingDrawMs += elapsedTicks * TicksToMs;
        }

        public void RecordPresentTicks(long elapsedTicks, double targetFps)
        {
            long nowTicks = Stopwatch.GetTimestamp();
            double presentMs = elapsedTicks > 0 ? elapsedTicks * TicksToMs : 0.0;
            _pendingPresentMs += presentMs;

            if (!_hasLastFrameTick)
            {
                _hasLastFrameTick = true;
                _lastFrameEndTicks = nowTicks;
                _pendingUpdateMs = 0;
                _pendingDrawMs = 0;
                _pendingPresentMs = 0;
                return;
            }

            double frameMs = (nowTicks - _lastFrameEndTicks) * TicksToMs;
            _lastFrameEndTicks = nowTicks;

            int g0 = GC.CollectionCount(0);
            int g1 = GC.CollectionCount(1);
            int g2 = GC.CollectionCount(2);
            int dg0 = Math.Max(0, g0 - _prevGen0);
            int dg1 = Math.Max(0, g1 - _prevGen1);
            int dg2 = Math.Max(0, g2 - _prevGen2);
            _prevGen0 = g0;
            _prevGen1 = g1;
            _prevGen2 = g2;

            CommitFrame(frameMs, _pendingUpdateMs, _pendingDrawMs, _pendingPresentMs, dg0, dg1, dg2, targetFps);
            _pendingUpdateMs = 0;
            _pendingDrawMs = 0;
            _pendingPresentMs = 0;
        }

        /// <summary>
        /// Deterministic entry point for recording a complete frame sample (also used by unit tests).
        /// </summary>
        internal void CommitFrame(
            double frameMs,
            double updateMs,
            double drawMs,
            double presentMs,
            int deltaGen0,
            int deltaGen1,
            int deltaGen2,
            double targetFps)
        {
            // Ignore suspended/debugger pauses (> 10s), matching osu!lazer FPSCounter.cs:175
            if (!double.IsFinite(frameMs) || frameMs <= 0.0 || frameMs > SuspendedIgnoreThresholdMs)
                return;

            double safeTarget = double.IsFinite(targetFps) && targetFps > 0 ? targetFps : 60.0;
            bool hadGc = deltaGen0 > 0 || deltaGen1 > 0 || deltaGen2 > 0;
            bool isSpike = frameMs > SpikeThresholdMs;

            _ring[_writeIndex] = new FrameSample(
                frameMs,
                Math.Max(0.0, updateMs),
                Math.Max(0.0, drawMs),
                Math.Max(0.0, presentMs),
                hadGc,
                isSpike);
            _ringGc0[_writeIndex] = Math.Max(0, deltaGen0);
            _ringGc1[_writeIndex] = Math.Max(0, deltaGen1);
            _ringGc2[_writeIndex] = Math.Max(0, deltaGen2);

            _writeIndex = (_writeIndex + 1) % _capacity;
            if (_count < _capacity) _count++;

            double instantFps = 1000.0 / frameMs;

            if (_count == 1)
            {
                _displayedFrameTimeMs = frameMs;
                _displayedFps = instantFps;
            }
            else
            {
                // Spike-aware continuous exponential damping (mirrors osu!lazer FPSCounter.cs:184-196):
                // Bypass damping immediately on stutter spikes so they are never averaged away.
                bool hasFrameSpike = _displayedFrameTimeMs < SpikeThresholdMs && frameMs > SpikeThresholdMs;
                bool hasFpsSpike = _displayedFps > (1000.0 / SpikeThresholdMs) && frameMs > SpikeThresholdMs;

                _displayedFrameTimeMs = hasFrameSpike
                    ? frameMs
                    : DampContinuously(_displayedFrameTimeMs, frameMs, DampTimeMs, frameMs);

                _displayedFps = hasFpsSpike
                    ? instantFps
                    : DampContinuously(_displayedFps, instantFps, DampTimeMs, frameMs);
            }

            if (isSpike)
            {
                _lastSpikeHadGc = hadGc;
                _highlightRemainingMs = HighlightHoldMs;
            }
            else if (_displayedFps < safeTarget * 0.8)
            {
                _highlightRemainingMs = HighlightHoldMs;
            }
            else if (_highlightRemainingMs > 0)
            {
                _highlightRemainingMs = Math.Max(0.0, _highlightRemainingMs - frameMs);
            }
        }

        public PerformanceSnapshot ComputeSnapshot(double targetFps)
        {
            double safeTarget = double.IsFinite(targetFps) && targetFps > 0 ? targetFps : 60.0;
            if (_count == 0)
            {
                return new PerformanceSnapshot(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false, safeTarget, false);
            }

            double sumFrame = 0, sumUpdate = 0, sumDraw = 0, sumPresent = 0;
            double maxFrame = 0;
            int gc0 = 0, gc1 = 0, gc2 = 0;

            for (int i = 0; i < _count; i++)
            {
                var s = _ring[i];
                _sortScratch[i] = s.FrameMs;
                sumFrame += s.FrameMs;
                sumUpdate += s.UpdateMs;
                sumDraw += s.DrawMs;
                sumPresent += s.PresentMs;
                if (s.FrameMs > maxFrame) maxFrame = s.FrameMs;
                gc0 += _ringGc0[i];
                gc1 += _ringGc1[i];
                gc2 += _ringGc2[i];
            }

            Array.Sort(_sortScratch, 0, _count);
            double avgFrame = sumFrame / _count;
            double p50 = PercentileSorted(_sortScratch, _count, 0.50);
            double p95 = PercentileSorted(_sortScratch, _count, 0.95);
            double p99 = PercentileSorted(_sortScratch, _count, 0.99);
            double onePercentLow = p99 > 0.0001 ? 1000.0 / p99 : 0.0;

            // Jitter (sample standard deviation of frametimes) and relative/absolute spike count
            double sumSq = 0;
            double dynamicSpikeFloor = Math.Max(12.0, p50 * 2.0);
            int spikes = 0;
            for (int i = 0; i < _count; i++)
            {
                double diff = _ring[i].FrameMs - avgFrame;
                sumSq += diff * diff;
                if (_ring[i].FrameMs > SpikeThresholdMs || _ring[i].FrameMs > dynamicSpikeFloor)
                    spikes++;
            }
            double jitter = _count > 1 ? Math.Sqrt(sumSq / (_count - 1)) : 0.0;

            double p99Update = ComputeStageP99(stage: 0);
            double p99Draw = ComputeStageP99(stage: 1);
            double p99Present = ComputeStageP99(stage: 2);

            return new PerformanceSnapshot(
                SampleCount: _count,
                DisplayedFps: _displayedFps,
                DisplayedFrameTimeMs: _displayedFrameTimeMs,
                AverageFrameTimeMs: avgFrame,
                MedianFrameTimeMs: p50,
                P95FrameTimeMs: p95,
                P99FrameTimeMs: p99,
                OnePercentLowFps: onePercentLow,
                MaxFrameTimeMs: maxFrame,
                JitterStdDevMs: jitter,
                SpikeCount: spikes,
                AvgUpdateMs: sumUpdate / _count,
                P99UpdateMs: p99Update,
                AvgDrawMs: sumDraw / _count,
                P99DrawMs: p99Draw,
                AvgPresentMs: sumPresent / _count,
                P99PresentMs: p99Present,
                WindowGcGen0: gc0,
                WindowGcGen1: gc1,
                WindowGcGen2: gc2,
                LastSpikeHadGc: _lastSpikeHadGc,
                TargetFps: safeTarget,
                HighlightActive: _highlightRemainingMs > 0);
        }

        /// <summary>
        /// Reads the sample at chronological index <paramref name="indexFromOldest"/> (0 = oldest in window, SampleCount - 1 = newest).
        /// Zero allocations for rendering the live frametime sparkline.
        /// </summary>
        public FrameSample GetChronologicalSample(int indexFromOldest)
        {
            if (_count == 0) return default;
            int clamped = Math.Clamp(indexFromOldest, 0, _count - 1);
            int oldest = _count < _capacity ? 0 : _writeIndex;
            return _ring[(oldest + clamped) % _capacity];
        }

        public void Reset()
        {
            _writeIndex = 0;
            _count = 0;
            _hasLastFrameTick = false;
            _pendingUpdateMs = 0;
            _pendingDrawMs = 0;
            _pendingPresentMs = 0;
            _displayedFps = 0;
            _displayedFrameTimeMs = 0;
            _highlightRemainingMs = 0;
            _lastSpikeHadGc = false;
        }

        private double ComputeStageP99(int stage)
        {
            for (int i = 0; i < _count; i++)
            {
                _sortScratch[i] = stage switch
                {
                    0 => _ring[i].UpdateMs,
                    1 => _ring[i].DrawMs,
                    _ => _ring[i].PresentMs
                };
            }
            Array.Sort(_sortScratch, 0, _count);
            return PercentileSorted(_sortScratch, _count, 0.99);
        }

        internal static double PercentileSorted(double[] sorted, int count, double p)
        {
            if (count <= 0) return 0.0;
            if (count == 1) return sorted[0];
            double rank = Math.Clamp(p, 0.0, 1.0) * (count - 1);
            int low = (int)Math.Floor(rank);
            int high = Math.Min(count - 1, low + 1);
            double frac = rank - low;
            return sorted[low] + (sorted[high] - sorted[low]) * frac;
        }

        private static double DampContinuously(double current, double target, double halfTimeMs, double elapsedMs)
        {
            if (halfTimeMs <= 0.0 || elapsedMs <= 0.0) return target;
            double factor = 1.0 - Math.Pow(0.5, elapsedMs / halfTimeMs);
            return current + (target - current) * factor;
        }
    }
}
