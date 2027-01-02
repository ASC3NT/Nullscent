#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Nullscent.Rulesets.Mania.Difficulty;

namespace Nullscent.UI
{
    /// <summary>
    /// Representa un set de beatmaps (grupo de dificultades de la misma canción).
    /// </summary>
    public class BeatmapSet
    {
        /// <summary>
        /// ID del beatmap set.
        /// </summary>
        public int BeatmapSetID { get; set; }
        internal string GroupKey { get; set; } = string.Empty;

        /// <summary>
        /// Ruta al directorio del beatmap set.
        /// </summary>
        public string Directory { get; set; } = string.Empty;

        /// <summary>
        /// Título de la canción (del primer beatmap).
        /// </summary>
        public string Title { get; set; } = string.Empty;

        /// <summary>
        /// Título Unicode.
        /// </summary>
        public string TitleUnicode { get; set; } = string.Empty;

        /// <summary>
        /// Artista (del primer beatmap).
        /// </summary>
        public string Artist { get; set; } = string.Empty;

        /// <summary>
        /// Artista Unicode.
        /// </summary>
        public string ArtistUnicode { get; set; } = string.Empty;

        /// <summary>
        /// Creator/Mapper.
        /// </summary>
        public string Creator { get; set; } = string.Empty;

        /// <summary>
        /// Lista de todas las dificultades en este set.
        /// </summary>
        public List<BeatmapDifficulty> Difficulties { get; set; } = new();

        /// <summary>
        /// Título para display (prioriza Unicode si está disponible).
        /// </summary>
        public string DisplayTitle => !string.IsNullOrWhiteSpace(TitleUnicode) ? TitleUnicode : Title;

        /// <summary>
        /// Artista para display.
        /// </summary>
        public string DisplayArtist => !string.IsNullOrWhiteSpace(ArtistUnicode) ? ArtistUnicode : Artist;

        /// <summary>
        /// String completo para display: "Artist - Title".
        /// </summary>
        public string FullDisplayName => $"{DisplayArtist} - {DisplayTitle}";

        public double? MaxStarsAt(double rate)
        {
            double? max = null;
            for (int i = 0; i < Difficulties.Count; i++)
            {
                if (Difficulties[i].StarRatings is { } ratings)
                {
                    double value = ratings.AtRate(rate);
                    if (!max.HasValue || value > max.Value)
                        max = value;
                }
            }
            return max;
        }

        internal BeatmapSet? Filter(BeatmapSearch query)
        {
            var matches = Difficulties.Where(difficulty => query.Matches(this, difficulty)).ToList();
            if (matches.Count == 0) return null;
            if (matches.Count == Difficulties.Count) return this;
            var filtered = (BeatmapSet)MemberwiseClone();
            filtered.Difficulties = matches;
            return filtered;
        }
    }

    public class BeatmapDifficulty
    {
        /// <summary>
        /// Hash MD5 único del contenido del archivo .osu
        /// </summary>
        public string Hash { get; set; } = string.Empty;

        /// <summary>
        /// Ruta completa al archivo .osu.
        /// </summary>
        public string FilePath { get; set; } = string.Empty;

        /// <summary>
        /// Nombre de la dificultad (Version en .osu).
        /// </summary>
        public string DifficultyName { get; set; } = string.Empty;

        /// <summary>
        /// Key count (número de teclas).
        /// </summary>
        public int KeyCount { get; set; }

        /// <summary>
        /// Overall Difficulty.
        /// </summary>
        public float OverallDifficulty { get; set; }

        /// <summary>
        /// HP Drain Rate.
        /// </summary>
        public float HPDrainRate { get; set; }

        /// <summary>
        /// BPM más común del beatmap.
        /// </summary>
        public double BPM { get; set; }

        /// <summary>
        /// Duración total en milisegundos.
        /// </summary>
        public int Length { get; set; }

        /// <summary>
        /// Número total de objetos (cada LN cuenta como 1 objeto).
        /// </summary>
        public int ObjectCount { get; set; }

        /// <summary>
        /// Número de Tap Notes (null = desconocido, 0 = cero real).
        /// </summary>
        public int? TapNoteCount { get; set; }

        /// <summary>
        /// Número de Long Notes (cada LN cuenta como 1 objeto; null = desconocido, 0 = cero real).
        /// </summary>
        public int? LongNoteCount { get; set; }

        /// <summary>
        /// Porcentaje de Long Notes sobre el total de objetos (0..100), o null si la composición es desconocida.
        /// </summary>
        public double? LongNoteRatio =>
            TapNoteCount.HasValue && LongNoteCount.HasValue
                ? (ObjectCount > 0 ? Math.Clamp(100.0 * LongNoteCount.Value / ObjectCount, 0.0, 100.0) : 0.0)
                : null;

        /// <summary>
        /// Beatmap ID único.
        /// </summary>
        public int BeatmapID { get; set; }

        /// <summary>
        /// Nombre del archivo de audio (.mp3, etc.).
        /// </summary>
        public string AudioFilename { get; set; } = string.Empty;
        public string? BackgroundFilename { get; init; }
        public string Tags { get; init; } = string.Empty;

