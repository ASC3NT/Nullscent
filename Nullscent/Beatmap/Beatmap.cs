#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Nullscent.Beatmap
{
    public readonly record struct BreakPeriod(double StartTime, double EndTime)
    {
        public const double MinBreakDurationMs = 650.0;
        public double Duration => EndTime - StartTime;
        public bool HasEffect => Duration >= MinBreakDurationMs;
    }

    /// <summary>
    /// Representa un beatmap completo de osu!mania cargado desde un archivo .osu.
    /// Contiene toda la información necesaria para el gameplay: metadatos, dificultad, timing points y objetos.
    /// </summary>
    public class Beatmap
    {
        /// <summary>
        /// Hash MD5 único del contenido del archivo .osu
        /// </summary>
        public string Hash { get; set; } = string.Empty;

        /// <summary>
        /// Metadatos del beatmap (título, artista, creator, audio, etc.).
        /// </summary>
        public BeatmapMetadata Metadata { get; set; } = new();

        /// <summary>
        /// Tasa de drenaje de HP (0-10). Controla qué tan rápido se drena la salud.
        /// </summary>
        public float HPDrainRate { get; set; }

        /// <summary>
        /// Circle Size en el formato .osu. Para mania, determina el número de teclas (key count).
        /// Key count = Math.Round(CircleSize).
        /// Rango: 1-18 teclas.
        /// </summary>
        public float CircleSize { get; set; }

        /// <summary>
        /// Overall Difficulty (OD). Controla las ventanas de timing para juicios (300/200/100/50).
        /// OD más alto = ventanas de timing más estrictas.
        /// Rango típico: 0-10.
        /// </summary>
        public float OverallDifficulty { get; set; }

        /// <summary>
        /// Slider multiplier (no usado en mania, pero presente en el formato).
        /// </summary>
        public float SliderMultiplier { get; set; } = 1.4f;

        /// <summary>
        /// Slider tick rate (no usado en mania, pero presente en el formato).
        /// </summary>
        public float SliderTickRate { get; set; } = 1.0f;

        /// <summary>
        /// Número de teclas calculado desde CircleSize.
        /// Key count = Math.Round(CircleSize).
        /// </summary>
        public int KeyCount => (int)Math.Round(CircleSize);

        /// <summary>
        /// Lista de todos los timing points (heredados y no heredados), ordenados por offset ascendente.
        /// Timing points no heredados definen BPM.
        /// Timing points heredados definen cambios de SV y efectos (kiai, etc.).
        /// </summary>
        public List<TimingPoint> TimingPoints { get; set; } = new();
        public List<BreakPeriod> Breaks { get; set; } = new();

        /// <summary>
        /// Lista de todos los objetos de golpe (notas) en el beatmap, ordenados por tiempo ascendente.
        /// </summary>
        public List<HitObject> HitObjects { get; set; } = new();

        /// <summary>
        /// Ruta completa al archivo .osu original.
        /// </summary>
        public string FilePath { get; set; } = string.Empty;

        /// <summary>
        /// Directorio que contiene este beatmap (para resolver rutas relativas de audio, skin, etc.).
        /// </summary>
        public string Directory { get; set; } = string.Empty;

        /// <summary>
        /// Duración total de la canción en milisegundos (tiempo del último objeto + ventana de miss).
        /// </summary>
        public int TotalLength => QuickTotalLength ?? (HitObjects.Count > 0 ? HitObjects[^1].EndTime + 188 : 0);

        /// <summary>
        /// Propiedades opcionales para soporte de escaneo rápido de metadatos (sin poblar HitObjects).
        /// </summary>
        public int? QuickTotalLength { get; set; }
        public int? QuickObjectCount { get; set; }
        public int? QuickTapCount { get; set; }
        public int? QuickLongNoteCount { get; set; }
        internal double? MetadataLastPlayableTime { get; set; }

        /// <summary>Tempo that occupies the most time on the map.</summary>
        public double MostCommonBPM => 60000 / ScrollTimeline.MainBeatLength;

        private ManiaScrollTimeline? _scrollTimeline;
        private List<TimingPoint>? _scrollTimingSource;
        private List<HitObject>? _scrollObjectSource;
        private int _scrollTimingCount;
        private int _scrollObjectCount;
        private double? _quickLastObjectTime;
        private bool _timelineLegacyTempo;
        internal bool UseLegacyTempo { get; set; }

        private ManiaScrollTimeline ScrollTimeline
        {
            get
            {
                double? quickEnd = MetadataLastPlayableTime;
                if (_scrollTimeline == null || _scrollTimingSource != TimingPoints || _scrollObjectSource != HitObjects
                    || _scrollTimingCount != TimingPoints.Count || _scrollObjectCount != HitObjects.Count ||
                    _quickLastObjectTime != quickEnd || _timelineLegacyTempo != UseLegacyTempo)
                {
                    double? lastObjectTime = HitObjects.Count == 0 ? quickEnd : HitObjects.Max(note => Math.Max(note.Time, note.EndTime));
                    _scrollTimeline = new ManiaScrollTimeline(TimingPoints, lastObjectTime, UseLegacyTempo);
                    _timelineLegacyTempo = UseLegacyTempo;
                    _scrollTimingSource = TimingPoints;
                    _scrollObjectSource = HitObjects;
                    _scrollTimingCount = TimingPoints.Count;
                    _scrollObjectCount = HitObjects.Count;
                    _quickLastObjectTime = quickEnd;
                }

                return _scrollTimeline;
            }
        }

        /// <summary>Raw inherited SV at the given time, after tempo resets.</summary>
        public double GetScrollVelocityAt(double time) => ScrollTimeline.InheritedMultiplierAt(time);

        /// <summary>Integrated visual position. Judgements continue to use musical time.</summary>
        public double GetScrollPosition(double time)
        {
            ManiaScrollTimeline timeline = ScrollTimeline;
            bool scaleWithBpm = Core.SettingsService.Instance.ScaleScrollSpeedWithBPM;
            return timeline.PositionAt(time) * (scaleWithBpm ? timeline.SongSpeedMultiplier : 1);
        }

        internal double GetScrollDistance(double from, double to)
        {
            ManiaScrollTimeline timeline = ScrollTimeline;
            bool scaleWithBpm = Core.SettingsService.Instance.ScaleScrollSpeedWithBPM;
            double distance = timeline.PositionAt(to) - timeline.PositionAt(from);
            return distance * (scaleWithBpm ? timeline.SongSpeedMultiplier : 1);
        }
    }
}
