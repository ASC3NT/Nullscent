#nullable enable

using System;
using Nullscent.Config;

namespace Nullscent.Rulesets.Mania.UI
{
    public enum KeyOverlayInputSource
    {
        Player,
        Replay,
        Autoplay
    }

    /// <summary>
    /// Representa una barra de pulsación normalizada al intervalo visual [0, 1]
    /// (0 = borde inferior / instante actual, 1 = borde superior / instante nowMs - flowWindowMs).
    /// </summary>
    internal readonly record struct KeyOverlayNormalizedSpan(float Bottom01, float Top01, bool IsActive);

    /// <summary>
    /// Modelo puro y sin dependencias gráficas para el overlay de teclas en osu!mania.
    /// Mantiene contadores por columna, estado presionado/liberado, barras de flujo con
    /// buffers circulares prealocados (0 asignaciones por frame) y KPS instantáneo + máximo.
    /// </summary>
    internal sealed class KeyOverlayTracker
    {
        internal const int SpanCapacityPerColumn = 64;
        internal const int KpsBufferCapacity = 512;
        internal const double KpsWindowMs = 1000.0;
        internal const double DefaultFlowWindowMs = 600.0;

        private struct PressSpan
        {
            public double StartMs;
            public double EndMs;
            public bool IsActive;
        }

        private sealed class ColumnState
        {
            public readonly string KeyLabel;
            public readonly PressSpan[] Spans = new PressSpan[SpanCapacityPerColumn];
            public int SpanHead;
            public int SpanCount;
            public int ActiveSpanIndex = -1;
            public bool IsPressed;
            public int TotalPresses;
            public int CachedCountValue = -1;
            public string CachedCountText = "0";

            public ColumnState(string keyLabel)
            {
                KeyLabel = string.IsNullOrWhiteSpace(keyLabel) ? "?" : keyLabel;
            }

            public string GetCountText()
            {
                if (CachedCountValue != TotalPresses)
                {
                    CachedCountValue = TotalPresses;
                    CachedCountText = TotalPresses.ToString();
                }
                return CachedCountText;
            }

            public void ClearSpans()
            {
                SpanHead = 0;
                SpanCount = 0;
                ActiveSpanIndex = -1;
                IsPressed = false;
            }

            public void Reset()
            {
                ClearSpans();
                TotalPresses = 0;
                CachedCountValue = 0;
                CachedCountText = "0";
            }
        }

        private readonly ColumnState[] _columns;
        private readonly double[] _kpsTimestamps = new double[KpsBufferCapacity];
        private int _kpsHead;
        private int _kpsCount;
        private int _currentKps;
        private int _peakKps;
        private int _cachedKpsValue = -1;
        private int _cachedPeakKpsValue = -1;
        private string _cachedKpsText = "0 KPS";
        private string _cachedPeakKpsText = "MAX 0";
        private double _lastUpdateMs = double.NaN;

        public int KeyCount => _columns.Length;
        public KeyOverlayInputSource InputSource { get; }
        public int CurrentKps => _currentKps;
        public int PeakKps => _peakKps;
        /// <summary>
        /// Indica si la ventana instantánea de 1 s alcanzó el techo del buffer circular (512 KPS).
        /// El conteo acumulado por columna (GetColumnPressCount) permanece siempre exacto.
        /// </summary>
        public bool KpsWindowSaturated { get; private set; }

        public KeyOverlayTracker(int keyCount, string[]? keyLabels = null, KeyOverlayInputSource inputSource = KeyOverlayInputSource.Player)
        {
            if (keyCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(keyCount), "KeyCount must be positive.");

            InputSource = inputSource;
            _columns = new ColumnState[keyCount];
            for (int i = 0; i < keyCount; i++)
            {
                string label = keyLabels != null && i < keyLabels.Length && !string.IsNullOrWhiteSpace(keyLabels[i])
                    ? keyLabels[i]
                    : $"K{i + 1}";
                _columns[i] = new ColumnState(label);
            }
        }

