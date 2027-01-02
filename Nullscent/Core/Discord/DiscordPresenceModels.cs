#nullable enable

using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Nullscent.Config;

namespace Nullscent.Core.Discord
{
    public enum DiscordPrivacyMode : byte
    {
        Disabled = 0,
        Basic = 1,
        Detailed = 2
    }

    public enum RichPresenceStateKind : byte
    {
        MainMenu = 0,
        SongSelect = 1,
        Settings = 2,
        Gameplay = 3,
        GameplayPaused = 4,
        Autoplay = 5,
        Replay = 6,
        GhostReplay = 7,
        Results = 8,
        Analytics = 9,
        HudEditor = 10
    }

    /// <summary>
    /// Contrato extensible preparado para futuros modos de práctica (Fase 10), sin implementarlos aún.
    /// </summary>
    public enum PracticePresenceMode : byte
    {
        None = 0,
        SegmentPractice = 1,
        AbLoop = 2,
        ProgressiveRate = 3
    }

    /// <summary>
    /// Contexto inmutable de actividad publicado por Game1/pantallas hacia el coordinador de Rich Presence.
    /// Nunca debe incluir rutas locales, nombres de usuario del SO ni credenciales.
    /// </summary>
    public sealed record RichPresenceContext(
        RichPresenceStateKind StateKind,
        string? BeatmapTitle = null,
        string? BeatmapArtist = null,
        string? DifficultyName = null,
        int KeyCount = 0,
        double? StarRating = null,
        ManiaGameplayRuleset? Ruleset = null,
        double Rate = 1.0,
        string? ModsSummary = null,
        double? RemainingMs = null,
        bool IsTimelineLinear = true,
        PracticePresenceMode PracticeMode = PracticePresenceMode.None);

    /// <summary>
    /// Payload inmutable ya formateado y sanitizado para Discord IPC SET_ACTIVITY.
    /// Los campos de imagen son opcionales: cuando son null, se omite el bloque "assets"
    /// y Discord muestra el icono predeterminado de la aplicación.
    /// </summary>
    public sealed record RichPresenceActivity(
        string Details,
        string State,
        string? LargeImageKey,
        string? LargeImageText,
        string? SmallImageKey,
        string? SmallImageText,
        long? StartTimestampUnix,
        long? EndTimestampUnix);

    /// <summary>
    /// Recursos gráficos opcionales para Rich Presence (claves del portal o URLs HTTPS externas).
    /// Por defecto es completamente nulo para usar el icono oficial predeterminado de la aplicación
    /// sin enviar claves de recursos inexistentes.
    /// </summary>
    public sealed record DiscordAssetOptions(
        string? LargeImage = null,
        string? StatePlayImage = null,
        string? StateReplayImage = null,
        string? StatePauseImage = null,
        string? StatePracticeImage = null)
    {
        public static readonly DiscordAssetOptions Default = new();
    }

    /// <summary>
    /// Valida referencias opcionales de imagen para Discord IPC SET_ACTIVITY:
    /// - URLs externas estrictamente HTTPS (máx. 256 caracteres, sin credenciales embebidas).
    /// - Claves de asset ASCII seguras ([A-Za-z0-9_-], máx. 128 caracteres).
    /// Rechaza HTTP plano, file://, rutas locales o formatos inválidos.
    /// </summary>
    public static class DiscordAssetValidator
    {
        public const int MaxExternalUrlLength = 256;
        public const int MaxAssetKeyLength = 128;
        private static readonly Regex SafeAssetKeyPattern = new(@"^[A-Za-z0-9_-]{1,128}$", RegexOptions.Compiled);

        public static string? NormalizeAssetReference(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            string trimmed = raw.Trim();
            if (trimmed.Contains("://", StringComparison.Ordinal))
            {
                if (trimmed.Length > MaxExternalUrlLength)
                    return null;
                if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
                    return null;
                if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                    return null;
                if (string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
                    return null;
                return uri.AbsoluteUri;
            }

            if (trimmed.Length <= MaxAssetKeyLength && SafeAssetKeyPattern.IsMatch(trimmed))
                return trimmed;

            return null;
        }
    }

