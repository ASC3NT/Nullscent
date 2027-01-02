#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Nullscent.Rulesets.Mania.Difficulty;

namespace Nullscent.Beatmap
{
    /// <summary>
    /// Parser completo de archivos .osu (formato osu!mania, Mode = 3).
    /// Implementa el formato de beatmap según especificación osu!stable/osu!lazer.
    /// Soporta todas las secciones: [General], [Metadata], [Difficulty], [TimingPoints], [HitObjects].
    /// </summary>
    public static class BeatmapParser
    {
        /// <summary>
        /// Parsea un archivo .osu completo y retorna un objeto Beatmap.
        /// </summary>
        /// <param name="filePath">Ruta completa al archivo .osu</param>
        /// <returns>Beatmap parseado con todos los datos</returns>
        /// <exception cref="FileNotFoundException">Si el archivo no existe</exception>
        /// <exception cref="InvalidDataException">Si el archivo no es válido o no es modo mania</exception>
        public static Beatmap Parse(string filePath)
        {
            var beatmap = new Beatmap
            {
                FilePath = filePath,
                Directory = Path.GetDirectoryName(filePath) ?? string.Empty
            };

            byte[] bytes = File.ReadAllBytes(filePath);
            beatmap.Hash = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8);

            string currentSection = string.Empty;
            var hitObjectLines = new List<string>();
            var timingPointLines = new List<string>();

            while (reader.ReadLine() is { } rawLine)
            {
                var line = rawLine.Trim();

                // Eliminar comentarios inline si existen
                int commentIndex = line.IndexOf("//");
                if (commentIndex >= 0)
                {
                    line = line.Substring(0, commentIndex).Trim();
                }

                // Ignorar líneas vacías y comentarios
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                // Detectar cambio de sección
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    currentSection = line[1..^1];
                    continue;
                }

                // Parsear según sección actual
                switch (currentSection)
                {
                    case "General":
                        ParseGeneralLine(line, beatmap);
                        break;

                    case "Metadata":
                        ParseMetadataLine(line, beatmap);
                        break;

                    case "Difficulty":
                        ParseDifficultyLine(line, beatmap);
                        break;

                    case "Events":
                        ParseEventLine(line, beatmap);
                        break;

                    case "TimingPoints":
                        timingPointLines.Add(line);
                        break;

                    case "HitObjects":
                        hitObjectLines.Add(line);
                        break;
                }
            }

            // Validar que sea modo mania
            if (beatmap.Metadata.Mode != 3)
                throw new InvalidDataException($"Beatmap is not osu!mania mode (Mode = {beatmap.Metadata.Mode}). Only Mode = 3 is supported.");

            // Validar key count
            if (beatmap.KeyCount < 1 || beatmap.KeyCount > 18)
                throw new InvalidDataException($"Invalid key count: {beatmap.KeyCount}. Supported range: 1-18.");

            // Parsear timing points y ordenar
            beatmap.TimingPoints = ParseTimingPoints(timingPointLines).OrderBy(point => point.Offset).ToList();
            beatmap.Breaks.Sort((a, b) => a.StartTime.CompareTo(b.StartTime));

            Console.WriteLine($"[BeatmapParser] Parsing {hitObjectLines.Count} hit object lines for {beatmap.KeyCount}K");

            // Parsear hit objects, calcular columnas y SV, luego ordenar
            beatmap.HitObjects = ParseHitObjects(hitObjectLines, beatmap.KeyCount);
            beatmap.HitObjects.Sort((a, b) => a.Time.CompareTo(b.Time));
            foreach (HitObject hitObject in beatmap.HitObjects)
                hitObject.ScrollVelocity = beatmap.GetScrollVelocityAt(hitObject.Time);

            Console.WriteLine($"[BeatmapParser] Parsed {beatmap.HitObjects.Count} hit objects");

