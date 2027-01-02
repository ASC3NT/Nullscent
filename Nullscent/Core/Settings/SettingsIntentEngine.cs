#nullable enable

using System;
using System.Collections.Generic;
using System.Text;

namespace Nullscent.Core.Settings
{
    /// <summary>
    /// Metadatos semánticos declarativos asociados a una configuración para búsqueda por intención local
    /// (sin LLM, sin servicios externos, sin dependencias).
    /// </summary>
    public sealed record SettingSemanticProfile(
        string EverydayName,
        string SimpleDescription,
        string? Clarification,
        string CategoryPath,
        string[] Aliases,
        string[] Symptoms,
        string[] UserGoals,
        string[] ColloquialTerms,
        bool ModifiesScoringRules = false);

    /// <summary>
    /// Objetivo cotidiano del panel de descubrimiento guiado ("¿Qué quieres hacer?").
    /// Reutiliza el mismo motor de búsqueda de SettingsRegistry sin crear una navegación paralela.
    /// </summary>
    public sealed record GuidedDiscoveryGoal(
        string Id,
        string Label,
        string Query,
        string Hint);

    /// <summary>
    /// Resultado enriquecido de búsqueda con puntuación de relevancia y explicación comprensible.
    /// </summary>
    public readonly record struct SettingsSearchHit(
        int ItemIndex,
        int HeaderIndex,
        int Score,
        string? MatchReason,
        bool IsDirectMatch);

    public sealed record SettingsSearchResponse(
        List<int> VisibleIndices,
        IReadOnlyDictionary<int, string> MatchReasons,
        List<string> DidYouMeanSuggestions);

    /// <summary>
    /// Motor local de intención, normalización lingüística (ES/EN), preservación de negaciones/direcciones
    /// y tolerancia ortográfica acotada (Damerau-Levenshtein).
    /// </summary>
    public static class SettingsIntentEngine
    {
        /// <summary>
        /// Objetivos guiados cotidianos mostrados cuando el buscador está vacío.
        /// Nunca modifican configuraciones automáticamente.
        /// </summary>
        public static readonly GuidedDiscoveryGoal[] GuidedGoals =
        {
            new("perf", "Mejorar rendimiento", "el juego va lento", "FPS, efectos, VSync y carga gráfica"),
            new("audio", "Cambiar el sonido", "volumen sonido musica hitsounds", "Volúmenes, hitsounds y desfase de audio"),
            new("visual", "Cómo se ve el juego", "cambiar como se ven las notas", "Skin, temas, escala de interfaz y cursor"),
            new("keys", "Configurar mis teclas", "quiero cambiar las teclas", "Keybinds 4K–7K, entrada directa y tecla Windows"),
            new("practice", "Practicar una parte", "quiero practicar una parte", "Cuenta regresiva, metrónomo, columnas y auto retry"),
            new("accuracy", "Mejorar mi precisión", "quiero ver mi precision", "Barra de error, estadísticas en vivo y offset"),
            new("screen", "Personalizar pantalla", "quiero jugar en toda la pantalla", "Resolución, pantalla completa y escala"),
            new("songs", "Importar canciones", "importar canciones de osu", "Carpeta osu!stable y biblioteca"),
            new("privacy", "Privacidad y Discord", "privacidad discord", "Qué muestras en Discord y modo básico/desactivado")
        };

        // Stopwords de escaso valor semántico. NUNCA incluye negaciones, direcciones ni comparaciones
        // ("no", "sin", "mas", "menos", "rapido", "lento", "izquierda", "derecha", "temprano", "tarde", "sacar", "quitar").
        private static readonly HashSet<string> Stopwords = new(StringComparer.Ordinal)
        {
            "el", "la", "los", "las", "un", "una", "unos", "unas", "de", "del", "al", "a", "en",
            "con", "para", "por", "mi", "mis", "tu", "tus", "su", "sus", "que", "me", "te", "se",
            "le", "lo", "como", "quiero", "necesito", "puedo", "tengo", "hay", "esta", "estan",
            "es", "son", "muy", "poco", "algo", "cuando", "donde", "cual", "the", "to", "my",
            "want", "how", "is", "are", "too", "very", "of", "in", "on", "for", "a", "an", "i"
        };