    /// <summary>
    /// Sanitiza y recorta campos de Discord respetando el límite de 128 bytes UTF-8,
    /// preservando surrogate pairs Unicode y bloqueando filtración de rutas locales.
    /// </summary>
    public static class DiscordFieldSanitizer
    {
        public const int MaxUtf8Bytes = 128;
        private static readonly Regex WindowsPathPattern = new(@"[A-Za-z]:\\[^\s""]+", RegexOptions.Compiled);
        private static readonly Regex UncPathPattern = new(@"\\\\[^\s""]+", RegexOptions.Compiled);

        public static string Sanitize(string? raw, int maxBytes = MaxUtf8Bytes)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            // Eliminar caracteres de control y neutralizar posibles rutas locales accidentales
            var sb = new StringBuilder(raw.Length);
            foreach (char ch in raw)
            {
                if (ch == '\r' || ch == '\n' || ch == '\t') sb.Append(' ');
                else if (!char.IsControl(ch)) sb.Append(ch);
            }

            string clean = sb.ToString().Trim();
            clean = WindowsPathPattern.Replace(clean, "[ruta]");
            clean = UncPathPattern.Replace(clean, "[ruta]");

            if (clean.Length == 0)
                return string.Empty;

            // Discord rechaza strings de longitud 1 en details/state; rellenar si ocurre
            if (clean.Length == 1)
                clean += " ";

            return TruncateUtf8(clean, Math.Max(4, maxBytes));
        }

        internal static string TruncateUtf8(string text, int maxBytes)
        {
            if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
                return text;

            const string ellipsis = "…";
            int ellipsisBytes = Encoding.UTF8.GetByteCount(ellipsis);
            int budget = Math.Max(0, maxBytes - ellipsisBytes);

            int byteCount = 0;
            int charLen = 0;
            for (int i = 0; i < text.Length; )
            {
                int step = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
                int b = Encoding.UTF8.GetByteCount(text, i, step);
                if (byteCount + b > budget)
                    break;
                byteCount += b;
                charLen = i + step;
                i += step;
            }

            return text[..charLen].TrimEnd() + ellipsis;
        }
    }

