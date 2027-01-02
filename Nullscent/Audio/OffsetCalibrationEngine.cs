#nullable enable

using System;

namespace Nullscent.Audio
{
    /// <summary>
    /// Resultado de un golpe registrado durante la calibración de offset.
    /// </summary>
    public readonly record struct OffsetTapResult(
        bool Accepted,
        bool IsWarmup,
        bool IsOutlier,
        double SignedErrorMs,
        int BeatIndex);

    /// <summary>
    /// Estado estadístico inmutable de la sesión de calibración de offset.
    /// </summary>
    public readonly record struct OffsetCalibrationSnapshot(
        int TotalTaps,
        int WarmupRemaining,
        int ValidSamples,
        int RecommendedSamples,
        double MeanErrorMs,
        double MedianErrorMs,
        double StdDevMs,
        double UnstableRate,
        int CurrentOffsetMs,
        int SuggestedOffsetMs,
        bool HasReliableSuggestion,
        string ConsistencyLabel,
        string GuidanceMessage);

    /// <summary>
    /// Motor determinista y sin asignaciones en hot path para la calibración interactiva de offset global.
    /// Convención de Nullscent (AudioEngine.CurrentPositionMs = posMs + GlobalOffsetMs):
    ///   - hitError = effectiveTimeMs - nearestBeatMs
    ///   - hitError &gt; 0 =&gt; golpe TARDE (el audio llega atrasado) =&gt; reducir GlobalOffsetMs (más negativo).
    ///   - hitError &lt; 0 =&gt; golpe TEMPRANO (el audio va adelantado) =&gt; aumentar GlobalOffsetMs (más positivo).
    ///   - SuggestedOffsetMs = clamp(round(CurrentOffsetMs - MedianErrorMs), -250, 250).
    /// </summary>
    public sealed class OffsetCalibrationEngine
    {
        public const int DefaultWarmupTaps = 4;
        public const int RecommendedSampleCount = 16;
        public const int MinReliableSamples = 8;
        public const double MaxValidErrorMs = 180.0;
        public const int MinOffsetMs = -250;
        public const int MaxOffsetMs = 250;
        public const int MaxStoredSamples = 64;

        private readonly double[] _samples = new double[MaxStoredSamples];
        private readonly double[] _sortScratch = new double[MaxStoredSamples];
        private int _sampleCount;
        private int _sampleWriteIndex;
        private int _totalTaps;
        private int _warmupCount;
        private double _bpm = 120.0;
        private int _currentOffsetMs;
        private double _lastBeatTriggered = -1;

        public double Bpm
        {
            get => _bpm;
            set => _bpm = Math.Clamp(double.IsFinite(value) ? value : 120.0, 60.0, 200.0);
        }

        public double BeatIntervalMs => 60000.0 / _bpm;

        public int CurrentOffsetMs
        {
            get => _currentOffsetMs;
            set => _currentOffsetMs = Math.Clamp(value, MinOffsetMs, MaxOffsetMs);
        }

        public int ValidSampleCount => _sampleCount;
        public int WarmupTaps { get; set; } = DefaultWarmupTaps;

        /// <summary>Copia los últimos errores válidos en orden cronológico sin asignar memoria.</summary>
        public int CopyRecentErrors(Span<double> destination)
        {
            int count = Math.Min(_sampleCount, destination.Length);
            if (count <= 0) return 0;

            int start = (_sampleWriteIndex - count + MaxStoredSamples) % MaxStoredSamples;
            for (int i = 0; i < count; i++)
                destination[i] = _samples[(start + i) % MaxStoredSamples];
            return count;
        }

        public void ResetSamples()
        {
            _sampleCount = 0;
            _sampleWriteIndex = 0;
            _totalTaps = 0;
            _warmupCount = 0;
        }

        public void ResetBeatTracker()
        {
            _lastBeatTriggered = -1;
        }

        /// <summary>
        /// Evalúa si el reloj físico del metrónomo cruzó un nuevo beat (para reproducir el sonido del pulso).
        /// Devuelve el índice del beat (0, 1, 2, 3...) o -1 si aún no corresponde sonar.
        /// </summary>
        public int PollBeatSound(double audioClockMs)
        {
            if (!double.IsFinite(audioClockMs) || audioClockMs < 0) return -1;
            double beatIdx = Math.Floor(audioClockMs / BeatIntervalMs);
            if (beatIdx > _lastBeatTriggered)
            {
                _lastBeatTriggered = beatIdx;
                return (int)beatIdx;
            }
            return -1;
        }

        /// <summary>
        /// Fase normalizada [0, 1) dentro del beat actual aplicando el offset configurado.
        /// 0.0 representa el instante exacto del pulso.
        /// </summary>
        public double GetBeatPhase(double audioClockMs)
        {
            double effectiveMs = audioClockMs + _currentOffsetMs;
            double interval = BeatIntervalMs;
            double mod = effectiveMs % interval;
            if (mod < 0) mod += interval;
            return mod / interval;
        }

