#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Nullscent.Core.Settings
{
    public enum SettingCategoryId : byte
    {
        Library = 0,
        Display = 1,
        Appearance = 2,
        Skin = 3,
        Controls = 4,
        Gameplay = 5,
        Practice = 6,
        Hud = 7,
        Audio = 8,
        Integrations = 9
    }

    public enum SettingControlKind : byte
    {
        Header = 0,
        Toggle = 1,
        Slider = 2,
        Selector = 3,
        Action = 4,
        Navigation = 5
    }

    public enum SettingApplyBehavior : byte
    {
        Immediate = 0,
        RestartRequired = 1,
        RebuildsResources = 2,
        ActionOnly = 3
    }

    /// <summary>
    /// Metadatos inmutables de un ajuste registrado en el sistema de descubrimiento y navegación (Fase 9L).
    /// No duplica GameSettings: referencia directamente el índice del control real en SettingsOverlay.
    /// </summary>
    public sealed record SettingDescriptor(
        string Id,
        string DisplayName,
        SettingCategoryId Category,
        string Subcategory,
        SettingControlKind ControlKind,
        SettingApplyBehavior ApplyBehavior,
        int ItemIndex,
        string Description = "",
        string Keywords = "",
        bool CanFavorite = true,
        string? DependsOnId = null,
        SettingSemanticProfile? Semantic = null);

    /// <summary>
    /// Almacén ligero de favoritos y ajustes recientes persistido en GameSettings (sin archivos extra).
    /// </summary>
    public static class SettingsDiscoveryStore
    {
        public const int MaxRecentItems = 12;

        public static bool IsFavorite(IList<string>? favorites, string? settingId)
        {
            if (favorites == null || string.IsNullOrWhiteSpace(settingId)) return false;
            for (int i = 0; i < favorites.Count; i++)
                if (string.Equals(favorites[i], settingId, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        public static bool ToggleFavorite(IList<string> favorites, string settingId)
        {
            if (favorites == null || string.IsNullOrWhiteSpace(settingId)) return false;
            for (int i = 0; i < favorites.Count; i++)
            {
                if (string.Equals(favorites[i], settingId, StringComparison.OrdinalIgnoreCase))
                {
                    favorites.RemoveAt(i);
                    return false;
                }
            }
            favorites.Add(settingId);
            return true;
        }

        public static void RecordRecent(IList<string> recents, string settingId)
        {
            if (recents == null || string.IsNullOrWhiteSpace(settingId)) return;
            for (int i = recents.Count - 1; i >= 0; i--)
            {
                if (string.Equals(recents[i], settingId, StringComparison.OrdinalIgnoreCase))
                    recents.RemoveAt(i);
            }
            recents.Insert(0, settingId);
            while (recents.Count > MaxRecentItems)
                recents.RemoveAt(recents.Count - 1);
        }
    }

    /// <summary>
    /// Registro centralizado + índice pre-normalizado de búsqueda bilingüe (ES/EN) con ranking por relevancia.
    /// Construido una sola vez en Initialize(); 0 reflexión y 0 asignaciones en Draw/Update.
    /// </summary>
    public sealed class SettingsRegistry
    {
        private sealed class IndexedEntry
        {
            public readonly SettingDescriptor Descriptor;
            public readonly string NormName;
            public readonly string NormEveryday;
            public readonly string NormCategory;
            public readonly string NormSubcategory;
            public readonly string NormKeywords;
            public readonly string NormDescription;
            public readonly string NormAliases;
            public readonly string NormSymptoms;
            public readonly string NormGoals;
            public readonly string NormColloquial;
            public readonly string NormCombined;
            public readonly string[] VocabTokens;

            public IndexedEntry(SettingDescriptor d)
            {
                Descriptor = d;
                var sem = d.Semantic;
                NormName = Normalize(d.DisplayName);
                NormEveryday = Normalize(sem?.EverydayName);
                NormCategory = Normalize(GetCategoryTitle(d.Category));
                NormSubcategory = Normalize(d.Subcategory);
                NormKeywords = Normalize(d.Keywords);
                NormDescription = Normalize(string.IsNullOrWhiteSpace(sem?.SimpleDescription) ? d.Description : sem!.SimpleDescription);
                NormAliases = Normalize(sem != null ? string.Join(' ', sem.Aliases) : "");
                NormSymptoms = Normalize(sem != null ? string.Join(' ', sem.Symptoms) : "");
                NormGoals = Normalize(sem != null ? string.Join(' ', sem.UserGoals) : "");
                NormColloquial = Normalize(sem != null ? string.Join(' ', sem.ColloquialTerms) : "");
                NormCombined = $"{NormName} {NormEveryday} {NormAliases} {NormSymptoms} {NormGoals} {NormColloquial} {NormKeywords} {NormSubcategory} {NormCategory} {NormDescription}";

                var vocab = new HashSet<string>(StringComparer.Ordinal);
                foreach (string w in NormCombined.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (w.Length >= 4 && w.Length <= 24) vocab.Add(w);
                VocabTokens = new string[vocab.Count];
                vocab.CopyTo(VocabTokens);
            }
        }

        private readonly List<IndexedEntry> _entries = new(96);
        private readonly Dictionary<string, SettingDescriptor> _byId = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, SettingDescriptor> _byItemIndex = new();
        private readonly HashSet<string> _globalVocab = new(StringComparer.Ordinal);
        private string? _lastCachedQuery;
        private SettingsSearchResponse? _lastCachedResponse;

        public int Count => _entries.Count;

        public void Clear()
        {
            _entries.Clear();
            _byId.Clear();
            _byItemIndex.Clear();
            _globalVocab.Clear();
            _lastCachedQuery = null;
            _lastCachedResponse = null;
        }

        public void Register(SettingDescriptor descriptor)
        {
            if (descriptor == null) throw new ArgumentNullException(nameof(descriptor));
            var entry = new IndexedEntry(descriptor);
            _entries.Add(entry);
            if (!string.IsNullOrWhiteSpace(descriptor.Id))
                _byId[descriptor.Id] = descriptor;
            _byItemIndex[descriptor.ItemIndex] = descriptor;
            for (int i = 0; i < entry.VocabTokens.Length; i++)
                _globalVocab.Add(entry.VocabTokens[i]);
            _lastCachedQuery = null;
            _lastCachedResponse = null;
        }

        public bool TryGetById(string id, out SettingDescriptor? descriptor) =>
            _byId.TryGetValue(id, out descriptor);

        public bool TryGetByItemIndex(int itemIndex, out SettingDescriptor? descriptor) =>
            _byItemIndex.TryGetValue(itemIndex, out descriptor);

        /// <summary>
        /// Evalúa la búsqueda textual + semántica por intención (ES/EN) con tolerancia ortográfica acotada,
        /// ranking justificado y explicación de relevancia. Cachea la última consulta no vacía.
        /// </summary>
        public SettingsSearchResponse Search(
            string query,
            IReadOnlyList<int> headerIndices,
            ISet<int>? collapsedHeaderIndices,
            IList<string>? favorites,
            IList<string>? recents)
        {
            string normQuery = Normalize(query);

            // Sin búsqueda: respetar categorías colapsadas
            if (string.IsNullOrEmpty(normQuery))
            {
                var all = new List<int>(_entries.Count);
                bool skippingCollapsed = false;
                for (int i = 0; i < _entries.Count; i++)
                {
                    var d = _entries[i].Descriptor;
                    if (d.ControlKind == SettingControlKind.Header)
                    {
                        all.Add(d.ItemIndex);
                        skippingCollapsed = collapsedHeaderIndices != null && collapsedHeaderIndices.Contains(d.ItemIndex);
                    }
                    else if (!skippingCollapsed)
                    {
                        all.Add(d.ItemIndex);
                    }
                }
                return new SettingsSearchResponse(all, new Dictionary<int, string>(), new List<string>());
            }

            // Filtros rápidos: @fav / favoritos y @recent / recientes
            bool onlyFav = normQuery is "@fav" or "fav" or "favoritos" or "favorites";
            bool onlyRecent = normQuery is "@recent" or "recent" or "recientes";
            if (onlyFav || onlyRecent)
            {
                var list = new List<int>(16);
                if (onlyRecent && recents != null)
                {
                    for (int r = 0; r < recents.Count; r++)
                        if (_byId.TryGetValue(recents[r], out var d) && d.ControlKind != SettingControlKind.Header)
                            list.Add(d.ItemIndex);
                }
                else if (onlyFav && favorites != null)
                {
                    for (int i = 0; i < _entries.Count; i++)
                    {
                        var d = _entries[i].Descriptor;
                        if (d.ControlKind != SettingControlKind.Header && SettingsDiscoveryStore.IsFavorite(favorites, d.Id))
                            list.Add(d.ItemIndex);
                    }
                }
                return new SettingsSearchResponse(list, new Dictionary<int, string>(), new List<string>());
            }

            if (_lastCachedResponse != null && string.Equals(_lastCachedQuery, normQuery, StringComparison.Ordinal))
                return _lastCachedResponse;

            string[] tokens = SettingsIntentEngine.ExtractMeaningfulTokens(normQuery, out bool hasNegation, out bool hasLeft, out bool hasRight);
            var scored = new List<SettingsSearchHit>(32);
            int currentHeader = -1;

            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (e.Descriptor.ControlKind == SettingControlKind.Header)
                {
                    currentHeader = e.Descriptor.ItemIndex;
                    continue;
                }

                int score = ScoreEntrySemantic(e, normQuery, tokens, hasNegation, hasLeft, hasRight, out string? reason, out bool isDirect);
                if (score > 0)
                {
                    if (SettingsDiscoveryStore.IsFavorite(favorites, e.Descriptor.Id))
                        score += 5;
                    scored.Add(new SettingsSearchHit(e.Descriptor.ItemIndex, currentHeader, score, reason, isDirect));
                }
            }

            scored.Sort((a, b) =>
            {
                int cmp = b.Score.CompareTo(a.Score);
                return cmp != 0 ? cmp : a.ItemIndex.CompareTo(b.ItemIndex);
            });

            // Filtrar cola de ruido muy débil cuando ya existen coincidencias fuertes
            if (scored.Count > 1 && scored[0].Score >= 70)
            {
                int minKeep = Math.Max(22, scored[0].Score / 4);
                scored.RemoveAll(h => h.Score < minKeep);
            }

            var result = new List<int>(scored.Count + 8);
            var reasons = new Dictionary<int, string>(scored.Count);
            int lastHeader = -1;
            for (int i = 0; i < scored.Count; i++)
            {
                var s = scored[i];
                if (s.HeaderIndex >= 0 && s.HeaderIndex != lastHeader)
                {
                    result.Add(s.HeaderIndex);
                    lastHeader = s.HeaderIndex;
                }
                result.Add(s.ItemIndex);
                if (!string.IsNullOrWhiteSpace(s.MatchReason))
                    reasons[s.ItemIndex] = s.MatchReason!;
            }

            var suggestions = result.Count == 0 ? BuildDidYouMeanSuggestions(tokens) : new List<string>();
            var response = new SettingsSearchResponse(result, reasons, suggestions);
            _lastCachedQuery = normQuery;
            _lastCachedResponse = response;
            return response;
        }

        public List<int> QueryVisibleIndices(
            string query,
            IReadOnlyList<int> headerIndices,
            ISet<int>? collapsedHeaderIndices,
            IList<string>? favorites,
            IList<string>? recents) =>
            Search(query, headerIndices, collapsedHeaderIndices, favorites, recents).VisibleIndices;

        private static int ScoreEntrySemantic(
            IndexedEntry e,
            string fullQuery,
            string[] tokens,
            bool hasNegation,
            bool hasLeft,
            bool hasRight,
            out string? reason,
            out bool isDirect)
        {
            reason = null;
            isDirect = false;
            if (tokens.Length == 0) return 0;

            int score = 0;
            // 1. Coincidencia exacta o de frase en nombre (máxima prioridad)
            if (e.NormName.Equals(fullQuery, StringComparison.Ordinal)) { score += 160; isDirect = true; }
            else if (e.NormName.StartsWith(fullQuery, StringComparison.Ordinal)) { score += 120; isDirect = true; }
            else if (e.NormName.Contains(fullQuery, StringComparison.Ordinal)) { score += 95; isDirect = true; }

            // 2. Coincidencia exacta en alias o nombre cotidiano
            if (e.NormEveryday.Length > 0 && e.NormEveryday.Contains(fullQuery, StringComparison.Ordinal))
            {
                score += 105;
                isDirect = true;
            }
            if (e.NormAliases.Length > 0 && e.NormAliases.Contains(fullQuery, StringComparison.Ordinal))
            {
                score += 110;
                isDirect = true;
            }

            // 3. Coincidencia directa con intención conocida (síntoma u objetivo del usuario)
            if (e.NormSymptoms.Length > 0 && e.NormSymptoms.Contains(fullQuery, StringComparison.Ordinal))
            {
                score += 100;
                reason = e.Descriptor.Semantic?.SimpleDescription;
            }
            if (e.NormGoals.Length > 0 && e.NormGoals.Contains(fullQuery, StringComparison.Ordinal))
            {
                score += 95;
                reason ??= e.Descriptor.Semantic?.SimpleDescription;
            }

            // 4. Evaluación por tokens (exacto, expansión coloquial y tolerancia ortográfica acotada)
            int matchedTokens = 0;
            int fuzzyMatches = 0;
            for (int t = 0; t < tokens.Length; t++)
            {
                string tok = tokens[t];
                string expanded = SettingsIntentEngine.ExpandColloquialToken(tok);
                int tokBest = ScoreSingleToken(e, tok);
                if (tokBest == 0 && !ReferenceEquals(expanded, tok))
                {
                    foreach (string sub in expanded.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        int subScore = ScoreSingleToken(e, sub);
                        if (subScore > tokBest) tokBest = subScore;
                    }
                }
                // Tolerancia ortográfica acotada (solo para palabras >= 4 chars)
                if (tokBest == 0 && tok.Length >= 4)
                {
                    int maxDist = tok.Length >= 7 ? 2 : 1;
                    for (int v = 0; v < e.VocabTokens.Length; v++)
                    {
                        int dist = SettingsIntentEngine.BoundedDamerauLevenshtein(tok.AsSpan(), e.VocabTokens[v].AsSpan(), maxDist);
                        if (dist <= maxDist)
                        {
                            tokBest = dist == 1 ? 18 : 12;
                            fuzzyMatches++;
                            break;
                        }
                    }
                }

                if (tokBest > 0)
                {
                    matchedTokens++;
                    score += tokBest;
                }
            }

            // Exigir cobertura mínima razonable para evitar falsos positivos por palabras genéricas
            if (tokens.Length == 1 && matchedTokens == 0) return 0;
            if (tokens.Length >= 2)
            {
                double coverage = matchedTokens / (double)tokens.Length;
                if (coverage < 0.50 && score < 80) return 0;
                if (matchedTokens == tokens.Length) score += 28;
            }

            // 5. Desambiguación semántica explícita (preservar intención real)
            bool mentionsNotes = fullQuery.Contains("nota") || fullQuery.Contains("bajan") || fullQuery.Contains("caen");
            bool mentionsMusic = fullQuery.Contains("cancion") || fullQuery.Contains("musica");
            bool mentionsSpeed = fullQuery.Contains("rapido") || fullQuery.Contains("lento") || fullQuery.Contains("velocidad");

            if (mentionsNotes && mentionsSpeed && !mentionsMusic)
            {
                if (e.NormName.Contains("desplazamiento")) score += 60;
                else if (e.NormName.Contains("progresiva")) score -= 25;
            }
            else if (mentionsMusic && mentionsSpeed && !mentionsNotes)
            {
                if (e.NormName.Contains("progresiva")) score += 60;
                else if (e.NormName.Contains("desplazamiento")) score -= 35;
            }

            if ((hasLeft || hasRight) && e.NormName.Contains("columnas"))
                score += 45;

            if (hasNegation && fullQuery.Contains("discord") && e.NormName.Contains("discord"))
            {
                score += 45;
                reason = "Cambia a Desactivado o Básico para dejar de mostrar lo que juegas en Discord.";
            }

            if (score <= 0) return 0;
            if (!isDirect && reason == null && e.Descriptor.Semantic != null)
                reason = $"{e.Descriptor.Semantic.CategoryPath} · {e.Descriptor.Semantic.SimpleDescription}";
            if (fuzzyMatches > 0 && reason == null)
                reason = e.Descriptor.Semantic?.SimpleDescription;
            return score;
        }

        private static int ScoreSingleToken(IndexedEntry e, string tok)
        {
            if (e.NormName.Contains(tok, StringComparison.Ordinal)) return 30;
            if (e.NormAliases.Contains(tok, StringComparison.Ordinal) || e.NormEveryday.Contains(tok, StringComparison.Ordinal)) return 26;
            if (e.NormSymptoms.Contains(tok, StringComparison.Ordinal) || e.NormGoals.Contains(tok, StringComparison.Ordinal)) return 24;
            if (e.NormColloquial.Contains(tok, StringComparison.Ordinal)) return 22;
            if (e.NormKeywords.Contains(tok, StringComparison.Ordinal)) return 16;
            if (e.NormSubcategory.Contains(tok, StringComparison.Ordinal) || e.NormCategory.Contains(tok, StringComparison.Ordinal)) return 12;
            if (e.NormDescription.Contains(tok, StringComparison.Ordinal)) return 8;
            return 0;
        }

        private List<string> BuildDidYouMeanSuggestions(string[] tokens)
        {
            var suggestions = new List<string>(3);
            if (tokens.Length == 0) return suggestions;
            foreach (string tok in tokens)
            {
                if (tok.Length < 4) continue;
                int maxDist = tok.Length >= 7 ? 2 : 1;
                string? bestWord = null;
                int bestDist = maxDist + 1;
                foreach (string w in _globalVocab)
                {
                    int d = SettingsIntentEngine.BoundedDamerauLevenshtein(tok.AsSpan(), w.AsSpan(), maxDist);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestWord = w;
                    }
                }
                if (bestWord != null && !suggestions.Contains(bestWord))
                {
                    suggestions.Add(bestWord);
                    if (suggestions.Count >= 3) break;
                }
            }
            return suggestions;
        }

        public static string Normalize(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            string decomposed = value.Trim().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            bool lastSpace = false;
            foreach (char ch in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                    continue;
                if (char.IsWhiteSpace(ch))
                {
                    if (!lastSpace && sb.Length > 0) { sb.Append(' '); lastSpace = true; }
                    continue;
                }
                sb.Append(char.ToLowerInvariant(ch));
                lastSpace = false;
            }
            return sb.ToString().TrimEnd();
        }

        public static string GetCategoryTitle(SettingCategoryId cat) => cat switch
        {
            SettingCategoryId.Library => "BIBLIOTECA",
            SettingCategoryId.Display => "PANTALLA",
            SettingCategoryId.Appearance => "APARIENCIA",
            SettingCategoryId.Skin => "SKIN Y EFECTOS",
            SettingCategoryId.Controls => "CONTROLES",
            SettingCategoryId.Gameplay => "GAMEPLAY",
            SettingCategoryId.Practice => "PRÁCTICA",
            SettingCategoryId.Hud => "HUD",
            SettingCategoryId.Audio => "AUDIO",
            SettingCategoryId.Integrations => "INTEGRACIONES",
            _ => "AJUSTES"
        };

        /// <summary>
        /// Diccionario de sinónimos y alias bilingües (ES/EN) inferidos automáticamente por título y categoría
        /// cuando un ajuste no especifica palabras clave manuales, facilitando añadir nuevas opciones sin fricción.
        /// </summary>
        public static string InferDefaultKeywords(string displayName, SettingCategoryId category, string subcategory)
        {
            string n = Normalize(displayName);
            var sb = new StringBuilder(64);
            sb.Append(category switch
            {
                SettingCategoryId.Library => "library biblioteca osu stable songs maps updates logs",
                SettingCategoryId.Display => "display video screen pantalla resolution fps vsync dxgi flip monitor fullscreen borderless windowed",
                SettingCategoryId.Appearance => "appearance theme tema color palette ui scale escala apariencia",
                SettingCategoryId.Skin => "skin cursor hd 2x legacy texture receptor note",
                SettingCategoryId.Controls => "controls keybinds keys input raw mouse windows key controles teclas",
                SettingCategoryId.Gameplay => "gameplay scroll speed ruleset classic lazer hp drain downscroll upscroll juego",
                SettingCategoryId.Practice => "practice practica loop ab countdown cuenta regresiva metronome metronomo retry auto progressive rate column columnas profiles perfiles",
                SettingCategoryId.Hud => "hud overlay widgets key overlay kps progress barra hit error score meter stats editor preset",
                SettingCategoryId.Audio => "audio volume volumen music hitsound sfx offset preview sound",
                SettingCategoryId.Integrations => "integrations integraciones discord rpc rich presence privacy privacidad",
                _ => ""
            });
            if (n.Contains("cuenta regresiva")) sb.Append(" countdown leadin timer");
            if (n.Contains("metronomo")) sb.Append(" metronome bpm click woodblock beep subdivision");
            if (n.Contains("smart auto retry")) sb.Append(" auto retry restart fail misses accuracy");
            if (n.Contains("velocidad progresiva") || n.Contains("progressive rate")) sb.Append(" progressive rate speed training adaptive");
            if (n.Contains("columnas")) sb.Append(" column practice left hand right hand dim exclude");
            if (n.Contains("cursor")) sb.Append(" pointer mouse size scale");
            if (n.Contains("discord")) sb.Append(" rpc presence activity status");
            if (n.Contains("backend")) sb.Append(" dxgi flip hybrid legacy direct3d swapchain");
            if (n.Contains("fps")) sb.Append(" framerate limit cap vsync unlimited");
            if (n.Contains("velocidad") && category == SettingCategoryId.Gameplay) sb.Append(" scroll speed");
            if (!string.IsNullOrWhiteSpace(subcategory)) sb.Append(' ').Append(subcategory);
            return sb.ToString();
        }

        /// <summary>
        /// Devuelve una descripción clara, breve y comprensible en español para mostrar en el tooltip estilo osu!
        /// al pasar el cursor por encima de cualquier ajuste.
        /// </summary>
        public static string InferDescription(string displayName, SettingCategoryId category)
        {
            string n = Normalize(displayName);

            // Biblioteca y sistema
            if (n.Contains("ruta de osu")) return "Conecta tu carpeta de osu!stable en modo solo lectura para usar tus mapas y skins sin copiar ni modificar archivos.";
            if (n.Contains("canal de actualizaciones")) return "Elige qué versión recibes automáticamente: Estable, Alpha o Tester (compilaciones tempranas de prueba).";
            if (n.Contains("actualizaciones")) return "Comprueba manualmente si existe una nueva versión de Nullscent en el canal seleccionado.";
            if (n.Contains("carpeta de logs")) return "Abre la carpeta donde se guardan los archivos de registro (nullscent_log.txt) útiles para reportar errores.";

            // Pantalla y gráficos
            if (n.Contains("modo de pantalla")) return "Elige entre Ventana, Sin bordes (cambio rápido de ventana) o Pantalla completa exclusiva (menor latencia).";
            if (n.Contains("resolucion") && category == SettingCategoryId.Display) return "Cambia el tamaño en píxeles de la ventana o la pantalla completa.";
            if (n.Contains("mostrar fps")) return "Muestra el contador de fotogramas por segundo y frametime en la esquina inferior derecha (F11 abre detalles).";
            if (n.Contains("limite de fps")) return "Controla cuántos FPS genera el juego. VSync sincroniza con tu monitor; Sin límite reduce el frametime al mínimo.";
            if (n.Contains("backend") && !n.Contains("estado")) return "Selecciona cómo presenta Direct3D 11 los fotogramas. Flip Model es el recomendado; requiere reiniciar para aplicarse.";
            if (n.Contains("estado del backend")) return "Muestra el backend gráfico activo actualmente o si hay un cambio pendiente de reinicio.";
            if (n.Contains("escala de interfaz") || n.Contains("escala ui")) return "Agranda o reduce el tamaño general de textos, botones y paneles de los menús.";

            // Apariencia
            if (n.Contains("tema activo") || n.Contains("tema de interfaz")) return "Cambia la paleta de colores de los menús, selector de canciones y ajustes.";
            if (n.Contains("movimiento reducido")) return "Reduce animaciones de menús y efectos decorativos para mayor claridad o menor carga gráfica.";
            if (n.Contains("acciones de tema")) return "Guarda, importa, exporta o restablece temas personalizados en formato theme.json.";

            // Skin y efectos
            if (n.Contains("skin activa") || n == "skin") return "Elige entre las skins integradas (Bars, Circles) o cualquier skin de osu!mania vinculada o importada.";
            if (n.Contains("alta resolucion") || n.Contains("resolucion de skin")) return "Usa imágenes @2x de mayor nitidez cuando la skin las incluye, sin cambiar el tamaño visual en pantalla.";
            if (n.Contains("compatibilidad") || n.Contains("perfil legacy")) return "Define cómo se interpretan las skins antiguas de osu!: Stable (fiel a osu!stable) o Lazer (experimental).";
            if (n.Contains("tamano del cursor")) return "Ajusta el tamaño del cursor cargado por la skin actual (desde 0,10x hasta 2,00x).";
            if (n.Contains("altura de notas")) return "Estira o comprime verticalmente los sprites de las notas sin alterar la geometría de golpeo.";
            if (n.Contains("altura de receptores")) return "Ajusta la altura visual de los receptores de teclas sin cambiar la línea de juicio.";
            if (n.Contains("iluminacion") || n.Contains("hit lighting")) return "Muestra destellos al golpear notas. Desactívalo para máxima visibilidad en mapas densos.";
            if (n.Contains("divisores") || n.Contains("lane")) return "Muestra u oculta las líneas separadoras entre columnas.";
            if (n.Contains("capturas")) return "Guarda capturas de pantalla en PNG comprimido (menos espacio) o BMP sin compresión.";
            if (n.Contains("bajo rendimiento") || n.Contains("efectos reducidos")) return "Reduce efectos visuales secundarios para priorizar estabilidad de fotogramas en equipos modestos.";

            // Controles
            if (n.Contains("asignar teclas") || n.Contains("keybinds")) return "Abre el configurador de teclas para cada modo de columnas (4K, 5K, 6K, 7K).";
            if (n.Contains("raw input") || n.Contains("entrada directa")) return "Lee el teclado/ratón directamente desde Windows para reducir latencia y evitar aceleración del sistema.";
            if (n.Contains("rueda del mouse") || n.Contains("rueda del raton")) return "Evita cambiar el volumen accidentalmente con la rueda del ratón mientras estás jugando.";
            if (n.Contains("tecla windows")) return "Bloquea las teclas Windows izquierda y derecha solo durante gameplay activo para evitar salidas accidentales.";
            if (n.Contains("sensibilidad")) return "Multiplica la velocidad del puntero del ratón dentro de Nullscent.";

            // Jugabilidad
            if (n.Contains("velocidad de desplazamiento")) return "Controla qué tan rápido caen las notas (1 a 40). También puedes cambiarlo en partida con F3 y F4.";
            if (n.Contains("desplazamiento hacia abajo")) return "Activa Downscroll (notas caen hacia abajo) o Upscroll (suben hacia arriba).";
            if (n.Contains("direccion de la skin")) return "Respeta automáticamente si la skin activa pide Upscroll o Downscroll.";
            if (n.Contains("ajustar velocidad al bpm")) return "Escala tu velocidad de scroll según el BPM principal de cada mapa (referencia 120 BPM).";
            if (n.Contains("posicion de los receptores")) return "Mueve más arriba o más abajo la línea donde golpeas las notas.";
            if (n.Contains("posicion de la skin")) return "Usa la altura de receptores definida por skin.ini en lugar de tu posición manual.";
            if (n.Contains("oscurecer el fondo")) return "Oscurece la imagen de fondo del beatmap durante la partida para leer mejor las notas.";
            if (n.Contains("reglas de juego")) return "Classic usa puntuación ScoreV1 y juicios combinados en LNs; Lazer usa puntuación normalizada y juicios separados.";
            if (n.Contains("perdida de vida")) return "Activa el drenaje de vida (puedes fallar el mapa). Desactivado = modo práctica sin muerte.";

            // Práctica
            if (n.Contains("metronomo") && n.Contains("sonido")) return "Elige el timbre del metrónomo: Click seco, Woodblock de madera o Beep tonal.";
            if (n.Contains("subdivision")) return "Define cuántos pulsos suena por tiempo: 1/1 (negras), 1/2 (corcheas) o 1/4 (semicorcheas).";
            if (n.Contains("volumen") && n.Contains("metronomo")) return "Ajusta el volumen independiente del metrónomo respecto a la música.";
            if (n.Contains("metronomo")) return "Activa un metrónomo sincronizado con el BPM real del mapa (sin desfase). Atajo en partida: Shift+M.";
            if (n.Contains("cuenta regresiva") && n.Contains("sonido")) return "Reproduce un pitido suave en cada segundo de la cuenta regresiva y al empezar.";
            if (n.Contains("cuenta regresiva")) return "Muestra una cuenta atrás visual (1 a 5 segundos) antes de arrancar la música y las notas.";
            if (n.Contains("retry") && n.Contains("precision")) return "Reinicia automáticamente si tu precisión baja de este porcentaje tras el periodo de gracia.";
            if (n.Contains("retry") && n.Contains("misses")) return "Reinicia automáticamente si superas esta cantidad de misses durante la partida.";
            if (n.Contains("retry") && n.Contains("fallar")) return "Reinicia automáticamente el mapa o segmento al morir en lugar de abrir la pantalla de fallo.";
            if (n.Contains("auto retry")) return "Reinicia el mapa automáticamente si no cumples tus umbrales de precisión o misses. Pulsa Alt+R en partida para cancelarlo.";
            if (n.Contains("progresiva") && n.Contains("inicio")) return "Velocidad con la que empieza tu sesión de entrenamiento progresivo (ej. 0.80x).";
            if (n.Contains("progresiva") && n.Contains("objetivo")) return "Velocidad meta a la que quieres llegar paso a paso (ej. 1.00x o 1.20x).";
            if (n.Contains("progresiva") && n.Contains("paso")) return "Cuánto aumenta la velocidad cada vez que apruebas un intento o repetición.";
            if (n.Contains("progresiva") && n.Contains("precision")) return "Precisión mínima necesaria para que el entrenamiento suba al siguiente escalón de velocidad.";
            if (n.Contains("velocidad progresiva")) return "Sube la velocidad automáticamente entre repeticiones A–B o intentos cuando cumples tu precisión objetivo.";
            if (n.Contains("columnas activas") || n.Contains("practica por columnas")) return "Resalta solo las columnas elegidas (ej. mano izquierda o derecha) y atenúa las demás para entrenar lectura.";
            if (n.Contains("excluir columnas")) return "Si está activo, las columnas atenuadas no se evalúan ni quitan vida (marca el intento como reglas modificadas).";
            if (n.Contains("perfil de practica") || n.Contains("acciones de perfil")) return "Guarda y cambia combinaciones completas de ajustes de práctica sin alterar tu pantalla ni audio global.";

            // HUD
            if (n.Contains("barra de precision")) return "Muestra en tiempo real si golpeas temprano (izquierda) o tarde (derecha) respecto al ritmo exacto.";
            if (n.Contains("tamano de la barra")) return "Agranda o reduce la escala visual de la barra de error de timing.";
            if (n.Contains("overlay de teclas")) return "Muestra tus pulsaciones en vivo y KPS al costado del playfield (nunca, solo en replays o siempre).";
            if (n.Contains("estilo del overlay")) return "Flujo dibuja barras deslizantes por pulsación; Compacto muestra contadores minimalistas.";
            if (n.Contains("posicion del overlay")) return "Coloca el overlay de teclas a la derecha o a la izquierda del área de juego.";
            if (n.Contains("kps")) return "Muestra tus pulsaciones por segundo actuales y el pico máximo en el overlay de teclas.";
            if (n.Contains("escala del overlay")) return "Cambia el tamaño del overlay de teclas en pantalla.";
            if (n.Contains("indicador de progreso")) return "Muestra cuánto falta para terminar el mapa (barra horizontal, circular, vertical o texto).";
            if (n.Contains("formato de tiempo")) return "Elige si ver tiempo transcurrido/total, tiempo restante o porcentaje del mapa.";
            if (n.Contains("tiempo real")) return "Ajusta el tiempo mostrado según la velocidad activa (DT/HT/rate personalizado).";
            if (n.Contains("contadores de practica")) return "Muestra en pantalla el número de intentos, pausas y reinicios de tu sesión actual.";
            if (n.Contains("estadisticas en vivo")) return "Muestra UR, precisión máxima alcanzable y ratio MA:PA en tiempo real durante la partida.";
            if (n.Contains("preset de hud")) return "Aplica una distribución predefinida de widgets en pantalla (Minimalista, Competitivo, Análisis, etc.).";
            if (n.Contains("editor visual de hud")) return "Abre el editor interactivo para mover, escalar y activar/desactivar widgets con ratón o flechas.";
            if (n.Contains("presets hud")) return "Importa o exporta tu distribución de HUD en formato JSON para compartirla o respaldarla.";

            // Audio
            if (n.Contains("volumen general") || n.Contains("maestro")) return "Controla el volumen global de toda la aplicación (música, hitsounds y efectos).";
            if (n.Contains("volumen de musica") || n.Contains("musica")) return "Ajusta el volumen de las canciones en menús y gameplay.";
            if (n.Contains("volumen de hitsounds") || n.Contains("efectos")) return "Ajusta el volumen de los hitsounds y efectos de sonido de forma independiente a la música.";
            if (n.Contains("offset")) return "Compensa desfases de audio/hardware en milisegundos (+ adelanta el audio, - lo retrasa).";
            if (n.Contains("vista previa") || n.Contains("preview")) return "Reproduce un adelanto de la canción al navegar por Song Select.";
            if (n.Contains("hitsounds de la skin")) return "Usa los sonidos de golpe de tu skin activa (con respaldo automático al banco interno).";
            if (n.Contains("ignorar") && n.Contains("beatmap")) return "Ignora los hitsounds personalizados incluidos en el beatmap y usa siempre los de tu skin.";

            // Integraciones
            if (n.Contains("discord rich presence")) return "Muestra tu actividad en Discord de forma opcional: Desactivado, Básico (sin mapa) o Detallado (con mapa y rate).";
            if (n.Contains("estado de discord")) return "Indica si Nullscent está conectado a Discord. Haz clic para reintentar conexión manualmente.";

            return "Ajuste configurable de Nullscent. Pasa el cursor para ver detalles o usa el buscador arriba.";
        }
    }
}