        /// <summary>
        /// Tiempo de previsualización en ms.
        /// </summary>
        public int PreviewTime { get; set; } = -1;

        public ManiaStarRatings? StarRatings { get; init; }

        /// <summary>Proveedor principal de origen (Fase 6).</summary>
        public Nullscent.Core.Library.LibraryProviderKind PrimarySource { get; init; } = Nullscent.Core.Library.LibraryProviderKind.NullscentLocal;

        /// <summary>Ubicaciones físicas preservadas tras deduplicación (local + externo).</summary>
        public IReadOnlyList<Nullscent.Core.Library.BeatmapLocation> AlternateLocations { get; init; } = Array.Empty<Nullscent.Core.Library.BeatmapLocation>();

        /// <summary>Colecciones asociadas (p.ej. collection.db de osu!stable en solo lectura).</summary>
        public IReadOnlyList<string> Collections { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// Lista de beatmaps con funcionalidad de filtrado y búsqueda.
    /// </summary>
    public class SongList
    {
        private List<BeatmapSet> _allBeatmapSets = new();
        private List<BeatmapSet> _filteredBeatmapSets = new();
        private int _selectedSetIndex;
        private int _selectedDifficultyIndex;
        private string _searchQuery = string.Empty;
        private double _searchRate = 1.0;

        /// <summary>
        /// Todos los beatmap sets cargados.
        /// </summary>
        public IReadOnlyList<BeatmapSet> AllBeatmapSets => _allBeatmapSets;

        /// <summary>
        /// Beatmap sets filtrados por búsqueda actual.
        /// </summary>
        public IReadOnlyList<BeatmapSet> FilteredBeatmapSets => _filteredBeatmapSets;

        /// <summary>
        /// Índice del set seleccionado actualmente.
        /// </summary>
        public int SelectedSetIndex
        {
            get => _selectedSetIndex;
            set => _selectedSetIndex = Math.Clamp(value, 0, Math.Max(0, _filteredBeatmapSets.Count - 1));
        }

        /// <summary>
        /// Índice de la dificultad seleccionada dentro del set actual.
        /// </summary>
        public int SelectedDifficultyIndex
        {
            get => _selectedDifficultyIndex;
            set
            {
                if (SelectedBeatmapSet != null)
                    _selectedDifficultyIndex = Math.Clamp(value, 0, Math.Max(0, SelectedBeatmapSet.Difficulties.Count - 1));
            }
        }

        /// <summary>
        /// Beatmap set seleccionado actualmente.
        /// </summary>
        public BeatmapSet? SelectedBeatmapSet =>
            _filteredBeatmapSets.Count > 0 && _selectedSetIndex < _filteredBeatmapSets.Count
                ? _filteredBeatmapSets[_selectedSetIndex]
                : null;

        /// <summary>
        /// Dificultad seleccionada actualmente.
        /// </summary>
        public BeatmapDifficulty? SelectedDifficulty
        {
            get
            {
                var set = SelectedBeatmapSet;
                if (set == null || set.Difficulties.Count == 0)
                    return null;

                return _selectedDifficultyIndex < set.Difficulties.Count
                    ? set.Difficulties[_selectedDifficultyIndex]
                    : null;
            }
        }

        /// <summary>
        /// Query de búsqueda actual.
        /// </summary>
        public double SearchRate
        {
            get => _searchRate;
            set
            {
                if (Math.Abs(_searchRate - value) < 1e-6) return;
                _searchRate = value;
                if (!string.IsNullOrWhiteSpace(_searchQuery)) ApplyFilter();
            }
        }

        public string SearchQuery
        {
            get => _searchQuery;
            set
            {
                _searchQuery = value;
                ApplyFilter();
            }
        }

        /// <summary>
        /// Carga beatmap sets desde una lista.
        /// </summary>
        public void LoadBeatmapSets(List<BeatmapSet> sets)
        {
            _allBeatmapSets = sets;
            _filteredBeatmapSets = new List<BeatmapSet>(_allBeatmapSets);
            _selectedSetIndex = 0;
            _selectedDifficultyIndex = 0;

            Console.WriteLine($"[SongList] Loaded {_allBeatmapSets.Count} beatmap sets");
        }

        /// <summary>
        /// Aplica un snapshot inmutable ya filtrado y ordenado por AsyncLibraryQueryEngine
        /// preservando la selección exacta sin ejecutar búsqueda síncrona en el hilo de UI.
        /// </summary>
        internal void ApplyAsyncResult(Nullscent.Core.Library.LibraryQueryResult result)
        {
            _searchQuery = result.Query;
            _filteredBeatmapSets = result.FilteredSets;
            _selectedSetIndex = Math.Clamp(result.PreservedSetIndex, 0, Math.Max(0, _filteredBeatmapSets.Count - 1));
            var set = SelectedBeatmapSet;
            _selectedDifficultyIndex = set != null
                ? Math.Clamp(result.PreservedDifficultyIndex, 0, Math.Max(0, set.Difficulties.Count - 1))
                : 0;
        }

        /// <summary>
        /// Aplica filtro de búsqueda.
        /// </summary>
        private void ApplyFilter()
        {
            BeatmapDifficulty? previousDifficulty = SelectedDifficulty;
            BeatmapSet? previousSet = SelectedBeatmapSet;
            int previousDifficultyIndex = _selectedDifficultyIndex;

            if (string.IsNullOrWhiteSpace(_searchQuery))
            {
                _filteredBeatmapSets = new List<BeatmapSet>(_allBeatmapSets);
            }
            else
            {
                var query = new BeatmapSearch(_searchQuery, _searchRate);
                _filteredBeatmapSets = _allBeatmapSets
                    .Select(set => set.Filter(query))
                    .OfType<BeatmapSet>()
                    .ToList();
            }

            if (previousDifficulty != null)
            {
                for (int setIdx = 0; setIdx < _filteredBeatmapSets.Count; setIdx++)
                {
                    var set = _filteredBeatmapSets[setIdx];
                    for (int diffIdx = 0; diffIdx < set.Difficulties.Count; diffIdx++)
                    {
                        if (ReferenceEquals(set.Difficulties[diffIdx], previousDifficulty) ||
                            (!string.IsNullOrEmpty(previousDifficulty.FilePath) &&
                             string.Equals(set.Difficulties[diffIdx].FilePath, previousDifficulty.FilePath, StringComparison.OrdinalIgnoreCase)))
                        {
                            _selectedSetIndex = setIdx;
                            _selectedDifficultyIndex = diffIdx;
                            return;
                        }
                    }
                }
            }

            if (previousSet != null)
            {
                int setIdx = _filteredBeatmapSets.FindIndex(set => ReferenceEquals(set, previousSet) ||
                    (set.GroupKey.Length > 0 && set.GroupKey == previousSet.GroupKey));
                if (setIdx >= 0)
                {
                    _selectedSetIndex = setIdx;
                    _selectedDifficultyIndex = Math.Clamp(previousDifficultyIndex, 0, Math.Max(0, _filteredBeatmapSets[setIdx].Difficulties.Count - 1));
                    return;
                }
            }

            // Solo volver al inicio si la selección previa dejó de estar en los resultados
            _selectedSetIndex = 0;
            _selectedDifficultyIndex = 0;
        }

        /// <summary>
        /// Navega al siguiente beatmap set.
        /// </summary>
        public void SelectNext()
        {
            if (_filteredBeatmapSets.Count > 0)
            {
                SelectedSetIndex = (_selectedSetIndex + 1) % _filteredBeatmapSets.Count;
                _selectedDifficultyIndex = 0; // Resetear dificultad al cambiar de set
            }
        }

        /// <summary>
        /// Navega al beatmap set anterior.
        /// </summary>
        public void SelectPrevious()
        {
            if (_filteredBeatmapSets.Count > 0)
            {
                SelectedSetIndex = (_selectedSetIndex - 1 + _filteredBeatmapSets.Count) % _filteredBeatmapSets.Count;
                _selectedDifficultyIndex = 0;
            }
        }

        /// <summary>
        /// Navega a la siguiente dificultad dentro del set actual.
        /// </summary>
        public void SelectNextDifficulty()
        {
            var set = SelectedBeatmapSet;
            if (set != null && set.Difficulties.Count > 0)
            {
                SelectedDifficultyIndex = (_selectedDifficultyIndex + 1) % set.Difficulties.Count;
            }
        }

        /// <summary>
        /// Navega a la dificultad anterior dentro del set actual.
        /// </summary>
        public void SelectPreviousDifficulty()
        {
            var set = SelectedBeatmapSet;
            if (set != null && set.Difficulties.Count > 0)
            {
                SelectedDifficultyIndex = (_selectedDifficultyIndex - 1 + set.Difficulties.Count) % set.Difficulties.Count;
            }
        }

        /// <summary>
        /// Intenta seleccionar un beatmap específico por su ruta de archivo (.osu).
        /// </summary>
        public bool TrySelectDifficultyByPath(string filePath)
        {
            for (int setIdx = 0; setIdx < _filteredBeatmapSets.Count; setIdx++)
            {
                var set = _filteredBeatmapSets[setIdx];
                for (int diffIdx = 0; diffIdx < set.Difficulties.Count; diffIdx++)
                {
                    if (string.Equals(set.Difficulties[diffIdx].FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                    {
                        _selectedSetIndex = setIdx;
                        _selectedDifficultyIndex = diffIdx;
                        return true;
                    }
                }
            }
            return false;
        }

        public bool TrySelectDifficultyByHash(string hash)
        {
            if (string.IsNullOrEmpty(hash)) return false;
            for (int setIdx = 0; setIdx < _filteredBeatmapSets.Count; setIdx++)
            {
                var set = _filteredBeatmapSets[setIdx];
                for (int diffIdx = 0; diffIdx < set.Difficulties.Count; diffIdx++)
                {
                    if (string.Equals(set.Difficulties[diffIdx].Hash, hash, StringComparison.OrdinalIgnoreCase))
                    {
                        _selectedSetIndex = setIdx;
                        _selectedDifficultyIndex = diffIdx;
                        return true;
                    }
                }
            }
            return false;
        }
    }
}
