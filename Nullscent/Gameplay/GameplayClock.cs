#nullable enable

using System;
using System.Diagnostics;
using Nullscent.Audio;

namespace Nullscent.Gameplay
{
    /// <summary>
    /// Minimal audio clock abstraction so GameplayClock can be tested deterministically without BASS hardware.
    /// </summary>
    internal interface IAudioClockSource
    {
        double CurrentPositionMs { get; }
        double LengthMs { get; }
        double RateMultiplier { get; }
        bool IsPlaying { get; }
        void Play();
        void Pause();
        void Seek(double positionMs);
        void Update();
    }

    internal sealed class BassAudioClockSource : IAudioClockSource
    {
        private readonly AudioEngine _audio;
        public BassAudioClockSource(AudioEngine audio) => _audio = audio;
        public double CurrentPositionMs => _audio.CurrentPositionMs;
        public double LengthMs => _audio.LengthMs;
        public double RateMultiplier => _audio.RateMultiplier;
        public bool IsPlaying => _audio.IsPlaying;
        public void Play() => _audio.Play();
        public void Pause() => _audio.Pause();
        public void Seek(double positionMs) => _audio.Seek(positionMs);
        public void Update() => _audio.Update();
    }

    /// <summary>
    /// Interpolated master clock for Nullscent gameplay with explicit MapTime vs RealTime domains.
    /// Smoothly interpolates between BASS audio buffer updates using Stopwatch ticks, applies gradual
    /// drift convergence within 25 ms (and instant resync beyond 25 ms), and projects high-resolution
    /// input event timestamps accurately into beatmap time.
    /// </summary>
    public class GameplayClock
    {
        /// <summary>Maximum real-time drift (ms) before resyncing directly to the audio stream.</summary>
        public const double DriftResyncThresholdRealMs = 20.0;
        private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

        private readonly IAudioClockSource _source;
        private readonly Func<long> _getTicks;

        private double _currentTimeMs;
        private double _previousTimeMs;
        private double _realTimeMs;
        private double _rateMultiplier = 1.0;
        private bool _isPlaying;
        private bool _hasStartedAudio;
        private bool _allowBackwardSeek;
        private long _lastUpdateTicks;
        private bool _hasTickAnchor;

        /// <summary>Current beatmap/musical time in milliseconds (scaled by DT/HT).</summary>
        public double CurrentTime => _currentTimeMs;

        /// <summary>Explicit alias for beatmap/musical time in milliseconds.</summary>
        public double MapTimeMs => _currentTimeMs;

        /// <summary>Previous update's beatmap time in milliseconds.</summary>
        public double PreviousMapTimeMs => _previousTimeMs;

        /// <summary>Elapsed real-world time in milliseconds while playing (independent of DT/HT).</summary>
        public double RealTimeMs => _realTimeMs;

        /// <summary>Current playback rate multiplier (e.g. 1.0 NM, 1.5 DT, 0.75 HT).</summary>
        public double Rate => _rateMultiplier;

        /// <summary>Stopwatch timestamp captured on the latest Update/Seek/Start call (frame watermark).</summary>
        public long LastUpdateTicks => _lastUpdateTicks;

        public bool IsPlaying => _isPlaying;

        public double ToRealTimeDelta(double mapDeltaMs) =>
            _rateMultiplier > 0 ? mapDeltaMs / _rateMultiplier : mapDeltaMs;

        public double ToMapTimeDelta(double realDeltaMs) =>
            realDeltaMs * (_rateMultiplier > 0 ? _rateMultiplier : 1.0);

        public GameplayClock(AudioEngine audioEngine, double leadInTimeMs)
            : this(new BassAudioClockSource(audioEngine), leadInTimeMs, Stopwatch.GetTimestamp)
        {
        }

        internal GameplayClock(IAudioClockSource source, double leadInTimeMs, Func<long>? getTicks = null)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _getTicks = getTicks ?? Stopwatch.GetTimestamp;
            _currentTimeMs = -leadInTimeMs;
            _previousTimeMs = _currentTimeMs;
            _realTimeMs = 0.0;
            _isPlaying = false;
            _hasStartedAudio = false;
            _allowBackwardSeek = false;
            _hasTickAnchor = false;
        }

        public void Start()
        {
            _isPlaying = true;
            _rateMultiplier = SafeRate(_source.RateMultiplier);
            _lastUpdateTicks = _getTicks();
            _hasTickAnchor = true;
        }