        public static bool ShouldRender(KeyOverlayVisibility visibility, KeyOverlayInputSource source) => visibility switch
        {
            KeyOverlayVisibility.Always => true,
            KeyOverlayVisibility.ReplaysOnly => source != KeyOverlayInputSource.Player,
            _ => false
        };

        public string GetKeyLabel(int column) =>
            (uint)column < (uint)_columns.Length ? _columns[column].KeyLabel : string.Empty;

        public bool IsColumnPressed(int column) =>
            (uint)column < (uint)_columns.Length && _columns[column].IsPressed;

        public int GetColumnPressCount(int column) =>
            (uint)column < (uint)_columns.Length ? _columns[column].TotalPresses : 0;

        public string GetColumnCountText(int column) =>
            (uint)column < (uint)_columns.Length ? _columns[column].GetCountText() : "0";

        public string GetKpsText()
        {
            if (_cachedKpsValue != _currentKps)
            {
                _cachedKpsValue = _currentKps;
                _cachedKpsText = $"{_currentKps} KPS";
            }
            return _cachedKpsText;
        }

        public string GetPeakKpsText()
        {
            if (_cachedPeakKpsValue != _peakKps)
            {
                _cachedPeakKpsValue = _peakKps;
                _cachedPeakKpsText = $"MAX {_peakKps}";
            }
            return _cachedPeakKpsText;
        }

        public void OnKeyPress(int column, double timeMs)
        {
            if ((uint)column >= (uint)_columns.Length || !double.IsFinite(timeMs))
                return;

            var col = _columns[column];
            // Evitar eventos duplicados (p. ej. repeat del SO o redundancia Raw/polling).
            if (col.IsPressed)
                return;

            col.IsPressed = true;
            col.TotalPresses++;

            int idx = col.SpanHead;
            col.Spans[idx] = new PressSpan
            {
                StartMs = timeMs,
                EndMs = timeMs,
                IsActive = true
            };
            col.ActiveSpanIndex = idx;
            col.SpanHead = (idx + 1) % SpanCapacityPerColumn;
            if (col.SpanCount < SpanCapacityPerColumn)
                col.SpanCount++;

            // Registrar timestamp para ventana deslizante de KPS
            _kpsTimestamps[_kpsHead] = timeMs;
            _kpsHead = (_kpsHead + 1) % KpsBufferCapacity;
            if (_kpsCount < KpsBufferCapacity)
                _kpsCount++;

            RecalculateKps(timeMs);
        }

        public void OnKeyRelease(int column, double timeMs)
        {
            if ((uint)column >= (uint)_columns.Length || !double.IsFinite(timeMs))
                return;

            var col = _columns[column];
            if (!col.IsPressed)
                return;

            col.IsPressed = false;
            if (col.ActiveSpanIndex >= 0)
            {
                ref var span = ref col.Spans[col.ActiveSpanIndex];
                if (span.IsActive)
                {
                    span.EndMs = Math.Max(span.StartMs, timeMs);
                    span.IsActive = false;
                }
                col.ActiveSpanIndex = -1;
            }
        }

        /// <summary>
        /// Actualiza la ventana deslizante de KPS y detecta discontinuidades grandes del reloj
        /// (p. ej. seek en replay o repetición de sección A–B).
        /// </summary>
        public void Update(double nowMs)
        {
            if (!double.IsFinite(nowMs))
                return;

            if (!double.IsNaN(_lastUpdateMs))
            {
                double delta = nowMs - _lastUpdateMs;
                if (delta < -100.0 || delta > 2000.0)
                    OnTimeDiscontinuity(nowMs);
            }

            _lastUpdateMs = nowMs;
            RecalculateKps(nowMs);
        }