    public static class RichPresenceActivityFormatter
    {
        public static RichPresenceActivity? Format(
            RichPresenceContext ctx,
            DiscordPrivacyMode privacy,
            DateTimeOffset nowUtc,
            DiscordAssetOptions? assets = null)
        {
            if (privacy == DiscordPrivacyMode.Disabled)
                return null;

            assets ??= DiscordAssetOptions.Default;
            string? largeImage = DiscordAssetValidator.NormalizeAssetReference(assets.LargeImage);
            string? largeText = largeImage != null ? DiscordFieldSanitizer.Sanitize($"Nullscent v{AppBuildInfo.Version}") : null;

            if (privacy == DiscordPrivacyMode.Basic)
            {
                string basicState = ctx.StateKind switch
                {
                    RichPresenceStateKind.Gameplay or RichPresenceStateKind.GhostReplay => "En partida",
                    RichPresenceStateKind.GameplayPaused => "Partida en pausa",
                    RichPresenceStateKind.Autoplay => "Viendo Autoplay",
                    RichPresenceStateKind.Replay => "Revisando replay",
                    RichPresenceStateKind.SongSelect => "Seleccionando mapa",
                    RichPresenceStateKind.Results => "Viendo resultados",
                    RichPresenceStateKind.Analytics => "Analizando estadísticas",
                    RichPresenceStateKind.HudEditor => "Editando HUD",
                    RichPresenceStateKind.Settings => "En ajustes",
                    _ => "En el menú principal"
                };

                return new RichPresenceActivity(
                    Details: DiscordFieldSanitizer.Sanitize("Nullscent · osu!mania"),
                    State: DiscordFieldSanitizer.Sanitize(basicState),
                    LargeImageKey: largeImage,
                    LargeImageText: largeText,
                    SmallImageKey: null,
                    SmallImageText: null,
                    StartTimestampUnix: null,
                    EndTimestampUnix: null);
            }

            // Modo Detailed
            string mapLabel = BuildMapLabel(ctx);
            string metaLine = BuildMetaLine(ctx);

            // Solo publicar EndTimestamp si el reloj avanza linealmente a 1.00x (sin pausa ni velocidad alterada)
            long? endUnix = null;
            if (ctx.IsTimelineLinear &&
                Math.Abs(ctx.Rate - 1.0) < 0.01 &&
                ctx.RemainingMs.HasValue &&
                ctx.RemainingMs.Value > 1000.0 &&
                ctx.StateKind is RichPresenceStateKind.Gameplay or RichPresenceStateKind.GhostReplay or RichPresenceStateKind.Autoplay or RichPresenceStateKind.Replay)
            {
                endUnix = nowUtc.AddMilliseconds(ctx.RemainingMs.Value).ToUnixTimeSeconds();
            }

            static (string? key, string? text) ResolveSmall(string? rawAsset, string tooltip)
            {
                string? normalized = DiscordAssetValidator.NormalizeAssetReference(rawAsset);
                return normalized != null ? (normalized, DiscordFieldSanitizer.Sanitize(tooltip)) : (null, null);
            }

            return ctx.StateKind switch
            {
                RichPresenceStateKind.MainMenu => new RichPresenceActivity(
                    DiscordFieldSanitizer.Sanitize("En el menú principal"),
                    DiscordFieldSanitizer.Sanitize("Cliente de práctica osu!mania"),
                    largeImage, largeText,
                    null, null, null, null),

                RichPresenceStateKind.SongSelect => new RichPresenceActivity(
                    DiscordFieldSanitizer.Sanitize("Seleccionando beatmap"),
                    DiscordFieldSanitizer.Sanitize(string.IsNullOrEmpty(mapLabel) ? "Explorando biblioteca" : mapLabel),
                    largeImage, largeText,
                    null, null, null, null),

                RichPresenceStateKind.Settings => new RichPresenceActivity(
                    DiscordFieldSanitizer.Sanitize("En ajustes"),
                    DiscordFieldSanitizer.Sanitize("Configurando Nullscent"),
                    largeImage, largeText,
                    null, null, null, null),

                RichPresenceStateKind.Analytics => BuildWithOptionalSmall(
                    DiscordFieldSanitizer.Sanitize("Analítica del jugador"),
                    DiscordFieldSanitizer.Sanitize("Revisando rendimiento histórico"),
                    largeImage, largeText,
                    ResolveSmall(assets.StatePracticeImage, "Analítica"), null, null),

                RichPresenceStateKind.HudEditor => BuildWithOptionalSmall(
                    DiscordFieldSanitizer.Sanitize("Editor visual de HUD"),
                    DiscordFieldSanitizer.Sanitize("Personalizando interfaz"),
                    largeImage, largeText,
                    ResolveSmall(assets.StatePracticeImage, "HUD Editor"), null, null),

                RichPresenceStateKind.GameplayPaused => BuildWithOptionalSmall(
                    DiscordFieldSanitizer.Sanitize(string.IsNullOrEmpty(mapLabel) ? "Partida en pausa" : mapLabel),
                    DiscordFieldSanitizer.Sanitize($"En pausa · {metaLine}"),
                    largeImage, largeText,
                    ResolveSmall(assets.StatePauseImage, "En pausa"), null, null),

                RichPresenceStateKind.Autoplay => BuildWithOptionalSmall(
                    DiscordFieldSanitizer.Sanitize(string.IsNullOrEmpty(mapLabel) ? "Autoplay" : mapLabel),
                    DiscordFieldSanitizer.Sanitize($"Autoplay · {metaLine}"),
                    largeImage, largeText,
                    ResolveSmall(assets.StateReplayImage, "Autoplay"), null, endUnix),

                RichPresenceStateKind.Replay => BuildWithOptionalSmall(
                    DiscordFieldSanitizer.Sanitize(string.IsNullOrEmpty(mapLabel) ? "Viendo Replay" : mapLabel),
                    DiscordFieldSanitizer.Sanitize($"Replay · {metaLine}"),
                    largeImage, largeText,
                    ResolveSmall(assets.StateReplayImage, "Replay 2.0"), null, endUnix),

                RichPresenceStateKind.GhostReplay => BuildWithOptionalSmall(
                    DiscordFieldSanitizer.Sanitize(string.IsNullOrEmpty(mapLabel) ? "Jugando vs Ghost" : mapLabel),
                    DiscordFieldSanitizer.Sanitize($"vs Ghost · {metaLine}"),
                    largeImage, largeText,
                    ResolveSmall(assets.StatePlayImage, "Ghost Replay"), null, endUnix),

                RichPresenceStateKind.Results => new RichPresenceActivity(
                    DiscordFieldSanitizer.Sanitize(string.IsNullOrEmpty(mapLabel) ? "Resultados" : mapLabel),
                    DiscordFieldSanitizer.Sanitize($"Resultados · {metaLine}"),
                    largeImage, largeText,
                    null, null, null, null),

                _ => BuildWithOptionalSmall(
                    DiscordFieldSanitizer.Sanitize(string.IsNullOrEmpty(mapLabel) ? "Jugando" : mapLabel),
                    DiscordFieldSanitizer.Sanitize(ctx.PracticeMode != PracticePresenceMode.None ? $"Práctica · {metaLine}" : metaLine),
                    largeImage, largeText,
                    ctx.PracticeMode != PracticePresenceMode.None
                        ? ResolveSmall(assets.StatePracticeImage, "Práctica")
                        : ResolveSmall(assets.StatePlayImage, "Jugando"),
                    null, endUnix)
            };
        }

