#nullable enable

using System;

namespace Nullscent.Audio
{
    /// <summary>
    /// Convierte porcentajes de volumen lineales de interfaz [0..1] a ganancias de amplitud
    /// perceptualmente naturales para BASS, con atenuación relativa para hitsounds secos.
    /// </summary>
    public static class AudioVolumeCurve
    {
        /// <summary>
        /// Exponente perceptual: 100% = 1.0 (0 dB), 50% ≈ 0.177 (-15 dB), 30% ≈ 0.049 (-26 dB).
        /// </summary>
        public const float PerceptualExponent = 2.5f;

        /// <summary>
        /// Ajuste de headroom relativo para hitsounds (transientes cortos normalizados cerca de 0 dBFS)
        /// respecto de pistas de música con mayor rango dinámico (~ -5.2 dB).
        /// </summary>
        public const float HitsoundHeadroomGain = 0.55f;

        /// <summary>
        /// Convierte un valor de volumen de UI [0..1] a amplitud lineal [0..1] para BASS.
        /// </summary>
        public static float ToAmplitude(float normalized)
        {
            float clamped = Math.Clamp(normalized, 0f, 1f);
            if (clamped <= 0f) return 0f;
            if (clamped >= 1f) return 1f;
            return MathF.Pow(clamped, PerceptualExponent);
        }

        /// <summary>
        /// Convierte un valor de volumen de UI [0..1] al entero [0..10000] usado por BASS Global*Volume.
        /// </summary>
        public static int ToBassGlobalVolume(float normalized)
        {
            return Math.Clamp((int)MathF.Round(ToAmplitude(normalized) * 10000f), 0, 10000);
        }

        /// <summary>
        /// Convierte el volumen de hitsounds [0..1] a amplitud lineal equilibrada respecto de la música.
        /// </summary>
        public static float ToHitsoundAmplitude(float normalized)
        {
            return ToAmplitude(normalized) * HitsoundHeadroomGain;
        }
    }
}