            return beatmap;
        }

        /// <summary>
        /// Parsea una línea de la sección [General].
        /// </summary>
        private static void ParseGeneralLine(string line, Beatmap beatmap)
        {
            var parts = line.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2) return;

            switch (parts[0])
            {
                case "AudioFilename":
                    beatmap.Metadata.AudioFilename = parts[1].Trim();
                    break;

                case "AudioLeadIn":
                    beatmap.Metadata.AudioLeadIn = ParseInt(parts[1]);
                    break;

                case "PreviewTime":
                    beatmap.Metadata.PreviewTime = ParseInt(parts[1]);
                    break;

                case "Mode":
                    beatmap.Metadata.Mode = ParseInt(parts[1]);
                    break;
            }
        }

        /// <summary>
        /// Parsea una línea de la sección [Metadata].
        /// </summary>
        private static void ParseMetadataLine(string line, Beatmap beatmap)
        {
            var parts = line.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2) return;

            switch (parts[0])
            {
                case "Title":
                    beatmap.Metadata.Title = parts[1];
                    break;

                case "TitleUnicode":
                    beatmap.Metadata.TitleUnicode = parts[1];
                    break;

                case "Artist":
                    beatmap.Metadata.Artist = parts[1];
                    break;

                case "ArtistUnicode":
                    beatmap.Metadata.ArtistUnicode = parts[1];
                    break;

                case "Creator":
                    beatmap.Metadata.Creator = parts[1];
                    break;

                case "Version":
                    beatmap.Metadata.Version = parts[1];
                    break;

                case "BeatmapSetID":
                    beatmap.Metadata.BeatmapSetID = ParseInt(parts[1]);
                    break;

                case "BeatmapID":
                    beatmap.Metadata.BeatmapID = ParseInt(parts[1]);
                    break;

                case "Source":
                    beatmap.Metadata.Source = parts[1];
                    break;

                case "Tags":
                    beatmap.Metadata.Tags = parts[1];
                    break;
            }
        }

        /// <summary>
        /// Parsea una línea de la sección [Difficulty].
        /// </summary>
        private static void ParseDifficultyLine(string line, Beatmap beatmap)
        {
            var parts = line.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2) return;

            switch (parts[0])
            {
                case "HPDrainRate":
                    beatmap.HPDrainRate = ParseFloat(parts[1]);
                    break;

                case "CircleSize":
                    beatmap.CircleSize = ParseFloat(parts[1]);
                    break;

                case "OverallDifficulty":
                    beatmap.OverallDifficulty = ParseFloat(parts[1]);
                    break;

                case "SliderMultiplier":
                    beatmap.SliderMultiplier = ParseFloat(parts[1]);
                    break;

                case "SliderTickRate":
                    beatmap.SliderTickRate = ParseFloat(parts[1]);
                    break;
            }
        }

        /// <summary>
        /// Parsea todas las líneas de [TimingPoints].
        /// Formato: offset,beatLength,meter,sampleSet,sampleIndex,volume,uninherited,effects
        /// </summary>
        private static void ParseEventLine(string line, Beatmap beatmap)
        {
            int firstComma = line.IndexOf(',');
            if (firstComma < 0) return;
            var eventType = line.AsSpan(0, firstComma).Trim();
            if (eventType.SequenceEqual("0") || eventType.Equals("Background", StringComparison.OrdinalIgnoreCase))
            {
                if (beatmap.Metadata.BackgroundFilename.Length > 0) return;
                var fields = line.AsSpan(firstComma + 1);
                int startSeparator = fields.IndexOf(',');
                if (startSeparator < 0) return;
                var asset = fields[(startSeparator + 1)..].TrimStart();
                int closingQuote = asset.Length > 0 && asset[0] == '"' ? asset[1..].IndexOf('"') : -1;
                if (closingQuote >= 0)
                    beatmap.Metadata.BackgroundFilename = asset.Slice(1, closingQuote).ToString();
                else if (!asset.IsEmpty)
                {
                    int separator = asset.IndexOf(',');
                    beatmap.Metadata.BackgroundFilename = (separator < 0 ? asset : asset[..separator]).Trim().ToString();
                }
                return;
            }

            // osu! [Events] break format: "2,<startTime>,<endTime>" or "Break,<startTime>,<endTime>"
            var parts = line.Split(',');
            if (parts.Length < 3) return;
            string type = parts[0].Trim();
            if (!type.Equals("2", StringComparison.Ordinal) &&
                !type.Equals("Break", StringComparison.OrdinalIgnoreCase))
                return;

            if (double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double start) &&
                double.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double end) &&
                double.IsFinite(start) && double.IsFinite(end))
            {
                beatmap.Breaks.Add(new BreakPeriod(start, Math.Max(start, end)));
            }
        }

        private static List<TimingPoint> ParseTimingPoints(List<string> lines)
        {
            var timingPoints = new List<TimingPoint>();

            foreach (var line in lines)
            {
                var parts = line.Split(',');
                if (parts.Length < 2) continue;

                var tp = new TimingPoint
                {
                    Offset = ParseDouble(parts[0]),
                    BeatLength = ParseDouble(parts[1]),
                    Meter = parts.Length > 2 ? ParseInt(parts[2]) : 4,
                    SampleSet = parts.Length > 3 ? ParseInt(parts[3]) : 0,
                    SampleIndex = parts.Length > 4 ? ParseInt(parts[4]) : 0,
                    Volume = parts.Length > 5 ? ParseInt(parts[5]) : 100,
                    Uninherited = parts.Length > 6 ? ParseInt(parts[6]) == 1 : true,
                    Effects = parts.Length > 7 ? ParseInt(parts[7]) : 0
                };

                timingPoints.Add(tp);
            }

            return timingPoints;
        }

        /// <summary>
        /// Parsea todas las líneas de [HitObjects].
        /// Formato: x,y,time,type,hitSound,endTime:extras (para LN) o extras (para normal note)
        /// </summary>
        private static List<HitObject> ParseHitObjects(List<string> lines, int keyCount)
        {
            var hitObjects = new List<HitObject>();

            foreach (var line in lines)
            {
                var parts = line.Split(',');
                if (parts.Length < 5) continue;

                var hitObject = new HitObject
                {
                    X = ParseInt(parts[0]),
                    Y = ParseInt(parts[1]),
                    Time = ParseInt(parts[2]),
                    Type = ParseInt(parts[3]),
                    HitSound = ParseInt(parts[4])
                };

                // Calcular columna según fórmula osu!mania: column = floor(x * keyCount / 512)
                hitObject.Column = (int)Math.Floor((double)hitObject.X * keyCount / 512.0);

                // Clamp columna al rango válido (safety)
                hitObject.Column = Math.Clamp(hitObject.Column, 0, keyCount - 1);

                // Parsear end time para long notes
                if (hitObject.IsLongNote && parts.Length > 5)
                {
                    // Formato oficial osu!mania LN: endTime:normalSet:additionSet:index:volume:filename
                    var endTimeParts = parts[5].Split(':');
                    hitObject.EndTime = ParseInt(endTimeParts[0]);
                    if (endTimeParts.Length > 1) hitObject.NormalSampleSet = ParseInt(endTimeParts[1]);
                    if (endTimeParts.Length > 2) hitObject.AdditionSampleSet = ParseInt(endTimeParts[2]);
                    if (endTimeParts.Length > 3) hitObject.CustomSampleIndex = ParseInt(endTimeParts[3]);
                    if (endTimeParts.Length > 4) hitObject.SampleVolume = ParseInt(endTimeParts[4]);
                    if (endTimeParts.Length > 5 && !string.IsNullOrWhiteSpace(endTimeParts[5]))
                        hitObject.SampleFileName = endTimeParts[5].Trim();
                }
                else
                {
                    hitObject.EndTime = hitObject.Time;

                    // Formato oficial osu!mania Tap: normalSet:additionSet:index:volume:filename
                    if (parts.Length > 5)
                    {
                        var extras = parts[5].Split(':');
                        if (extras.Length > 0) hitObject.NormalSampleSet = ParseInt(extras[0]);
                        if (extras.Length > 1) hitObject.AdditionSampleSet = ParseInt(extras[1]);
                        if (extras.Length > 2) hitObject.CustomSampleIndex = ParseInt(extras[2]);
                        if (extras.Length > 3) hitObject.SampleVolume = ParseInt(extras[3]);
                        if (extras.Length > 4 && !string.IsNullOrWhiteSpace(extras[4]))
                            hitObject.SampleFileName = extras[4].Trim();
                    }
                }

                hitObjects.Add(hitObject);
            }

            return hitObjects;
        }

        /// <summary>
        /// Parsea un int de forma segura con cultura invariante.
        /// </summary>
        private static int ParseInt(string value)
        {
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) 
                ? result 
                : 0;
        }

        /// <summary>
        /// Parsea un float de forma segura con cultura invariante.
        /// </summary>
        private static float ParseFloat(string value)
        {
            return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float result) 
                ? result 
                : 0f;
        }

        /// <summary>
        /// Parsea un double de forma segura con cultura invariante.
        /// </summary>
        private static double ParseDouble(string value)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double result) 
                ? result 
                : 0.0;
        }

        /// <summary>
        /// Carga los metadatos y timing points sin construir los objetos de gameplay.
        /// </summary>
        /// <param name="filePath">Ruta al archivo .osu</param>
        /// <returns>Beatmap con solo metadatos y difficulty cargados</returns>
        public static Beatmap ParseMetadataOnly(string filePath)
            => ReadForSongSelect(filePath, _ => (true, null)).Beatmap;

        internal static Beatmap ReadSongMedia(string path)
        {
            var map = new Beatmap { FilePath = path, Directory = Path.GetDirectoryName(path) ?? string.Empty };
            using var reader = new StreamReader(path, Encoding.UTF8);
            string section = string.Empty;
            while (reader.ReadLine() is { } raw)
            {
                string line = raw.Trim();
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    section = line[1..^1];
                    if (section == "HitObjects") break;
                }
                else if (section == "Events") ParseEventLine(line, map);
                else if (section == "General") ParseGeneralLine(line, map);
                else if (section == "Metadata") ParseMetadataLine(line, map);
            }
            return map;
        }

        internal static (Beatmap Beatmap, ManiaStarRatings? Stars) ReadForSongSelect(
            string filePath, Func<string, (bool Found, ManiaStarRatings? Stars)> findCachedRatings,
            bool skipNonMania = false)
        {
            var beatmap = new Beatmap
            {
                FilePath = filePath,
                Directory = Path.GetDirectoryName(filePath) ?? string.Empty
            };

            using var chart = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var buffer = new MemoryStream();
            if (skipNonMania)
            {
                // Probe the conventional header. If inconclusive, use the normal
                // parser rather than interpreting a missing or malformed mode.
                Span<byte> header = stackalloc byte[4096];
                int length = chart.ReadAtLeast(header, header.Length, false);
                using var probe = new StreamReader(new MemoryStream(header[..length].ToArray()), Encoding.UTF8);
                string? section = null;
                int? mode = null;
                while (probe.ReadLine() is { } line)
                {
                    int comment = line.IndexOf("//", StringComparison.Ordinal);
                    var clean = (comment < 0 ? line.AsSpan() : line.AsSpan(0, comment)).Trim();
                    if (clean.Length >= 2 && clean[0] == '[' && clean[^1] == ']')
                    {
                        if (section == "General" && mode is >= 0 and <= 2)
                        {
                            beatmap.Metadata.Mode = mode.Value;
                            return (beatmap, null);
                        }
                        section = clean[1..^1].ToString();
                    }
                    else if (section == "General")
                    {
                        int colon = clean.IndexOf(':');
                        if (colon >= 0 && clean[..colon].Trim().SequenceEqual("Mode"))
                            mode = int.TryParse(clean[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                                ? parsed : null;
                    }
                }
                buffer.Write(header[..length]);
            }
            chart.CopyTo(buffer);
            // Key the calculation by the exact bytes being parsed.
            beatmap.Hash = Convert.ToHexString(MD5.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length))).ToLowerInvariant();
            var cached = findCachedRatings(beatmap.Hash);
            buffer.Position = 0;
            using var reader = new StreamReader(buffer, Encoding.UTF8);
            string currentSection = string.Empty;
            int formatVersion = 14;

            int hitObjectCount = 0;
            int tapNoteCount = 0;
            int longNoteCount = 0;
            string? lastHitObjectLine = null;
            double lastPlayableTime = double.NegativeInfinity;
            var difficultyLines = cached.Found ? null : new List<string>();

            while (reader.ReadLine() is { } rawLine)
            {
                var line = rawLine.Trim();

                // Eliminar comentarios inline si existen
                int commentIndex = line.IndexOf("//");
                if (commentIndex >= 0)
                {
                    line = line.Substring(0, commentIndex).Trim();
                }

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                const string versionPrefix = "osu file format v";
                if (currentSection.Length == 0 && line.StartsWith(versionPrefix, StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(line.AsSpan(versionPrefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out int version))
                {
                    formatVersion = version;
                    continue;
                }

                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    currentSection = line[1..^1];
                    continue;
                }

                switch (currentSection)
                {
                    case "General":
                        ParseGeneralLine(line, beatmap);
                        break;

                    case "Metadata":
                        ParseMetadataLine(line, beatmap);
                        break;

                    case "Difficulty":
                        ParseDifficultyLine(line, beatmap);
                        break;

                    case "Events":
                        ParseEventLine(line, beatmap);
                        break;

                    case "TimingPoints":
                        var parts = line.Split(',');
                        if (parts.Length >= 2)
                        {
                            var tp = new TimingPoint
                            {
                                Offset = ParseDouble(parts[0]),
                                BeatLength = ParseDouble(parts[1]),
                                Meter = parts.Length > 2 ? ParseInt(parts[2]) : 4,
                                SampleSet = parts.Length > 3 ? ParseInt(parts[3]) : 0,
                                SampleIndex = parts.Length > 4 ? ParseInt(parts[4]) : 0,
                                Volume = parts.Length > 5 ? ParseInt(parts[5]) : 100,
                                Uninherited = parts.Length > 6 ? ParseInt(parts[6]) == 1 : true,
                                Effects = parts.Length > 7 ? ParseInt(parts[7]) : 0
                            };
                            beatmap.TimingPoints.Add(tp);
                        }
                        break;

                    case "HitObjects":
                        hitObjectCount++;
                        if (IsLongNoteHitObjectLine(line))
                            longNoteCount++;
                        else
                            tapNoteCount++;
                        lastHitObjectLine = line;
                        lastPlayableTime = Math.Max(lastPlayableTime, ReadPlayableEndTime(line));
                        difficultyLines?.Add(line);
                        break;
                }
            }

            // Ordenar los timing points para el cálculo correcto de BPM ponderado
            beatmap.TimingPoints = beatmap.TimingPoints.OrderBy(point => point.Offset).ToList();
            if (double.IsFinite(lastPlayableTime))
                beatmap.MetadataLastPlayableTime = lastPlayableTime;

            // Extraer metadatos rápidos de objetos sin instanciar la lista completa de HitObjects
            if (hitObjectCount > 0 && lastHitObjectLine != null)
            {
                var lastParts = lastHitObjectLine.Split(',');
                if (lastParts.Length >= 5)
                {
                    int lastTime = ParseInt(lastParts[2]);
                    int lastType = ParseInt(lastParts[3]);
                    int lastEndTime = lastTime;

                    bool isLN = (lastType & 128) != 0;
                    if (isLN && lastParts.Length > 5)
                    {
                        var endTimeParts = lastParts[5].Split(':');
                        lastEndTime = ParseInt(endTimeParts[0]);
                    }

                    beatmap.QuickTotalLength = lastEndTime + 188;
                }
                beatmap.QuickObjectCount = hitObjectCount;
                beatmap.QuickTapCount = tapNoteCount;
                beatmap.QuickLongNoteCount = longNoteCount;
            }
            else
            {
                beatmap.QuickObjectCount = 0;
                beatmap.QuickTapCount = 0;
                beatmap.QuickLongNoteCount = 0;
            }

            ManiaStarRatings? stars = cached.Stars;
            if (difficultyLines != null && beatmap.Metadata.Mode == 3 && beatmap.KeyCount is >= 1 and <= 18)
            {
                // Lazer splits native charts with >10 keys into two equal stages.
                int columns = beatmap.KeyCount > 10 ? beatmap.KeyCount / 2 * 2 : beatmap.KeyCount;
                var strainNotes = new List<StrainNote>(difficultyLines.Count);
                foreach (string line in difficultyLines)
                {
                    if (!TryAddStrainNote(line, columns, formatVersion, strainNotes))
                        return (beatmap, null);
                }
                stars = ManiaStarCalculator.Calculate(strainNotes, columns);
            }
            return (beatmap, stars);
        }

        private static bool TryAddStrainNote(ReadOnlySpan<char> line, int columns, int formatVersion, List<StrainNote> notes)
        {
            // Parse only the chart data used by difficulty. Unlike gameplay's current
            // parser, retain sub-millisecond times from modern exports here.
            Span<Range> fields = stackalloc Range[7];
            int count = line.Split(fields, ',');
            if (count < 5 ||
                !float.TryParse(line[fields[0]], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
                !TryParseStrainTime(line[fields[2]], out double start) ||
                !int.TryParse(line[fields[3]], NumberStyles.Integer, CultureInfo.InvariantCulture, out int type) ||
                !float.IsFinite(x))
                return false;

            double end = start;
            switch (type & (1 | 2 | 8 | 128))
            {
                case 1:
                    break;
                case 128:
                    if (count < 6 || line[fields[5]].IsEmpty)
                        break;
                    ReadOnlySpan<char> extras = line[fields[5]];
                    int separator = extras.IndexOf(':');
                    if (!TryParseStrainTime(separator < 0 ? extras : extras[..separator], out double release))
                        return false;
                    end = Math.Max(start, release);
                    break;
                default:
                    // Exotic legacy sliders/spinners require osu!'s conversion,
                    // not a guessed tap or LN.
                    return false;
            }

            x = Math.Clamp(x, 0, 512);
            if (formatVersion < 128)
                x = MathF.Truncate(x);
            int column = Math.Clamp((int)MathF.Floor(x / (512f / columns)), 0, columns - 1);
            int legacyOffset = formatVersion < 5 ? 24 : 0;
            notes.Add(new StrainNote(start + legacyOffset, end + legacyOffset, column));
            return true;
        }

        private static bool TryParseStrainTime(ReadOnlySpan<char> value, out double time) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out time)
            && Math.Abs(time) <= int.MaxValue;

        private static bool IsLongNoteHitObjectLine(ReadOnlySpan<char> line)
        {
            Span<Range> fields = stackalloc Range[5];
            int count = line.Split(fields, ',');
            return count >= 4 &&
                int.TryParse(line[fields[3]], NumberStyles.Integer, CultureInfo.InvariantCulture, out int type) &&
                (type & 128) != 0;
        }

        private static double ReadPlayableEndTime(ReadOnlySpan<char> line)
        {
            Span<Range> fields = stackalloc Range[7];
            int count = line.Split(fields, ',');
            if (count < 5 || !TryParseStrainTime(line[fields[2]], out double start))
                return double.NegativeInfinity;
            if (count < 6 || !int.TryParse(line[fields[3]], out int type) || (type & 128) == 0)
                return start;
            var extras = line[fields[5]];
            int separator = extras.IndexOf(':');
            return TryParseStrainTime(separator < 0 ? extras : extras[..separator], out double end) ? Math.Max(start, end) : start;
        }
    }
}