        public void Pause()
        {
            _isPlaying = false;
            _hasTickAnchor = false;
            if (_hasStartedAudio)
                _source.Pause();
        }

        public void Resume()
        {
            _isPlaying = true;
            _rateMultiplier = SafeRate(_source.RateMultiplier);
            _lastUpdateTicks = _getTicks();
            _hasTickAnchor = true;
            if (_hasStartedAudio)
                _source.Play();
        }

        public void Seek(double positionMs)
        {
            _currentTimeMs = positionMs;
            _previousTimeMs = positionMs;
            _allowBackwardSeek = true;
            _lastUpdateTicks = _getTicks();
            _hasTickAnchor = true;

            if (positionMs < 0)
            {
                _hasStartedAudio = false;
                _source.Seek(0);
                _source.Pause();
            }
            else
            {
                _hasStartedAudio = true;
                _source.Seek(positionMs);
                if (_isPlaying)
                    _source.Play();
            }
        }

        /// <summary>
        /// Projects a high-resolution Stopwatch timestamp captured mid-frame into beatmap time (ms).
        /// Clamps to [PreviousMapTimeMs, CurrentTime] during normal playback so event timestamps remain
        /// strictly ordered within the current simulation slice.
        /// </summary>
        public double MapStopwatchTicksToMapTime(long eventTicks)
        {
            if (!_hasTickAnchor)
                return _currentTimeMs;

            double deltaRealMs = (eventTicks - _lastUpdateTicks) * TicksToMs;
            double projected = _currentTimeMs + deltaRealMs * _rateMultiplier;
            double low = Math.Min(_previousTimeMs, _currentTimeMs);
            double high = Math.Max(_previousTimeMs, _currentTimeMs);
            return Math.Clamp(projected, low, high);
        }

        public void Update(double fallbackDeltaMs)
        {
            if (!_isPlaying)
                return;

            long nowTicks = _getTicks();
            double realDeltaMs = _hasTickAnchor
                ? Math.Max(0.0, (nowTicks - _lastUpdateTicks) * TicksToMs)
                : Math.Max(0.0, fallbackDeltaMs);
            _lastUpdateTicks = nowTicks;
            _hasTickAnchor = true;

            _rateMultiplier = SafeRate(_source.RateMultiplier);
            _previousTimeMs = _currentTimeMs;
            _realTimeMs += realDeltaMs;

            // 1. Virtual Lead-In phase: advance smoothly by real elapsed time * rate
            if (_currentTimeMs < 0)
            {
                _currentTimeMs += realDeltaMs * _rateMultiplier;
            }

            // 2. Audio playback phase with smooth interpolation and drift convergence
            if (_currentTimeMs >= 0)
            {
                if (!_hasStartedAudio)
                {
                    _source.Play();
                    _source.Seek(_currentTimeMs);
                    _hasStartedAudio = true;
                    return;
                }

                _source.Update();

                bool audioFinished = _hasStartedAudio && !_source.IsPlaying && _currentTimeMs >= _source.LengthMs - 2000;
                if (audioFinished)
                {
                    _currentTimeMs += realDeltaMs * _rateMultiplier;
                    return;
                }

                double audioPos = _source.CurrentPositionMs;
                if (_allowBackwardSeek)
                {
                    _currentTimeMs = audioPos;
                    _previousTimeMs = audioPos;
                    _allowBackwardSeek = false;
                    return;
                }

                // Interpolate forward first using high-resolution Stopwatch delta
                double interpolated = _currentTimeMs + realDeltaMs * _rateMultiplier;
                double drift = audioPos - interpolated;
                double realDriftMs = Math.Abs(drift) / _rateMultiplier;

                if (realDriftMs >= DriftResyncThresholdRealMs)
                {
                    // Large discontinuity (e.g. audio stall recovery or external seek): resync while preserving monotonicity
                    _currentTimeMs = Math.Max(_previousTimeMs, audioPos);
                }
                else
                {
                    // Gentle proportional pull toward BASS position while preserving monotonicity
                    double correction = Math.Abs(drift) > 0.25
                        ? drift * Math.Clamp(realDeltaMs / 100.0, 0.05, 0.5)
                        : 0.0;
                    double nextTime = interpolated + correction;
                    _currentTimeMs = Math.Max(_previousTimeMs, nextTime);
                }
            }
        }

        private static double SafeRate(double rate) =>
            double.IsFinite(rate) && rate > 0.0 ? rate : 1.0;
    }
}