        private static RichPresenceActivity BuildWithOptionalSmall(
            string details,
            string state,
            string? largeImage,
            string? largeText,
            (string? key, string? text) small,
            long? startUnix,
            long? endUnix) =>
            new(details, state, largeImage, largeText, small.key, small.text, startUnix, endUnix);

        private static string BuildMapLabel(RichPresenceContext ctx)
        {
            if (string.IsNullOrWhiteSpace(ctx.BeatmapTitle))
                return string.Empty;
            string baseName = string.IsNullOrWhiteSpace(ctx.BeatmapArtist)
                ? ctx.BeatmapTitle.Trim()
                : $"{ctx.BeatmapArtist.Trim()} - {ctx.BeatmapTitle.Trim()}";
            return string.IsNullOrWhiteSpace(ctx.DifficultyName)
                ? baseName
                : $"{baseName} [{ctx.DifficultyName.Trim()}]";
        }

        private static string BuildMetaLine(RichPresenceContext ctx)
        {
            var sb = new StringBuilder(64);
            if (ctx.KeyCount > 0) sb.Append(ctx.KeyCount).Append('K');
            if (ctx.StarRating.HasValue && double.IsFinite(ctx.StarRating.Value) && ctx.StarRating.Value > 0)
            {
                if (sb.Length > 0) sb.Append(" · ");
                sb.Append(ctx.StarRating.Value.ToString("0.00", CultureInfo.InvariantCulture)).Append('★');
            }
            if (ctx.Ruleset.HasValue)
            {
                if (sb.Length > 0) sb.Append(" · ");
                sb.Append(ctx.Ruleset.Value == ManiaGameplayRuleset.Lazer ? "Lazer" : "Classic");
            }
            if (Math.Abs(ctx.Rate - 1.0) >= 0.01)
            {
                if (sb.Length > 0) sb.Append(" · ");
                sb.Append(ctx.Rate.ToString("0.00", CultureInfo.InvariantCulture)).Append('x');
            }
            if (!string.IsNullOrWhiteSpace(ctx.ModsSummary) && !ctx.ModsSummary.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                if (sb.Length > 0) sb.Append(" +");
                sb.Append(ctx.ModsSummary.Trim());
            }
            return sb.Length > 0 ? sb.ToString() : "osu!mania";
        }
    }
}
