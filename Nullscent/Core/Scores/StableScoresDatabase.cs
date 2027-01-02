#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Nullscent.Core.Scores
{
    /// <summary>
    /// Lector binario estrictamente de solo lectura para scores.db de osu!stable.
    /// Soporta lectura concurrente mientras osu!stable está abierto (FileShare.ReadWrite | Delete + reintentos acotados),
    /// valida límites estructurales para evitar asignaciones descontroladas y asocia replays locales en Data/r o Replays.
    /// Nunca escribe, bloquea exclusivamente ni modifica archivos de osu!stable.
    /// </summary>
    public static class StableScoresDatabase
    {
        public readonly record struct ReadResult(
            int Version,
            IReadOnlyList<UnifiedScoreEntry> ManiaScores,
            int TotalBeatmapsRead,
            int SkippedNonManiaScores,
            int MatchedLocalReplays,
            string? Warning);

        public static ReadResult ReadReadOnly(string scoresDbPath, string? osuRootDirectory = null, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(scoresDbPath) || !File.Exists(scoresDbPath))
                return new ReadResult(0, Array.Empty<UnifiedScoreEntry>(), 0, 0, 0, "scores.db no encontrado.");

            var info = new FileInfo(scoresDbPath);
            if (info.Length <= 0)
                throw new InvalidDataException("scores.db está vacío.");
            if (info.Length > ScoreSafetyLimits.MaxScoresDbSizeBytes)
                throw new InvalidDataException($"scores.db excede el límite seguro ({info.Length} bytes).");

            // Estrategia de lectura consistente si osu!stable está abierto y escribiendo:
            // leer una instantánea coherente con reintentos acotados y validación de firma (length + mtime).
            byte[] buffer = ReadConsistentSnapshot(scoresDbPath, ct);

            // Índice rápido de replays locales en Data/r y Replays (solo lectura, 0 escrituras)
            string? root = string.IsNullOrWhiteSpace(osuRootDirectory) ? Path.GetDirectoryName(scoresDbPath) : osuRootDirectory;
            var replayLookup = BuildReplayLookup(root, ct);

            using var ms = new MemoryStream(buffer, writable: false);
            using var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: false);

            if (ms.Length < 8)
                throw new InvalidDataException("scores.db truncado en cabecera.");

            int dbVersion = reader.ReadInt32();
            int beatmapCount = reader.ReadInt32();
            if (beatmapCount < 0 || beatmapCount > ScoreSafetyLimits.MaxBeatmapEntries)
                throw new InvalidDataException($"Número de beatmaps inválido en scores.db: {beatmapCount}.");

            var results = new List<UnifiedScoreEntry>(Math.Min(beatmapCount * 2, 16384));
            int skippedNonMania = 0;
            int matchedReplays = 0;

            for (int b = 0; b < beatmapCount; b++)
            {
                ct.ThrowIfCancellationRequested();
                string mapHash = ReadOsuStringSafe(reader).Trim().ToLowerInvariant();
                int scoreCount = reader.ReadInt32();
                if (scoreCount < 0 || scoreCount > ScoreSafetyLimits.MaxScoresPerBeatmap)
                    throw new InvalidDataException($"Número de puntuaciones inválido ({scoreCount}) en beatmap #{b}.");

                for (int s = 0; s < scoreCount; s++)
                {
                    ct.ThrowIfCancellationRequested();
                    byte mode = reader.ReadByte();
                    int scoreVersion = reader.ReadInt32();
                    string scoreBeatmapHash = ReadOsuStringSafe(reader).Trim().ToLowerInvariant();
                    string playerName = ReadOsuStringSafe(reader);
                    string replayHash = ReadOsuStringSafe(reader).Trim().ToLowerInvariant();

                    ushort count300 = reader.ReadUInt16();
                    ushort count100 = reader.ReadUInt16();
                    ushort count50 = reader.ReadUInt16();
                    ushort countGeki = reader.ReadUInt16(); // MAX / 300g
                    ushort countKatu = reader.ReadUInt16(); // 200
                    ushort countMiss = reader.ReadUInt16();

                    int totalScore = reader.ReadInt32();
                    ushort maxCombo = reader.ReadUInt16();
                    bool perfectCombo = reader.ReadByte() != 0;
                    int legacyMods = reader.ReadInt32();

                    // Life bar graph (en scores.db suele estar vacío, pero siempre existe como osu string)
                    _ = ReadOsuStringSafe(reader);
                    long timestampTicks = reader.ReadInt64();

                    // En scores.db este entero suele ser -1 (0xFFFFFFFF), pero si viene > 0 se salta de forma segura
                    int replayByteLen = reader.ReadInt32();
                    if (replayByteLen > 0)
                    {
                        if (replayByteLen > ScoreSafetyLimits.MaxCompressedBlockBytes || ms.Position + replayByteLen > ms.Length)
                            throw new InvalidDataException($"Bloque replay embebido inválido ({replayByteLen} bytes) en scores.db.");
                        ms.Position += replayByteLen;
                    }

                    // Online Score ID (long desde 20140721; int32 en versiones antiguas)
                    long onlineId = -1;
                    if (scoreVersion >= 20140721 || dbVersion >= 20140721)
                    {
                        if (ms.Position + 8 <= ms.Length)
                            onlineId = reader.ReadInt64();
                    }
                    else if (scoreVersion >= 20121008)
                    {
                        if (ms.Position + 4 <= ms.Length)
                            onlineId = reader.ReadInt32();
                    }

                    // Target Practice (solo si bit 1 << 23 está activo en versiones recientes)
                    if ((legacyMods & (1 << 23)) != 0 && ms.Position + 8 <= ms.Length)
                        _ = reader.ReadDouble();

                    if (mode != 3) // Solo osu!mania (mode == 3)
                    {
                        skippedNonMania++;
                        continue;
                    }

                    string effectiveMapHash = !string.IsNullOrEmpty(scoreBeatmapHash) ? scoreBeatmapHash : mapHash;
                    var (modsText, rate, isScoreV2, isAuto) = DecodeLegacyMods(legacyMods);
                    double accuracy = ComputeManiaAccuracy(countGeki, count300, countKatu, count100, count50, countMiss, isScoreV2);
                    DateTime playedUtc = timestampTicks >= DateTime.MinValue.Ticks && timestampTicks <= DateTime.MaxValue.Ticks
                        ? new DateTime(timestampTicks, DateTimeKind.Utc)
                        : DateTime.UtcNow;

                    var (replayPath, replayStatus, limitationNote) = TryResolveStableReplay(
                        replayLookup, effectiveMapHash, timestampTicks, replayHash, totalScore, maxCombo, legacyMods);
                    bool hasReplay = replayStatus is ReplayResolutionStatus.FoundCompatible or ReplayResolutionStatus.FoundPendingValidation;
                    if (hasReplay) matchedReplays++;

                    string externalId = onlineId > 0
                        ? $"stable-online:{onlineId}"
                        : !string.IsNullOrEmpty(replayHash)
                            ? $"stable-r:{replayHash}"
                            : $"stable-t:{timestampTicks}:{s}";

                    string stableId = ComputeStableId(ScoreOrigin.OsuStable, effectiveMapHash, externalId, timestampTicks, totalScore, maxCombo, legacyMods, s);

                    results.Add(new UnifiedScoreEntry
                    {
                        StableId = stableId,
                        BeatmapHash = effectiveMapHash,
                        Origin = ScoreOrigin.OsuStable,
                        ExternalId = externalId,
                        PlayedAtUtc = playedUtc,
                        Ruleset = "osu!mania",
                        ScoreSystem = isScoreV2 ? ScoreSystemKind.ScoreV2 : ScoreSystemKind.ScoreV1,
                        PlayerName = playerName,
                        OriginalScore = totalScore,
                        OriginalAccuracy = accuracy,
                        Grade = ComputeGrade(accuracy, countMiss, legacyMods),
                        MaxCombo = maxCombo,
                        IsPerfectCombo = perfectCombo,
                        CountPerfect = countGeki,
                        CountGreat = count300,
                        CountGood = countKatu,
                        CountOk = count100,
                        CountMeh = count50,
                        CountMiss = countMiss,
                        Mods = modsText,
                        EffectiveRate = rate,
                        IsAutoplay = isAuto,
                        Completion = AttemptCompletionKind.Cleared,
                        HasReplay = hasReplay,
                        ReplayPath = replayPath,
                        ReplayHash = replayHash,
                        CanReconstruct = hasReplay,
                        ReplayStatus = replayStatus,
                        AnalysisLimitationNote = limitationNote,
                        TimingProvenance = MetricProvenance.Unavailable
                    });
                }
            }

            string? warning = ms.Position < ms.Length
                ? $"scores.db tenía {ms.Length - ms.Position} bytes adicionales tras el último beatmap (formato extendido ignorado de forma segura)."
                : null;

            return new ReadResult(dbVersion, results, beatmapCount, skippedNonMania, matchedReplays, warning);
        }

        private static byte[] ReadConsistentSnapshot(string path, CancellationToken ct)
        {
            const int maxAttempts = 4;
            Exception? lastEx = null;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var before = new FileInfo(path);
                    long lenBefore = before.Length;
                    long ticksBefore = before.LastWriteTimeUtc.Ticks;

                    byte[] data;
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (fs.Length > ScoreSafetyLimits.MaxScoresDbSizeBytes)
                            throw new InvalidDataException("scores.db excede el tamaño máximo permitido.");
                        data = new byte[fs.Length];
                        int read = 0;
                        while (read < data.Length)
                        {
                            int n = fs.Read(data, read, data.Length - read);
                            if (n == 0) break;
                            read += n;
                        }
                        if (read != data.Length)
                            throw new IOException("Lectura incompleta durante escritura concurrente de scores.db.");
                    }

                    var after = new FileInfo(path);
                    if (after.Length == lenBefore && after.LastWriteTimeUtc.Ticks == ticksBefore)
                        return data;

                    // El archivo cambió mientras se leía: reintentar con breve espera acotada
                    Thread.Sleep(45 * (attempt + 1));
                }
                catch (IOException ex)
                {
                    lastEx = ex;
                    Thread.Sleep(60 * (attempt + 1));
                }
            }

            throw new IOException("No se pudo obtener una instantánea consistente de scores.db (bloqueado o en escritura continua).", lastEx);
        }

        private sealed class StableReplayLookup
        {
            public Dictionary<string, string> ByExactStem { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, List<(long Timestamp, string Path)>> ByBeatmapHash { get; } = new(StringComparer.OrdinalIgnoreCase);
            public int Count => ByExactStem.Count;
        }

        private const long FileTimeEpochTicks = 504_911_232_000_000_000L; // 1601-01-01T00:00:00Z en .NET Ticks

        private static StableReplayLookup BuildReplayLookup(string? osuRoot, CancellationToken ct)
        {
            var lookup = new StableReplayLookup();
            if (string.IsNullOrWhiteSpace(osuRoot) || !Directory.Exists(osuRoot))
                return lookup;

            void ScanDir(string dir)
            {
                if (!Directory.Exists(dir)) return;
                try
                {
                    foreach (string file in Directory.EnumerateFiles(dir, "*.osr", SearchOption.TopDirectoryOnly))
                    {
                        ct.ThrowIfCancellationRequested();
                        string stem = Path.GetFileNameWithoutExtension(file);
                        if (string.IsNullOrEmpty(stem)) continue;
                        lookup.ByExactStem.TryAdd(stem, file);

                        // Convención real de osu!stable en Data/r/: "{beatmapMd5}-{fileTimeUtc}.osr"
                        int dash = stem.IndexOf('-');
                        if (dash == 32 && long.TryParse(stem.AsSpan(dash + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ts))
                        {
                            string mapHash = stem.Substring(0, 32);
                            if (!lookup.ByBeatmapHash.TryGetValue(mapHash, out var list))
                            {
                                list = new List<(long, string)>(2);
                                lookup.ByBeatmapHash[mapHash] = list;
                            }
                            list.Add((ts, file));
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Carpeta inaccesible: omitir sin fallar la carga de scores.db
                }
            }

            ScanDir(Path.Combine(osuRoot, "Data", "r"));
            ScanDir(Path.Combine(osuRoot, "Replays"));
            return lookup;
        }

        private static (string? Path, ReplayResolutionStatus Status, string Note) TryResolveStableReplay(
            StableReplayLookup lookup, string beatmapHash, long timestampTicks, string replayHash,
            int expectedScore, ushort expectedCombo, int expectedMods)
        {
            string? resolved = null;
            bool ambiguousCandidate = false;
            if (lookup.Count > 0)
            {
                // 1) Convención real de osu!stable: "{beatmapMd5}-{DateTime.ToFileTimeUtc()}.osr" (133.../134...)
                long fileTimeUtc = timestampTicks > FileTimeEpochTicks ? timestampTicks - FileTimeEpochTicks : -1;
                if (!string.IsNullOrEmpty(beatmapHash) && fileTimeUtc > 0)
                {
                    string ftKey = $"{beatmapHash}-{fileTimeUtc.ToString(CultureInfo.InvariantCulture)}";
                    if (lookup.ByExactStem.TryGetValue(ftKey, out string? exactFt))
                        resolved = exactFt;
                }

                // 2) Fallback por .NET Ticks exactos ("{beatmapMd5}-{ticks}.osr")
                if (resolved == null && !string.IsNullOrEmpty(beatmapHash) && timestampTicks > 0)
                {
                    string ticksKey = $"{beatmapHash}-{timestampTicks.ToString(CultureInfo.InvariantCulture)}";
                    if (lookup.ByExactStem.TryGetValue(ticksKey, out string? exactTicks))
                        resolved = exactTicks;
                }

                // 3) Fallback por replayHash directo
                if (resolved == null && !string.IsNullOrEmpty(replayHash) && lookup.ByExactStem.TryGetValue(replayHash, out string? byReplayHash))
                    resolved = byReplayHash;

                // 4) Fallback por proximidad temporal (<= 2 s): SOLO asocia si la cabecera .osr coincide en
                // BeatmapHash + Score + MaxCombo + Mods y NO existen múltiples candidatos ambiguos (Sección H).
                if (resolved == null && !string.IsNullOrEmpty(beatmapHash) && fileTimeUtc > 0
                    && lookup.ByBeatmapHash.TryGetValue(beatmapHash, out var candidates))
                {
                    const long toleranceTicks = 20_000_000L; // 2 segundos
                    int verifiedMatches = 0;
                    string? singleVerified = null;
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        long diff = Math.Abs(candidates[i].Timestamp - fileTimeUtc);
                        if (diff > toleranceTicks) continue;
                        if (ValidateOsrHeaderMatch(candidates[i].Path, beatmapHash, expectedScore, expectedCombo, expectedMods))
                        {
                            verifiedMatches++;
                            singleVerified = candidates[i].Path;
                        }
                    }
                    if (verifiedMatches == 1)
                        resolved = singleVerified;
                    else if (verifiedMatches > 1)
                        ambiguousCandidate = true;
                }
            }

            if (ambiguousCandidate)
            {
                return (null, ReplayResolutionStatus.FoundPendingValidation,
                    "Se encontraron múltiples replays candidatos en Data/r con timestamp cercano; asocia el .osr manualmente para evitar ambigüedad.");
            }

            if (string.IsNullOrEmpty(resolved))
            {
                return (null, ReplayResolutionStatus.NotFound,
                    "scores.db no guarda frames de entrada. No se encontró un archivo .osr coincidente en Data/r ni en Replays; puedes asociar uno manualmente.");
            }

            try
            {
                var fi = new FileInfo(resolved);
                if (!fi.Exists || fi.Length < 32)
                    return (resolved, ReplayResolutionStatus.Corrupt, "Archivo .osr localizado pero vacío o truncado.");
                if (fi.Length > ScoreSafetyLimits.MaxOsrFileBytes)
                    return (resolved, ReplayResolutionStatus.FoundIncompatibleFormat, "Archivo .osr excede el límite seguro de tamaño.");
                return (resolved, ReplayResolutionStatus.FoundCompatible,
                    "Replay .osr local asociado. Las métricas de timing (UR, offset, histograma) se reconstruyen al abrir el análisis.");
            }
            catch
            {
                return (resolved, ReplayResolutionStatus.FoundPendingValidation, "Replay localizado; pendiente de validar al abrir.");
            }
        }

        private static bool ValidateOsrHeaderMatch(string path, string expectedMapHash, int expectedScore, ushort expectedCombo, int expectedMods)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var r = new BinaryReader(fs, Encoding.UTF8, leaveOpen: false);
                if (r.ReadByte() != 3) return false;
                _ = r.ReadInt32(); // version
                string mapHash = ReadOsuStringSafe(r).Trim();
                if (!string.Equals(mapHash, expectedMapHash, StringComparison.OrdinalIgnoreCase)) return false;
                _ = ReadOsuStringSafe(r); // player
                _ = ReadOsuStringSafe(r); // replay hash
                for (int i = 0; i < 6; i++) _ = r.ReadUInt16(); // hit counts
                int score = r.ReadInt32();
                ushort combo = r.ReadUInt16();
                _ = r.ReadByte(); // perfect
                int mods = r.ReadInt32();
                return score == expectedScore && combo == expectedCombo && mods == expectedMods;
            }
            catch
            {
                return false;
            }
        }

        internal static string ReadOsuStringSafe(BinaryReader reader)
        {
            if (reader.BaseStream.Position >= reader.BaseStream.Length)
                throw new EndOfStreamException("EOF inesperado leyendo cadena osu!.");

            byte tag = reader.ReadByte();
            if (tag == 0x00) return string.Empty;
            if (tag != 0x0B)
                throw new InvalidDataException($"Marcador de cadena osu! inválido: 0x{tag:X2}.");

            int length = ReadUleb128Safe(reader);
            if (length < 0 || length > ScoreSafetyLimits.MaxOsuStringBytes)
                throw new InvalidDataException($"Longitud de cadena osu! fuera de límites: {length}.");
            if (reader.BaseStream.Position + length > reader.BaseStream.Length)
                throw new EndOfStreamException("Cadena osu! truncada.");

            byte[] bytes = reader.ReadBytes(length);
            return Encoding.UTF8.GetString(bytes);
        }

        private static int ReadUleb128Safe(BinaryReader reader)
        {
            uint result = 0;
            int shift = 0;
            for (int i = 0; i < 5; i++)
            {
                if (reader.BaseStream.Position >= reader.BaseStream.Length)
                    throw new EndOfStreamException("ULEB128 truncado.");
                byte b = reader.ReadByte();
                result |= (uint)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                    return result <= int.MaxValue ? (int)result : throw new InvalidDataException("ULEB128 desbordado.");
                shift += 7;
            }
            throw new InvalidDataException("ULEB128 demasiado largo.");
        }

        internal static (string ModsText, double Rate, bool IsScoreV2, bool IsAuto) DecodeLegacyMods(int legacyMods)
        {
            var mods = new List<string>(6);
            double rate = 1.0;
            bool isScoreV2 = (legacyMods & (1 << 29)) != 0;
            bool isAuto = (legacyMods & (1 << 11)) != 0;

            if ((legacyMods & (1 << 0)) != 0) mods.Add("NF");
            if ((legacyMods & (1 << 1)) != 0) mods.Add("EZ");
            if ((legacyMods & (1 << 3)) != 0) mods.Add("HD");
            if ((legacyMods & (1 << 4)) != 0) mods.Add("HR");
            if ((legacyMods & (1 << 5)) != 0) mods.Add("SD");
            if ((legacyMods & (1 << 9)) != 0) { mods.Add("NC"); rate = 1.5; }
            else if ((legacyMods & (1 << 6)) != 0) { mods.Add("DT"); rate = 1.5; }
            if ((legacyMods & (1 << 8)) != 0) { mods.Add("HT"); rate = 0.75; }
            if ((legacyMods & (1 << 10)) != 0) mods.Add("FL");
            if (isAuto) mods.Add("AT");
            if ((legacyMods & (1 << 20)) != 0) mods.Add("FI");
            if ((legacyMods & (1 << 21)) != 0) mods.Add("RD");
            if ((legacyMods & (1 << 30)) != 0) mods.Add("MR");
            if (isScoreV2) mods.Add("V2");

            return (mods.Count == 0 ? "None" : string.Join(",", mods), rate, isScoreV2, isAuto);
        }

        internal static double ComputeManiaAccuracy(int max, int great, int good, int ok, int meh, int miss, bool isScoreV2)
        {
            int total = max + great + good + ok + meh + miss;
            if (total <= 0) return 0.0;
            if (isScoreV2)
            {
                // ScoreV2 / Lazer mania: MAX=305, 300=300, 200=200, 100=100, 50=50
                return (max * 305.0 + great * 300.0 + good * 200.0 + ok * 100.0 + meh * 50.0) / (total * 305.0) * 100.0;
            }
            // ScoreV1 (osu!stable classic): MAX y 300 valen 300
            return ((max + great) * 300.0 + good * 200.0 + ok * 100.0 + meh * 50.0) / (total * 300.0) * 100.0;
        }

        internal static string ComputeGrade(double accuracy, int misses, int legacyMods)
        {
            bool silver = (legacyMods & ((1 << 3) | (1 << 10) | (1 << 20))) != 0; // HD/FL/FI
            if (accuracy >= 99.995 && misses == 0) return silver ? "XH" : "SS";
            if (accuracy >= 95.0) return silver ? "SH" : "S";
            if (accuracy >= 90.0) return "A";
            if (accuracy >= 80.0) return "B";
            if (accuracy >= 70.0) return "C";
            return "D";
        }

        internal static string ComputeStableId(ScoreOrigin origin, string beatmapHash, string externalId,
            long ticks, long score, int maxCombo, int modsBits, int disambiguator)
        {
            string raw = $"{(int)origin}|{beatmapHash}|{externalId}|{ticks}|{score}|{maxCombo}|{modsBits}|{disambiguator}";
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
            return Convert.ToHexString(hash.AsSpan(0, 12)).ToLowerInvariant();
        }
    }
}