        /// <summary>
        /// Registra un golpe del usuario en el instante <paramref name="audioClockMs"/>.
        /// </summary>
        public OffsetTapResult RecordTap(double audioClockMs)
        {
            double interval = BeatIntervalMs;
            double effectiveMs = audioClockMs + _currentOffsetMs;
            double nearestBeatIdx = Math.Round(effectiveMs / interval);
            double nearestBeatMs = nearestBeatIdx * interval;
            double signedErrorMs = effectiveMs - nearestBeatMs;

            // Garantizar rango [-interval/2, +interval/2]
            if (signedErrorMs > interval * 0.5) signedErrorMs -= interval;
            else if (signedErrorMs < -interval * 0.5) signedErrorMs += interval;

            _totalTaps++;

            if (Math.Abs(signedErrorMs) > MaxValidErrorMs)
                return new OffsetTapResult(false, false, true, signedErrorMs, (int)nearestBeatIdx);

            if (_warmupCount < WarmupTaps)
            {
                _warmupCount++;
                return new OffsetTapResult(false, true, false, signedErrorMs, (int)nearestBeatIdx);
            }

            _samples[_sampleWriteIndex] = signedErrorMs;
            _sampleWriteIndex = (_sampleWriteIndex + 1) % MaxStoredSamples;
            if (_sampleCount < MaxStoredSamples) _sampleCount++;

            return new OffsetTapResult(true, false, false, signedErrorMs, (int)nearestBeatIdx);
        }

        /// <summary>
        /// Calcula las estadísticas actuales y el offset global sugerido.
        /// </summary>
        public OffsetCalibrationSnapshot GetSnapshot()
        {
            int warmupRemaining = Math.Max(0, WarmupTaps - _warmupCount);
            if (_sampleCount == 0)
            {
                string msg = warmupRemaining > 0 && _totalTaps > 0
                    ? $"Calentamiento: {warmupRemaining} golpes más para empezar a medir..."
                    : "Pulsa ESPACIO (o Z/X/D/F/J/K) al ritmo del sonido. Los primeros 4 golpes son de calentamiento.";
                return new OffsetCalibrationSnapshot(
                    _totalTaps, warmupRemaining, 0, RecommendedSampleCount,
                    0, 0, 0, 0, _currentOffsetMs, _currentOffsetMs, false,
                    "Sin muestras", msg);
            }

            double sum = 0;
            for (int i = 0; i < _sampleCount; i++)
            {
                double v = _samples[i];
                _sortScratch[i] = v;
                sum += v;
            }
            double mean = sum / _sampleCount;

            double sumSq = 0;
            for (int i = 0; i < _sampleCount; i++)
            {
                double d = _samples[i] - mean;
                sumSq += d * d;
            }
            double stdDev = _sampleCount > 1 ? Math.Sqrt(sumSq / _sampleCount) : 0.0;
            double ur = stdDev * 10.0;

            Array.Sort(_sortScratch, 0, _sampleCount);
            double median = (_sampleCount & 1) == 1
                ? _sortScratch[_sampleCount / 2]
                : (_sortScratch[_sampleCount / 2 - 1] + _sortScratch[_sampleCount / 2]) * 0.5;

            int suggested = Math.Clamp((int)Math.Round(_currentOffsetMs - median), MinOffsetMs, MaxOffsetMs);
            bool reliable = _sampleCount >= MinReliableSamples;

            string consistency = stdDev <= 14.0
                ? "Muy estable"
                : stdDev <= 26.0
                    ? "Estable"
                    : "Irregular (sigue el ritmo unos segundos más)";

            string guidance;
            if (!reliable)
            {
                guidance = $"Muestras válidas: {_sampleCount}/{MinReliableSamples} mín. Sigue golpeando al ritmo del sonido...";
            }
            else if (Math.Abs(median) <= 3.0)
            {
                guidance = $"¡Excelente sincronización! Error medio {median:+0.0;-0.0;0.0} ms. Tu offset actual ({_currentOffsetMs:+#;-#;0} ms) está bien calibrado.";
            }
            else if (median > 3.0)
            {
                guidance = $"Golpeas tarde ({median:+0.0} ms): el sonido llega con retraso respecto a tus pulsaciones. Sugerencia: aplicar {suggested:+#;-#;0} ms.";
            }
            else
            {
                guidance = $"Golpeas temprano ({median:0.0} ms): el sonido va adelantado respecto a tus pulsaciones. Sugerencia: aplicar {suggested:+#;-#;0} ms.";
            }

            return new OffsetCalibrationSnapshot(
                _totalTaps, warmupRemaining, _sampleCount, RecommendedSampleCount,
                mean, median, stdDev, ur, _currentOffsetMs, suggested, reliable,
                consistency, guidance);
        }
    }
}