        // Normalización de expresiones coloquiales frecuentes en español/inglés hacia raíces canónicas
        private static readonly Dictionary<string, string> ColloquialExpansions = new(StringComparer.Ordinal)
        {
            ["na"] = "nada",
            ["nada"] = "nada",
            ["anda"] = "va",
            ["traba"] = "tirones lag rendimiento",
            ["traban"] = "tirones lag rendimiento",
            ["pega"] = "tirones lag rendimiento",
            ["pegan"] = "tirones lag rendimiento",
            ["tirones"] = "tirones lag rendimiento",
            ["lag"] = "lag rendimiento fps",
            ["laguea"] = "lag rendimiento fps",
            ["malo"] = "bajo rendimiento",
            ["tostadora"] = "bajo rendimiento",
            ["papa"] = "bajo rendimiento",
            ["chicas"] = "pequenas escala",
            ["chica"] = "pequenas escala",
            ["chiquitas"] = "pequenas escala",
            ["pequenas"] = "pequenas escala",
            ["pequenos"] = "pequenas escala",
            ["borroso"] = "borroso resolucion nitidez",
            ["pixelado"] = "borroso resolucion nitidez",
            ["atrasado"] = "atrasado offset desfase latencia",
            ["desfasado"] = "atrasado offset desfase latencia",
            ["desincronizado"] = "atrasado offset desfase latencia",
            ["ruido"] = "fuerte volumen",
            ["fuerte"] = "fuerte volumen",
            ["alto"] = "fuerte volumen",
            ["saco"] = "quitar desactivar",
            ["sacar"] = "quitar desactivar",
            ["apagar"] = "quitar desactivar",
            ["ocultar"] = "quitar desactivar privacidad",
            ["lns"] = "long notes",
            ["ln"] = "long notes",
            ["pc"] = "pc rendimiento",
            ["fps"] = "fps rendimiento",
            ["acc"] = "precision",
            ["ur"] = "precision error temporal",
            ["rpc"] = "discord",
            ["teclas"] = "teclas keybinds",
            ["botones"] = "teclas keybinds",
            ["canciones"] = "canciones mapas biblioteca",
            ["mapas"] = "canciones mapas biblioteca",
            ["temas"] = "tema apariencia colores"
        };

        /// <summary>
        /// Tokeniza y normaliza una consulta eliminando puntuación/stopwords sin valor,
        /// preservando negaciones, direcciones y comparaciones.
        /// </summary>
        public static string[] ExtractMeaningfulTokens(string normalizedQuery, out bool hasNegation, out bool hasDirectionLeft, out bool hasDirectionRight)
        {
            hasNegation = false;
            hasDirectionLeft = false;
            hasDirectionRight = false;
            if (string.IsNullOrWhiteSpace(normalizedQuery))
                return Array.Empty<string>();

            var clean = new StringBuilder(normalizedQuery.Length);
            for (int i = 0; i < normalizedQuery.Length; i++)
            {
                char c = normalizedQuery[i];
                if (char.IsLetterOrDigit(c) || c == '@' || c == ' ')
                    clean.Append(c);
                else
                    clean.Append(' ');
            }

            string[] raw = clean.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var list = new List<string>(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                string tok = raw[i];
                if (tok is "no" or "sin" or "nunca" or "quitar" or "sacar" or "saco" or "desactivar" or "apagar" or "ocultar")
                    hasNegation = true;
                if (tok is "izquierda" or "izquierdo" or "left")
                    hasDirectionLeft = true;
                if (tok is "derecha" or "derecho" or "right")
                    hasDirectionRight = true;

                if (Stopwords.Contains(tok))
                    continue;

                list.Add(tok);
            }

            // Si todos los tokens eran stopwords (ej. "como"), devolver los originales
            return list.Count > 0 ? list.ToArray() : raw;
        }

        public static string ExpandColloquialToken(string token) =>
            ColloquialExpansions.TryGetValue(token, out var exp) ? exp : token;

        /// <summary>
        /// Distancia de Damerau-Levenshtein acotada (soporta transposiciones como "metronmo" -> "metronomo",
        /// sustituciones como "regresiba" -> "regresiva", "pantaya" -> "pantalla").
        /// Retorna maxDist + 1 si supera el umbral.
        /// </summary>
        public static int BoundedDamerauLevenshtein(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int maxDist)
        {
            int n = a.Length;
            int m = b.Length;
            if (Math.Abs(n - m) > maxDist) return maxDist + 1;
            if (n == 0) return m <= maxDist ? m : maxDist + 1;
            if (m == 0) return n <= maxDist ? n : maxDist + 1;
            if (n > 32 || m > 32) return maxDist + 1;

            Span<int> d = stackalloc int[(n + 1) * (m + 1)];
            int stride = m + 1;
            for (int i = 0; i <= n; i++) d[i * stride] = i;
            for (int j = 0; j <= m; j++) d[j] = j;

            for (int i = 1; i <= n; i++)
            {
                int rowMin = maxDist + 1;
                for (int j = 1; j <= m; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    int del = d[(i - 1) * stride + j] + 1;
                    int ins = d[i * stride + (j - 1)] + 1;
                    int sub = d[(i - 1) * stride + (j - 1)] + cost;
                    int val = del < ins ? (del < sub ? del : sub) : (ins < sub ? ins : sub);
                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    {
                        int trans = d[(i - 2) * stride + (j - 2)] + cost;
                        if (trans < val) val = trans;
                    }
                    d[i * stride + j] = val;
                    if (val < rowMin) rowMin = val;
                }
                if (rowMin > maxDist) return maxDist + 1;
            }
            return d[n * stride + m];
        }