        /// <summary>
        /// Cierra limpiamente cualquier pulsación retenida al pausar o perder el foco
        /// para evitar barras infinitas atascadas.
        /// </summary>
        public void OnPauseOrFocusLost(double timeMs)
        {
            double safeTime = double.IsFinite(timeMs) ? timeMs : (double.IsNaN(_lastUpdateMs) ? 0.0 : _lastUpdateMs);
            for (int i = 0; i < _columns.Length; i++)
            {
                if (_columns[i].IsPressed)
                    OnKeyRelease(i, safeTime);
            }
        }

        /// <summary>
        /// Limpia barras visuales y ventana KPS obsoletas ante saltos temporales (seek / bucle A–B)
        /// conservando los contadores totales acumulados.
        /// </summary>
        public void OnTimeDiscontinuity(double newTimeMs)
        {
            for (int i = 0; i < _columns.Length; i++)
                _columns[i].ClearSpans();

            _kpsHead = 0;
            _kpsCount = 0;
            _currentKps = 0;
            _lastUpdateMs = double.IsFinite(newTimeMs) ? newTimeMs : double.NaN;
        }

        public void Reset()
        {
            for (int i = 0; i < _columns.Length; i++)
                _columns[i].Reset();

            _kpsHead = 0;
            _kpsCount = 0;
            _currentKps = 0;
            _peakKps = 0;
            _cachedKpsValue = -1;
            _cachedPeakKpsValue = -1;
            _lastUpdateMs = double.NaN;
        }

        /// <summary>
        /// Proyecta los spans visibles de una columna al rango normalizado [0, 1] sin asignar memoria.
        /// Devuelve la cantidad de spans escritos en <paramref name="destination"/>.
        /// </summary>
        public int CopyVisibleSpans(int column, double nowMs, double flowWindowMs, Span<KeyOverlayNormalizedSpan> destination)
        {
            if ((uint)column >= (uint)_columns.Length || !double.IsFinite(nowMs) || flowWindowMs <= 1.0 || destination.Length == 0)
                return 0;

            var col = _columns[column];
            if (col.SpanCount == 0)
                return 0;

            double windowStart = nowMs - flowWindowMs;
            int written = 0;
            int oldest = (col.SpanHead - col.SpanCount + SpanCapacityPerColumn) % SpanCapacityPerColumn;

            for (int i = 0; i < col.SpanCount && written < destination.Length; i++)
            {
                ref readonly var s = ref col.Spans[(oldest + i) % SpanCapacityPerColumn];
                double endMs = s.IsActive ? Math.Max(s.StartMs, nowMs) : s.EndMs;
                if (endMs < windowStart || s.StartMs > nowMs)
                    continue;

                float bottom01 = (float)Math.Clamp((nowMs - endMs) / flowWindowMs, 0.0, 1.0);
                float top01 = (float)Math.Clamp((nowMs - s.StartMs) / flowWindowMs, 0.0, 1.0);
                if (top01 <= bottom01)
                    top01 = Math.Min(1.0f, bottom01 + 0.02f);

                destination[written++] = new KeyOverlayNormalizedSpan(bottom01, top01, s.IsActive);
            }

            return written;
        }

        private void RecalculateKps(double nowMs)
        {
            if (_kpsCount == 0)
            {
                _currentKps = 0;
                return;
            }

            double cutoff = nowMs - KpsWindowMs;
            int activeCount = 0;
            int oldest = (_kpsHead - _kpsCount + KpsBufferCapacity) % KpsBufferCapacity;

            for (int i = 0; i < _kpsCount; i++)
            {
                double ts = _kpsTimestamps[(oldest + i) % KpsBufferCapacity];
                if (ts >= cutoff && ts <= nowMs + 50.0)
                    activeCount++;
            }

            _currentKps = activeCount;
            KpsWindowSaturated = activeCount >= KpsBufferCapacity;
            if (_currentKps > _peakKps)
                _peakKps = _currentKps;
        }
    }
}
