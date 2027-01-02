#nullable enable

using Nullscent.Rulesets.Mania.Replays;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Nullscent.Core.Scores
{
    /// <summary>
    /// Proveedor de puntuaciones nativas de Nullscent (scores.json + Replays/*.nsr).
    /// </summary>
    public sealed class NullscentScoreProvider : IScoreProvider
    {
        public ScoreOrigin Origin => ScoreOrigin.Nullscent;
        public string DisplayName => "Nullscent";

        public IReadOnlyList<UnifiedScoreEntry> LoadForBeatmap(string beatmapPath, string beatmapHash)
        {
            var v1 = LocalScoreManager.GetScores(beatmapPath, beatmapHash, scoreV1: true);
            var v2 = LocalScoreManager.GetScores(beatmapPath, beatmapHash, scoreV1: false);
            var list = new List<UnifiedScoreEntry>(v1.Count + v2.Count);
            string normHash = (beatmapHash ?? string.Empty).Trim().ToLowerInvariant();
            string fileName = Path.GetFileName(beatmapPath ?? string.Empty);

            void Append(List<LocalScore> src, ScoreSystemKind sys)
            {
                for (int i = 0; i < src.Count; i++)
                {
                    var s = src[i];
                    string? replayPath = ResolveNullscentReplayPath(s.ReplayFile);
                    bool hasReplay = !string.IsNullOrEmpty(replayPath);
                    long ticks = s.Date.ToUniversalTime().Ticks;
                    string extId = !string.IsNullOrEmpty(s.ReplayFile)
                        ? $"ns-r:{Path.GetFileName(s.ReplayFile)}"
                        : $"ns-t:{ticks}:{i}";

                    list.Add(new UnifiedScoreEntry
                    {
                        StableId = StableScoresDatabase.ComputeStableId(ScoreOrigin.Nullscent, normHash, extId, ticks, s.Score, s.MaxCombo, 0, i),
                        BeatmapHash = normHash,
                        BeatmapFileName = fileName,
                        Origin = ScoreOrigin.Nullscent,
                        ExternalId = extId,
                        PlayedAtUtc = s.Date.ToUniversalTime(),
                        Ruleset = "osu!mania",
                        ScoreSystem = sys,
                        PlayerName = s.PlayerName,
                        OriginalScore = s.Score,
                        OriginalAccuracy = s.Accuracy,
                        Grade = s.Grade,
                        MaxCombo = s.MaxCombo,
                        IsPerfectCombo = s.MissCount == 0 && s.MaxCombo > 0,
                        CountPerfect = s.PerfectCount,
                        CountGreat = s.GreatCount,
                        CountGood = s.GoodCount,
                        CountOk = s.OkCount,
                        CountMeh = s.MehCount,
                        CountMiss = s.MissCount,
                        Mods = string.IsNullOrWhiteSpace(s.Mods) ? "None" : s.Mods,
                        EffectiveRate = s.Rate > 0 ? s.Rate : 1.0,
                        IsAutoplay = s.IsAuto,
                        Completion = AttemptCompletionKind.Cleared,
                        HasReplay = hasReplay,
                        ReplayPath = replayPath,
                        CanReconstruct = hasReplay,
                        ReplayStatus = hasReplay ? ReplayResolutionStatus.FoundCompatible : ReplayResolutionStatus.NotFound,
                        UnstableRate = s.UnstableRate,
                        MeanOffsetMs = s.MeanOffsetMs,
                        TimingProvenance = s.UnstableRate.HasValue ? MetricProvenance.Original : MetricProvenance.Unavailable,
                        AnalysisLimitationNote = hasReplay
                            ? null
                            : (s.UnstableRate.HasValue ? "Sin archivo .nsr: se muestran las métricas guardadas." : "Sin archivo .nsr asociado.")
                    });
                }
            }

            Append(v1, ScoreSystemKind.ScoreV1);
            Append(v2, ScoreSystemKind.LazerStandardised);
            return list;
        }

        public IReadOnlyList<UnifiedScoreEntry> LoadScores(CancellationToken ct = default)
        {
            // Las puntuaciones nativas se consultan por beatmap en tiempo real desde LocalScoreManager.
            return Array.Empty<UnifiedScoreEntry>();
        }

        private static string? ResolveNullscentReplayPath(string? replayFile)
        {
            if (string.IsNullOrWhiteSpace(replayFile)) return null;
            try
            {
                if (Path.IsPathRooted(replayFile))
                    return File.Exists(replayFile) ? replayFile : null;

                string replaysDir = Path.GetFullPath(NullscentPaths.Current.ReplaysDirectory);
                string candidate = Path.GetFullPath(Path.Combine(replaysDir, replayFile));
                if (!candidate.StartsWith(replaysDir, StringComparison.OrdinalIgnoreCase))
                    return null; // Bloquear path traversal
                return File.Exists(candidate) ? candidate : null;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Proveedor estrictamente solo-lectura de puntuaciones de osu!stable (scores.db + Data/r/*.osr).
    /// </summary>
    public sealed class OsuStableScoreProvider : IScoreProvider
    {
        private readonly Func<string?> _osuStableDirProvider;

        public ScoreOrigin Origin => ScoreOrigin.OsuStable;
        public string DisplayName => "osu!stable";
        public string? LastWarning { get; private set; }
        public int LastMatchedReplays { get; private set; }

        public OsuStableScoreProvider(Func<string?> osuStableDirProvider)
        {
            _osuStableDirProvider = osuStableDirProvider;
        }

        public string? GetScoresDbPath()
        {
            string? dir = _osuStableDirProvider();
            if (string.IsNullOrWhiteSpace(dir)) return null;
            string p = Path.Combine(dir, "scores.db");
            return File.Exists(p) ? p : null;
        }

        public IReadOnlyList<UnifiedScoreEntry> LoadScores(CancellationToken ct = default)
        {
            string? dir = _osuStableDirProvider();
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                LastWarning = "Carpeta de osu!stable no configurada.";
                LastMatchedReplays = 0;
                return Array.Empty<UnifiedScoreEntry>();
            }

            string dbPath = Path.Combine(dir, "scores.db");
            if (!File.Exists(dbPath))
            {
                LastWarning = "scores.db no encontrado en la carpeta de osu!stable.";
                LastMatchedReplays = 0;
                return Array.Empty<UnifiedScoreEntry>();
            }

            var res = StableScoresDatabase.ReadReadOnly(dbPath, dir, ct);
            LastWarning = res.Warning;
            LastMatchedReplays = res.MatchedLocalReplays;
            return res.ManiaScores;
        }
    }

    /// <summary>
    /// Proveedor seguro para osu!lazer.
    /// Política de seguridad verificada: NO abre client.realm directamente (abrir Realm con SDK puede mutar/migrar esquema o bloquear osu!lazer).
    /// En su lugar, detecta la instalación de lazer, informa la limitación de forma transparente e importa de forma segura
    /// replays .osr exportados de lazer (incluyendo metadatos JSON LZMA v>=30000001: mods modernos, speed_change y estadísticas).
    /// </summary>
    public sealed class OsuLazerScoreProvider : IScoreProvider
    {
        private readonly Func<string?> _lazerExportsDirProvider;

        public ScoreOrigin Origin => ScoreOrigin.OsuLazer;
        public string DisplayName => "osu!lazer";

        public const string RealmLimitationNotice =
            "Por seguridad, Nullscent no abre client.realm directamente para evitar bloqueos o migraciones de esquema. " +
            "Exporta tus replays (.osr) desde osu!lazer o arrástralos a Nullscent para analizarlos por completo.";

        public OsuLazerScoreProvider(Func<string?> lazerExportsDirProvider)
        {
            _lazerExportsDirProvider = lazerExportsDirProvider;
        }

        public static string? DetectDefaultLazerDirectory()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(appData)) return null;
            string candidate = Path.Combine(appData, "osu");
            return Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "client.realm"))
                ? candidate
                : null;
        }

        public IReadOnlyList<UnifiedScoreEntry> LoadScores(CancellationToken ct = default)
        {
            string? dir = _lazerExportsDirProvider();
            if (string.IsNullOrWhiteSpace(dir))
            {
                string? lazerRoot = DetectDefaultLazerDirectory();
                if (!string.IsNullOrEmpty(lazerRoot))
                    dir = Path.Combine(lazerRoot, "exports");
            }

            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return Array.Empty<UnifiedScoreEntry>();

            var list = new List<UnifiedScoreEntry>();
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*.osr", SearchOption.TopDirectoryOnly))
                {
                    ct.ThrowIfCancellationRequested();
                    if (ExternalReplayScoreProvider.TryParseOsrFile(file, out var entry, out _ ) && entry != null)
                        list.Add(entry);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignorar carpeta inaccesible sin romper el flujo
            }
            return list;
        }
    }

    /// <summary>
    /// Lector seguro y validado de archivos .osr individuales (tanto osu!stable como osu!lazer v>=30000001).
    /// Protege contra archivos corruptos, formatos desconocidos, modos ajenos a osu!mania y zip-bombs LZMA.
    /// </summary>
    public sealed class ExternalReplayScoreProvider : IScoreProvider
    {
        public const int FirstLazerOsrVersion = 30000001;

        private readonly Func<string?> _importedFolderProvider;

        public ScoreOrigin Origin => ScoreOrigin.ExternalReplay;
        public string DisplayName => "Replays (.osr)";

        public ExternalReplayScoreProvider(Func<string?> importedFolderProvider)
        {
            _importedFolderProvider = importedFolderProvider;
        }

        public IReadOnlyList<UnifiedScoreEntry> LoadScores(CancellationToken ct = default)
        {
            string? dir = _importedFolderProvider();
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return Array.Empty<UnifiedScoreEntry>();

            var list = new List<UnifiedScoreEntry>();
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*.osr", SearchOption.TopDirectoryOnly))
                {
                    ct.ThrowIfCancellationRequested();
                    if (TryParseOsrFile(file, out var entry, out _) && entry != null)
                        list.Add(entry);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignorar carpeta inaccesible
            }
            return list;
        }

        public static bool TryParseOsrFile(string filePath, out UnifiedScoreEntry? entry, out string? error)
        {
            entry = null;
            error = null;
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                {
                    error = "Archivo .osr no encontrado.";
                    return false;
                }

                var info = new FileInfo(filePath);
                if (info.Length <= 0 || info.Length > ScoreSafetyLimits.MaxOsrFileBytes)
                {
                    error = $"Tamaño de archivo .osr fuera de límites seguros ({info.Length} bytes).";
                    return false;
                }

                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                entry = ParseOsrStream(fs, Path.GetFullPath(filePath));
                return true;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException or JsonException)
            {
                error = ex.Message;
                return false;
            }
        }

        public static UnifiedScoreEntry ParseOsrStream(Stream stream, string? sourceFilePath = null)
        {
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

            byte gameMode = reader.ReadByte();
            if (gameMode != 3)
                throw new InvalidDataException($"El replay corresponde al modo {gameMode}, no a osu!mania (modo 3).");

            int version = reader.ReadInt32();
            string beatmapHash = StableScoresDatabase.ReadOsuStringSafe(reader).Trim().ToLowerInvariant();
            string playerName = StableScoresDatabase.ReadOsuStringSafe(reader);
            string replayHash = StableScoresDatabase.ReadOsuStringSafe(reader).Trim().ToLowerInvariant();

            ushort count300 = reader.ReadUInt16();
            ushort count100 = reader.ReadUInt16();
            ushort count50 = reader.ReadUInt16();
            ushort countGeki = reader.ReadUInt16();
            ushort countKatu = reader.ReadUInt16();
            ushort countMiss = reader.ReadUInt16();

            int totalScore = reader.ReadInt32();
            ushort maxCombo = reader.ReadUInt16();
            bool perfectCombo = reader.ReadByte() != 0;
            int legacyMods = reader.ReadInt32();
            _ = StableScoresDatabase.ReadOsuStringSafe(reader); // life bar
            long timestampTicks = reader.ReadInt64();

            int compressedReplayLen = reader.ReadInt32();
            bool hasFrames = false;
            if (compressedReplayLen < 0 || compressedReplayLen > ScoreSafetyLimits.MaxCompressedBlockBytes)
                throw new InvalidDataException($"Longitud LZMA inválida en .osr: {compressedReplayLen}.");
            if (compressedReplayLen > 0)
            {
                if (stream.Position + compressedReplayLen > stream.Length)
                    throw new EndOfStreamException("Bloque LZMA truncado en .osr.");
                stream.Position += compressedReplayLen;
                hasFrames = true;
            }

            long onlineId = -1;
            if (version >= 20140721 && stream.Position + 8 <= stream.Length)
                onlineId = reader.ReadInt64();
            else if (version >= 20121008 && stream.Position + 4 <= stream.Length)
                onlineId = reader.ReadInt32();

            bool isLazerOsr = version >= FirstLazerOsrVersion;
            var (modsText, rate, isScoreV2, isAuto) = StableScoresDatabase.DecodeLegacyMods(legacyMods);
            ScoreSystemKind scoreSystem = isLazerOsr
                ? ScoreSystemKind.LazerStandardised
                : (isScoreV2 ? ScoreSystemKind.ScoreV2 : ScoreSystemKind.ScoreV1);

            // Bloque JSON LZMA de osu!lazer (v>=30000001): extrae mods modernos (CL, speed_change, etc.) de forma segura
            if (isLazerOsr && stream.Position + 4 <= stream.Length)
            {
                int compressedInfoLen = reader.ReadInt32();
                if (compressedInfoLen > 0 && compressedInfoLen <= ScoreSafetyLimits.MaxCompressedBlockBytes
                    && stream.Position + compressedInfoLen <= stream.Length)
                {
                    byte[] compressedInfo = reader.ReadBytes(compressedInfoLen);
                    try
                    {
                        byte[] rawJson = LzmaDecoder.Decompress(compressedInfo);
                        if (rawJson.Length <= ScoreSafetyLimits.MaxDecompressedBytes)
                        {
                            using var doc = JsonDocument.Parse(rawJson);
                            var root = doc.RootElement;
                            if (root.TryGetProperty("online_id", out var oidEl) && oidEl.TryGetInt64(out long lid) && lid > 0)
                                onlineId = lid;
                            if (root.TryGetProperty("mods", out var modsEl) && modsEl.ValueKind == JsonValueKind.Array)
                            {
                                var lazerMods = new List<string>();
                                bool hasClassic = false;
                                foreach (var m in modsEl.EnumerateArray())
                                {
                                    if (m.TryGetProperty("acronym", out var acrEl))
                                    {
                                        string acr = acrEl.GetString() ?? string.Empty;
                                        if (!string.IsNullOrWhiteSpace(acr))
                                        {
                                            lazerMods.Add(acr);
                                            if (acr.Equals("CL", StringComparison.OrdinalIgnoreCase)) hasClassic = true;
                                            if (acr.Equals("AT", StringComparison.OrdinalIgnoreCase)) isAuto = true;
                                        }
                                    }
                                    if (m.TryGetProperty("settings", out var setEl) && setEl.ValueKind == JsonValueKind.Object
                                        && setEl.TryGetProperty("speed_change", out var spdEl) && spdEl.TryGetDouble(out double sc)
                                        && double.IsFinite(sc) && sc >= 0.25 && sc <= 4.0)
                                    {
                                        rate = sc;
                                    }
                                }
                                if (lazerMods.Count > 0)
                                    modsText = string.Join(",", lazerMods);
                                if (hasClassic)
                                    scoreSystem = ScoreSystemKind.Classic;
                            }
                        }
                    }
                    catch
                    {
                        // Si el bloque JSON opcional falla, se conservan los metadatos binarios válidos
                    }
                }
            }

            bool useV2Acc = scoreSystem is ScoreSystemKind.ScoreV2 or ScoreSystemKind.LazerStandardised;
            double accuracy = StableScoresDatabase.ComputeManiaAccuracy(countGeki, count300, countKatu, count100, count50, countMiss, useV2Acc);
            DateTime playedUtc = timestampTicks >= DateTime.MinValue.Ticks && timestampTicks <= DateTime.MaxValue.Ticks
                ? new DateTime(timestampTicks, DateTimeKind.Utc)
                : DateTime.UtcNow;

            ScoreOrigin origin = isLazerOsr ? ScoreOrigin.OsuLazer : ScoreOrigin.ExternalReplay;
            string externalId = onlineId > 0
                ? $"{(isLazerOsr ? "lazer" : "osr")}-online:{onlineId}"
                : !string.IsNullOrEmpty(replayHash)
                    ? $"{(isLazerOsr ? "lazer" : "osr")}-r:{replayHash}"
                    : $"{(isLazerOsr ? "lazer" : "osr")}-t:{timestampTicks}";

            string stableId = StableScoresDatabase.ComputeStableId(origin, beatmapHash, externalId, timestampTicks, totalScore, maxCombo, legacyMods, 0);

            return new UnifiedScoreEntry
            {
                StableId = stableId,
                BeatmapHash = beatmapHash,
                Origin = origin,
                ExternalId = externalId,
                PlayedAtUtc = playedUtc,
                Ruleset = "osu!mania",
                ScoreSystem = scoreSystem,
                PlayerName = playerName,
                OriginalScore = totalScore,
                OriginalAccuracy = accuracy,
                Grade = StableScoresDatabase.ComputeGrade(accuracy, countMiss, legacyMods),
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
                HasReplay = hasFrames && !string.IsNullOrEmpty(sourceFilePath),
                ReplayPath = sourceFilePath,
                ReplayHash = replayHash,
                CanReconstruct = hasFrames && !string.IsNullOrEmpty(sourceFilePath),
                ReplayStatus = hasFrames && !string.IsNullOrEmpty(sourceFilePath)
                    ? ReplayResolutionStatus.FoundCompatible
                    : ReplayResolutionStatus.NotFound,
                TimingProvenance = MetricProvenance.Unavailable,
                AnalysisLimitationNote = hasFrames
                    ? "Métricas de timing (UR, offset, histograma) se reconstruyen al abrir el análisis sobre el beatmap local."
                    : "El archivo .osr no contiene frames de replay; solo están disponibles las estadísticas básicas."
            };
        }
    }
}