        /// <summary>
        /// Construye el perfil semántico completo (nombres cotidianos, descripción para principiantes,
        /// aclaración técnica/consecuencias, síntomas, objetivos y coloquialismos) para cada ajuste real.
        /// </summary>
        public static SettingSemanticProfile BuildSemanticProfile(string displayName, SettingCategoryId category)
        {
            string n = SettingsRegistry.Normalize(displayName);
            string baseCat = SettingsRegistry.GetCategoryTitle(category);

            // --- BIBLIOTECA ---
            if (n.Contains("sincronizar puntuaciones"))
                return new("Sincronización local de puntuaciones de osu!",
                    "Lee automáticamente tus puntuaciones de osu!stable y replays .osr en modo solo lectura para analizarlos en Nullscent.",
                    "Nunca modifica archivos de osu! ni accede a contraseñas, tokens o cuentas online.",
                    "Biblioteca › Puntuaciones externas",
                    new[] { "scores.db", "puntuaciones osu", "osu stable scores", "replays externos", "unified scores" },
                    new[] { "ver mis puntuaciones de osu", "traer mis scores de osu", "analizar partidas de osu" },
                    new[] { "conectar puntuaciones de osu", "sincronizar scores", "importar puntuaciones" },
                    new[] { "puntuaciones", "scores", "osu", "stable", "lazer", "replays", "sincronizar" });

            if (n.Contains("recomendaciones de practica"))
                return new("Recomendaciones locales de práctica",
                    "Muestra sugerencias opcionales basadas en tu historial reciente (subir/bajar velocidad, secciones LN o mapas similares).",
                    "100% local sin internet ni IA externa; nunca cambia ajustes automáticamente.",
                    "Biblioteca › Práctica",
                    new[] { "recomendaciones", "sugerencias", "entrenamiento inteligente", "practice recommendations" },
                    new[] { "que deberia practicar", "sugerencias de mapas", "consejos de entrenamiento" },
                    new[] { "activar recomendaciones", "desactivar recomendaciones" },
                    new[] { "recomendaciones", "sugerencias", "practica", "consejos", "mapas" });

            if (n.Contains("asistente de conexion"))
                return new("Asistente de conexión con osu!",
                    "Abre la pantalla guiada para conectar tus puntuaciones de osu!stable, importar replays .osr de osu!lazer y ver el estado de sincronización.",
                    "Explica cada paso sin términos técnicos y te permite importar múltiples archivos .osr.",
                    "Biblioteca › Conexión",
                    new[] { "conectar osu", "asistente osu", "importar osr", "osu lazer replays" },
                    new[] { "como conecto osu", "como importo replays", "quiero usar mis partidas de osu" },
                    new[] { "conectar con osu", "importar replays", "ver estado de sincronizacion" },
                    new[] { "conectar", "osu", "asistente", "importar", "osr", "lazer", "stable" });

            if (n.Contains("ruta de osu"))
                return new("Importar canciones de osu!",
                    "Conecta tu carpeta de osu!stable para usar tus canciones y skins sin copiarlas ni modificarlas.",
                    "Acceso estrictamente de solo lectura: Nullscent nunca altera tu instalación de osu!.",
                    "Biblioteca › Proveedores",
                    new[] { "osu!stable", "importar canciones", "carpeta canciones", "biblioteca osu", "songs folder" },
                    new[] { "no encuentro mis canciones", "no aparecen mis mapas", "lista vacia", "sin canciones" },
                    new[] { "importar canciones de osu", "traer mis mapas", "conectar osu", "usar mis skins de osu" },
                    new[] { "canciones", "mapas", "osu", "importar", "carpeta" });

            if (n.Contains("canal de actualizaciones"))
                return new("Canal de versiones",
                    "Elige si prefieres recibir versiones Estables, Alpha o Tester.",
                    "Cambiar de canal no borra tus configuraciones ni puntuaciones.",
                    "Biblioteca › Actualizaciones",
                    new[] { "update channel", "tester", "alpha", "stable" },
                    Array.Empty<string>(),
                    new[] { "probar novedades", "recibir actualizaciones" },
                    new[] { "version", "actualizar", "beta" });

            if (n.Contains("actualizaciones"))
                return new("Buscar actualizaciones",
                    "Comprueba manualmente si existe una versión más nueva de Nullscent.",
                    "Nunca descarga actualizaciones mientras estás jugando.",
                    "Biblioteca › Actualizaciones",
                    new[] { "check updates", "actualizar juego" },
                    Array.Empty<string>(),
                    new[] { "actualizar nullscent", "nueva version" },
                    new[] { "update", "version" });

            if (n.Contains("carpeta de logs"))
                return new("Abrir registros de errores",
                    "Abre la carpeta donde se guardan los archivos de registro (nullscent_log.txt).",
                    "Útil si necesitas reportar un fallo o compartir un diagnóstico.",
                    "Biblioteca › Diagnóstico",
                    new[] { "logs", "diagnostico", "errores" },
                    new[] { "se cerro el juego", "crashea", "reportar error" },
                    new[] { "ver logs", "enviar registro" },
                    new[] { "log", "crash", "bug" });

            // --- PANTALLA ---
            if (n.Contains("modo de pantalla"))
                return new("Ventana o pantalla completa",
                    "Elige entre Ventana, Sin bordes o Pantalla completa exclusiva.",
                    "Pantalla completa exclusiva suele ofrecer menor latencia; Sin bordes facilita cambiar de ventana con Alt+Tab.",
                    "Pantalla › Ventana",
                    new[] { "fullscreen", "borderless", "windowed", "pantalla completa", "sin bordes", "ventana" },
                    new[] { "no ocupa toda la pantalla", "quiero pantalla completa" },
                    new[] { "jugar en toda la pantalla", "pantalla completa", "cambiar ventana" },
                    new[] { "pantalla", "pantaya", "completa", "ventana", "bordes" });

            if (n.Contains("resolucion") && category == SettingCategoryId.Display)
                return new("Tamaño y nitidez de pantalla",
                    "Define el ancho y alto en píxeles con los que se dibuja el juego.",
                    "Usar la resolución nativa de tu monitor evita que la imagen se vea borrosa.",
                    "Pantalla › Resolución",
                    new[] { "resolution", "1080p", "720p", "800x600", "4:3", "16:9" },
                    new[] { "el juego se ve borroso", "se ve pixelado", "pantalla pequena", "no veo bien" },
                    new[] { "mejorar nitidez", "cambiar tamano ventana", "bajar resolucion para fps" },
                    new[] { "borroso", "nitidez", "pixeles", "tamano" });

            if (n.Contains("mostrar fps"))
                return new("Contador de FPS",
                    "Muestra los fotogramas por segundo y el frametime en la esquina inferior derecha.",
                    "Pulsa F11 para abrir estadísticas detalladas de rendimiento.",
                    "Pantalla › Rendimiento",
                    new[] { "fps counter", "frametime", "f11", "rendimiento" },
                    new[] { "ver cuantos fps tengo", "el juego va lento" },
                    new[] { "medir rendimiento", "ver fps" },
                    new[] { "fps", "ms", "fluidez" });

            if (n.Contains("limite de fps"))
                return new("Límite de FPS y VSync",
                    "Controla cuántos fotogramas por segundo genera el juego o si se sincroniza con tu monitor (VSync).",
                    "VSync evita cortes en la imagen pero puede añadir algo de latencia; Sin límite reduce el frametime al mínimo.",
                    "Pantalla › Rendimiento",
                    new[] { "fps limit", "vsync", "framerate", "sin limite", "uncapped", "vrr" },
                    new[] { "el juego va lento", "el juego se traba", "tengo pocos fps", "me da lag", "tengo tirones", "cortes en la imagen" },
                    new[] { "mejorar el rendimiento", "subir fps", "reducir lag", "quitar tirones" },
                    new[] { "fps", "vsync", "lag", "tirones", "lento", "rendimiento", "pc" });

            if (n.Contains("backend") && !n.Contains("estado"))
                return new("Motor de presentación gráfica",
                    "Elige cómo Direct3D 11 entrega cada fotograma al monitor (Flip Model, Hybrid o Legacy DXGI).",
                    "Flip Model es el recomendado por menor latencia. Requiere reiniciar Nullscent para aplicarse.",
                    "Pantalla › Presentación",
                    new[] { "dxgi", "flip model", "legacy dxgi", "presentacion", "renderer" },
                    new[] { "el juego se traba", "pantalla negra", "tengo pocos fps", "latencia grafica" },
                    new[] { "mejorar estabilidad grafica", "compatibilidad gpu antigua" },
                    new[] { "dxgi", "flip", "graficos", "gpu" });

            if (n.Contains("escala") && (category == SettingCategoryId.Display || category == SettingCategoryId.Appearance))
                return new("Tamaño de textos y botones",
                    "Agranda o reduce el tamaño de todos los textos, botones y paneles de la interfaz.",
                    "No afecta el tamaño de las notas ni el área de juego.",
                    "Pantalla › Legibilidad",
                    new[] { "ui scale", "escala interfaz", "tamano letra", "zoom ui", "texto grande" },
                    new[] { "las letras son muy pequenas", "letras chicas", "no veo bien", "no entiendo los textos", "texto borroso" },
                    new[] { "aumentar tamano de textos", "leer mejor los menus" },
                    new[] { "letras", "texto", "chicas", "pequenas", "grande", "leer", "idioma" });

            // --- APARIENCIA ---
            if (n.Contains("movimiento reducido"))
                return new("Reducir animaciones de interfaz",
                    "Desactiva animaciones decorativas y transiciones en los menús.",
                    "Útil si prefieres menos distracciones visuales o quieres aligerar la carga gráfica en equipos modestos.",
                    "Apariencia › Accesibilidad",
                    new[] { "reduced motion", "menos animaciones", "rendimiento menus" },
                    new[] { "el juego va lento", "tengo un pc malo", "pc lento", "me marean animaciones" },
                    new[] { "mejorar el rendimiento", "reducir carga grafica" },
                    new[] { "animaciones", "pc", "lento", "efectos" });

            if (n.Contains("tema") || n.Contains("color"))
                return new("Colores y tema de menús",
                    "Personaliza la paleta de colores de los menús, selector de canciones y ajustes.",
                    "Puedes previsualizar temas sin guardar y restaurar el tema verde oscuro predeterminado en cualquier momento.",
                    "Apariencia › Temas",
                    new[] { "theme", "colores", "modo claro", "modo oscuro", "paleta" },
                    new[] { "no me gustan los colores", "muy oscuro", "muy brillante" },
                    new[] { "cambiar como se ve el juego", "personalizar interfaz" },
                    new[] { "tema", "colores", "apariencia", "oscuro", "claro" });

            // --- SKIN Y EFECTOS ---
            if (n.Contains("skin activa") || n == "skin")
                return new("Aspecto de notas y receptores",
                    "Cambia el aspecto visual de las notas, Long Notes, receptores y efectos de juego.",
                    "Incluye las skins integradas Bars y Circles, más tus skins de osu!mania vinculadas o importadas.",
                    "Skin y efectos › Skin",
                    new[] { "skin", "aspecto notas", "barras", "circulos", "bars", "circles" },
                    new[] { "no me gustan las notas", "no distingo las notas" },
                    new[] { "cambiar como se ven las notas", "instalar skin", "cambiar aspecto" },
                    new[] { "skin", "notas", "barras", "circulos", "aspecto" });

            if (n.Contains("bajo rendimiento") || n.Contains("my pc sucks") || n.Contains("efectos reducidos"))
                return new("Modo PC de bajos recursos",
                    "Reduce efectos visuales secundarios durante gameplay para mejorar la fluidez.",
                    "No cambia el timing, las ventanas de juicio ni la puntuación.",
                    "Skin y efectos › Rendimiento",
                    new[] { "low spec", "pc malo", "rendimiento", "quitar efectos" },
                    new[] { "el juego va lento", "el juego se traba", "tengo un pc malo", "pc lento", "me da lag", "se pega", "tengo tirones" },
                    new[] { "mejorar el rendimiento", "reducir carga grafica", "ganar fps" },
                    new[] { "pc", "malo", "lento", "lag", "tirones", "fps", "efectos" });

            if (n.Contains("iluminacion") || n.Contains("hit lighting"))
                return new("Destellos al golpear notas",
                    "Muestra brillos visuales en los receptores al acertar notas.",
                    "Desactivarlo mejora la visibilidad en mapas densos y reduce ligeramente el trabajo gráfico.",
                    "Skin y efectos › Efectos",
                    new[] { "hit lighting", "destellos", "brillos", "efectos graficos" },
                    new[] { "el juego va lento", "muchos efectos", "me distraen las luces", "tengo un pc malo" },
                    new[] { "reducir carga grafica", "mejorar visibilidad" },
                    new[] { "luces", "brillos", "efectos", "lag" });

            if (n.Contains("tamano del cursor"))
                return new("Tamaño del puntero",
                    "Cambia el tamaño del cursor cargado por la skin actual (de 0,10x a 2,00x).",
                    "Se aplica inmediatamente sin reiniciar.",
                    "Skin y efectos › Cursor",
                    new[] { "cursor size", "puntero", "raton" },
                    new[] { "cursor muy pequeno", "cursor muy grande", "no veo el cursor" },
                    new[] { "cambiar tamano cursor" },
                    new[] { "cursor", "mouse", "raton", "puntero" });

            // --- CONTROLES ---
            if (n.Contains("asignar teclas") || n.Contains("keybind") || n.Contains("configurar teclas"))
                return new("Teclas para jugar (4K–7K)",
                    "Elige qué teclas de tu teclado corresponden a cada columna en 4K, 5K, 6K y 7K.",
                    "Haz clic en una columna y pulsa la tecla que quieras asignar.",
                    "Controles › Teclado",
                    new[] { "keybinds", "teclas", "controles", "4k", "7k", "botones" },
                    new[] { "no me gustan las teclas", "teclas incomodas" },
                    new[] { "quiero cambiar las teclas", "configurar mis teclas", "cambiar controles" },
                    new[] { "teclas", "teclado", "controles", "botones", "keybinds" });

            if (n.Contains("raw input") || n.Contains("entrada directa"))
                return new("Entrada directa de teclado",
                    "Lee las pulsaciones directamente desde Windows para reducir la latencia de entrada.",
                    "Recomendado para máxima precisión temporal.",
                    "Controles › Entrada",
                    new[] { "raw input", "latencia teclado", "input lag" },
                    new[] { "las teclas responden tarde", "input lag" },
                    new[] { "reducir latencia de teclas" },
                    new[] { "raw", "input", "teclado", "latencia" });

            if (n.Contains("tecla windows"))
                return new("Bloquear tecla Windows al jugar",
                    "Evita que se abra el menú Inicio si pulsas la tecla Windows por accidente durante una partida.",
                    "Solo bloquea la tecla durante gameplay activo; en los menús funciona normal.",
                    "Controles › Protección",
                    new[] { "windows key", "tecla win", "bloquear windows" },
                    new[] { "se minimiza el juego", "aprieto windows sin querer" },
                    new[] { "evitar salir de la partida" },
                    new[] { "windows", "minimizar", "accidente" });

            // --- JUGABILIDAD ---
            if (n.Contains("velocidad de desplazamiento"))
                return new("Velocidad visual de las notas (Scroll)",
                    "Controla qué tan rápido se desplazan las notas por la pantalla (escala 1 a 40 compatible con osu!mania).",
                    "Aclaración: 28 aquí equivale al 28 efectivo de osu!mania (~410 ms). NO cambia la velocidad de la canción. También puedes ajustarlo en partida con F3 y F4.",
                    "Jugabilidad › Lectura",
                    new[] { "scroll speed", "velocidad notas", "velocidad de scroll", "f3", "f4" },
                    new[] { "las notas bajan muy rapido", "las notas bajan muy lento", "notas muy rapidas", "notas muy lentas", "no alcanzo a leer" },
                    new[] { "hacer que las notas bajen mas lento", "subir velocidad de notas", "leer mejor" },
                    new[] { "notas", "scroll", "rapido", "lento", "bajan", "caen", "velocidad" });

            if (n.Contains("desplazamiento hacia abajo"))
                return new("Dirección de las notas (Downscroll / Upscroll)",
                    "Elige si las notas caen hacia abajo (Downscroll) o suben hacia arriba (Upscroll).",
                    "Si desactivas 'Usar dirección de la skin', tu elección manual siempre tiene prioridad.",
                    "Jugabilidad › Lectura",
                    new[] { "downscroll", "upscroll", "direccion notas" },
                    new[] { "las notas van al reves", "quiero upscroll", "quiero downscroll" },
                    new[] { "cambiar direccion de las notas" },
                    new[] { "arriba", "abajo", "downscroll", "upscroll" });

            if (n.Contains("reglas de juego"))
                return new("Perfil Classic vs Lazer",
                    "Classic usa puntuación ScoreV1 y juicios combinados en Long Notes; Lazer usa puntuación normalizada y juicios separados.",
                    "Los récords locales de Classic y Lazer se guardan por separado.",
                    "Jugabilidad › Reglas",
                    new[] { "ruleset", "classic", "lazer", "scorev1", "scorev2", "long notes" },
                    new[] { "juicios de long notes", "practicar lns", "quiero practicar lns" },
                    new[] { "cambiar reglas de puntuacion", "practicar long notes" },
                    new[] { "classic", "lazer", "lns", "reglas", "puntuacion" });

            if (n.Contains("perdida de vida"))
                return new("Drenaje de vida (Modo práctica sin muerte)",
                    "Activa o desactiva la posibilidad de fallar el mapa cuando cometes muchos errores.",
                    "Desactivado = modo práctica (puedes terminar cualquier mapa sin morir).",
                    "Jugabilidad › Dificultad",
                    new[] { "hp drain", "no fail", "morir", "fallar mapa" },
                    new[] { "muero muy rapido", "no puedo terminar el mapa" },
                    new[] { "practicar sin morir", "activar modo hardcore" },
                    new[] { "vida", "hp", "morir", "fallar" });

            // --- PRÁCTICA ---
            if (n.Contains("metronomo"))
                return new("Metrónomo sincronizado con el ritmo",
                    "Reproduce sonidos regulares sincronizados con el BPM real de la canción para ayudarte a mantener el tempo.",
                    "Atajo rápido durante la partida: Shift+M. No acumula desfase respecto al audio.",
                    "Práctica › Ritmo",
                    new[] { "metronome", "bpm", "ritmo", "tempo", "pulso", "shift+m" },
                    new[] { "pierdo el ritmo", "me adelanto", "me atraso" },
                    new[] { "quiero escuchar el ritmo", "seguir el tempo", "practicar ritmo" },
                    new[] { "metronomo", "metronmo", "ritmo", "tempo", "bpm", "click", "pulso" });

            if (n.Contains("cuenta regresiva"))
                return new("Cuenta regresiva antes de empezar",
                    "Muestra una espera visual (1 a 5 segundos) antes de que arranque la música y bajen las notas.",
                    "Ideal para colocar las manos antes de empezar un mapa o repetir un segmento A–B. No altera las ventanas de juicio.",
                    "Práctica › Preparación",
                    new[] { "countdown", "espera", "prepararme", "lead-in", "3 2 1" },
                    new[] { "empieza muy rapido", "no me da tiempo a poner las manos" },
                    new[] { "quiero tiempo para prepararme", "espera antes de empezar", "cuenta atras" },
                    new[] { "cuenta", "regresiva", "regresiba", "countdown", "tiempo", "prepararme", "espera" });

            if (n.Contains("retry"))
                return new("Reinicio automático (Smart Auto Retry)",
                    "Reinicia automáticamente el mapa o segmento cuando superas tu límite de errores o bajas de tu precisión objetivo.",
                    "Desactivado por defecto. Incluye periodo de gracia para evitar reinicios falsos. Pulsa Alt+R en partida para cancelarlo.",
                    "Práctica › Auto Retry",
                    new[] { "smart auto retry", "auto retry", "reiniciar automatico", "alt+r" },
                    new[] { "quiero reiniciar cuando fallo", "reiniciar al fallar", "muchos misses" },
                    new[] { "reiniciar automaticamente al cometer errores", "entrenar fc" },
                    new[] { "retry", "reiniciar", "fallo", "errores", "misses", "automatico" });

            if (n.Contains("progresiva") || n.Contains("velocidad progresiva"))
                return new("Velocidad progresiva (entrenamiento adaptativo)",
                    "Permite jugar una canción más lento o más rápido y sube la velocidad automáticamente entre intentos cuando cumples tu precisión.",
                    "Aclaración: a diferencia de la velocidad de scroll, modifica el ritmo real de la canción. También puedes usar F8/F9 para repetir una parte.",
                    "Práctica › Velocidad y Segmentos",
                    new[] { "progressive rate", "velocidad de reproduccion", "rate", "mas lento", "mas rapido", "ab loop", "segmentos" },
                    new[] { "la cancion va muy rapido", "quiero jugar mas lento", "quiero bajar velocidad", "quiero mejorar poco a poco" },
                    new[] { "practicar mas lento", "subir velocidad poco a poco", "repetir una parte", "practicar una parte" },
                    new[] { "cancion", "musica", "velocidad", "rate", "lento", "rapido", "progresiva", "poco", "repetir", "parte", "segmento", "loop" });

            if (n.Contains("columnas") || n.Contains("excluir columnas"))
                return new("Práctica por columnas o manos",
                    "Resalta solo las teclas que quieres entrenar (mano izquierda, mano derecha o todas) y atenúa el resto.",
                    "Aclaración: si activas 'Excluir columnas', las columnas atenuadas no se juzgan y el intento se marca como reglas modificadas (no cuenta para récords normales).",
                    "Práctica › Columnas",
                    new[] { "column practice", "mano izquierda", "mano derecha", "una mano", "teclas especificas" },
                    new[] { "me cuesta la mano izquierda", "me cuesta la mano derecha" },
                    new[] { "quiero practicar una mano", "quiero practicar la mano izquierda", "quiero practicar la mano derecha" },
                    new[] { "mano", "izquierda", "derecha", "columnas", "dedos" },
                    ModifiesScoringRules: n.Contains("excluir"));

            if (n.Contains("perfil de practica") || n.Contains("acciones de perfil"))
                return new("Perfiles de práctica guardados",
                    "Guarda y alterna conjuntos de ajustes de práctica sin alterar tu pantalla ni audio global.",
                    "Puedes vincular un perfil distinto para 4K y 7K, y repetir secciones difíciles con F8 (A) y F9 (B).",
                    "Práctica › Perfiles y Segmentos",
                    new[] { "practice profiles", "perfiles", "segmentos", "bookmarks", "ab loop", "f8", "f9" },
                    Array.Empty<string>(),
                    new[] { "quiero practicar una parte", "quiero repetir una parte", "guardar configuracion practica" },
                    new[] { "perfil", "practica", "parte", "repetir", "bucle", "segmento", "bookmark" });

            // --- HUD ---
            if (n.Contains("barra de precision") || n.Contains("tamano de la barra"))
                return new("Indicador de error temporal (Hit Error Bar)",
                    "Muestra en tiempo real si golpeas demasiado temprano (izquierda) o demasiado tarde (derecha).",
                    "Herramienta clave para calibrar tu offset y mejorar tu precisión.",
                    "HUD › Precisión",
                    new[] { "hit error bar", "score meter", "temprano", "tarde", "timing", "early", "late" },
                    new[] { "quiero saber si presiono muy temprano", "no se si voy temprano o tarde" },
                    new[] { "mejorar mi precision", "ver error temporal", "calibrar ritmo" },
                    new[] { "temprano", "tarde", "precision", "barra", "error", "timing" });

            if (n.Contains("overlay de teclas") || n.Contains("estilo del overlay") || n.Contains("posicion del overlay") || n.Contains("kps") || n.Contains("escala del overlay"))
                return new("Visualizador de teclas (Key Overlay)",
                    "Muestra en pantalla las teclas que presionas en tiempo real y tus pulsaciones por segundo (KPS).",
                    "Puedes elegir mostrarlo siempre, solo en replays o desactivarlo.",
                    "HUD › Key Overlay",
                    new[] { "key overlay", "kps", "teclas en pantalla", "pulsaciones" },
                    Array.Empty<string>(),
                    new[] { "quiero ver las teclas que presiono", "ver mis pulsaciones", "ver kps" },
                    new[] { "teclas", "presiono", "overlay", "kps", "pulsaciones" });

            if (n.Contains("estadisticas en vivo") || n.Contains("contadores de practica"))
                return new("Panel de precisión y estadísticas en vivo",
                    "Muestra tu precisión, Unstable Rate (UR), ratio MA:PA, pausas e intentos en tiempo real.",
                    "También puedes revisar tus partidas anteriores y competir contra tu Ghost Replay desde Resultados o Song Select (G).",
                    "HUD › Estadísticas",
                    new[] { "live stats", "precision", "ur", "mapa", "historial", "replays", "ghost replay" },
                    Array.Empty<string>(),
                    new[] { "quiero ver mi precision", "mejorar mi precision", "ver como jugue antes", "competir contra mi partida anterior" },
                    new[] { "precision", "estadisticas", "ur", "replays", "ghost", "historial", "antes", "partida" });

            if (n.Contains("editor visual de hud") || n.Contains("preset de hud") || n.Contains("presets hud"))
                return new("Personalizar interfaz de juego (HUD)",
                    "Mueve, escala o activa elementos del HUD con el ratón o las flechas del teclado.",
                    "Incluye presets listos para usar (Minimalista, Competitivo, Análisis, Práctica).",
                    "HUD › Editor y Presets",
                    new[] { "hud editor", "mover interfaz", "personalizar hud", "widgets" },
                    new[] { "me estorban elementos en pantalla" },
                    new[] { "personalizar mi pantalla", "mover elementos del juego" },
                    new[] { "hud", "editor", "widgets", "mover", "pantalla" });

            // --- AUDIO ---
            if (n.Contains("volumen de hitsounds"))
                return new("Volumen de sonido de las notas (Hitsounds)",
                    "Controla qué tan fuerte suenan las notas al golpearlas, de forma independiente a la música.",
                    "Sube este control si escuchas la música pero no escuchas el sonido de tus golpes.",
                    "Audio › Volúmenes",
                    new[] { "hitsound volume", "sonido notas", "efectos", "sfx" },
                    new[] { "no escucho las notas", "no escucho na", "no suenan los golpes" },
                    new[] { "escuchar mejor las notas", "subir hitsounds" },
                    new[] { "notas", "escucho", "sonido", "hitsounds", "golpes", "volumen" });

            if (n.Contains("volumen de musica"))
                return new("Volumen de la canción",
                    "Ajusta qué tan fuerte suena la música en los menús y durante las partidas.",
                    "Independiente del volumen de hitsounds y del volumen general.",
                    "Audio › Volúmenes",
                    new[] { "music volume", "volumen cancion", "musica" },
                    new[] { "la musica esta muy fuerte", "mucho ruido", "no escucho nada", "no escucho na" },
                    new[] { "bajar la musica", "cambiar el sonido" },
                    new[] { "musica", "cancion", "fuerte", "ruido", "volumen", "sonido" });

            if (n.Contains("volumen general") || n.Contains("maestro"))
                return new("Volumen general",
                    "Sube o baja todo el sonido de Nullscent al mismo tiempo (música, hitsounds y efectos).",
                    "También puedes ajustarlo en cualquier momento desde la barra lateral de volumen.",
                    "Audio › Volúmenes",
                    new[] { "master volume", "volumen total", "sonido general" },
                    new[] { "mucho ruido", "no escucho nada", "no escucho na", "esta muy fuerte" },
                    new[] { "cambiar el sonido", "bajar volumen" },
                    new[] { "volumen", "sonido", "ruido", "fuerte", "audio" });

            if (n.Contains("asistente de calibracion") || n.Contains("calibracion de offset"))
                return new("Asistente interactivo de offset",
                    "Abre una pantalla guiada con metrónomo para medir tu desfase real de audio/bluetooth golpeando al ritmo.",
                    "Calcula automáticamente el offset recomendado usando la mediana de tus golpes y te permite probarlo al instante.",
                    "Audio › Sincronización",
                    new[] { "offset wizard", "calibrar offset", "calibrador", "ayuda offset", "bluetooth", "sincronizar" },
                    new[] { "no se que offset poner", "el sonido va atrasado", "golpeo tarde", "golpeo temprano", "calibrar audio" },
                    new[] { "calibrar offset", "ayuda para ajustar offset", "sincronizar sonido" },
                    new[] { "calibrar", "asistente", "ayuda", "offset", "bluetooth", "atrasado", "sincronizar" });

            if (n.Contains("offset"))
                return new("Sincronización de audio (Offset)",
                    "Ajusta el desfase en milisegundos entre la música y las notas si sientes que el sonido llega antes o después.",
                    "Valores positivos adelantan el audio; valores negativos lo retrasan. No modifica las ventanas de juicio.",
                    "Audio › Sincronización",
                    new[] { "audio offset", "global offset", "desfase", "latencia audio", "sincronizacion" },
                    new[] { "el sonido va atrasado", "el audio va atrasado", "desincronizado", "notas fuera de ritmo" },
                    new[] { "sincronizar audio", "corregir desfase", "ajustar latencia" },
                    new[] { "atrasado", "adelantado", "offset", "desfase", "sonido", "audio", "latencia" });

            // --- INTEGRACIONES ---
            if (n.Contains("discord rich presence"))
                return new("Privacidad y actividad en Discord",
                    "Elige si Nullscent muestra en Discord a qué estás jugando: Desactivado, Básico (sin mapa) o Detallado.",
                    "Viene desactivado por defecto. Cambiar a Desactivado limpia tu estado en Discord al instante sin reiniciar.",
                    "Integraciones › Privacidad",
                    new[] { "discord rpc", "rich presence", "privacidad discord", "ocultar actividad" },
                    new[] { "no quiero que discord muestre lo que juego", "como saco discord", "quitar discord" },
                    new[] { "configurar mi privacidad", "desactivar discord", "activar discord" },
                    new[] { "discord", "privacidad", "mostrar", "ocultar", "sacar", "quitar", "rpc" });

            return new(displayName,
                SettingsRegistry.InferDescription(displayName, category),
                null,
                $"{baseCat}",
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>());
        }
    }
}
