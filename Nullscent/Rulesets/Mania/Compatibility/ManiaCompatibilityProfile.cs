#nullable enable

using Nullscent.Config;
using System;

namespace Nullscent.Rulesets.Mania.Compatibility
{
    /// <summary>
    /// Perfil explícito de compatibilidad de osu!mania (Fase 9N, Sección C).
    /// Separa cliente de origen, sistema de scoring, semántica de juicio y política de combo/LN
    /// en lugar de colapsar todas las dimensiones en un único booleano IsScoreV1.
    /// </summary>
    public enum ManiaCompatibilityProfile
    {
        Indeterminate = 0,
        OsuStableScoreV1 = 1,
        OsuStableScoreV2 = 2,
        OsuLazerNative = 3,
        OsuLazerClassic = 4,
        NullscentNative = 5
    }

    public readonly record struct ManiaProfileResolution(
        ManiaCompatibilityProfile Profile,
        ManiaGameplayRuleset EffectiveRuleset,
        bool UsesScoreV1,
        bool HasUnsupportedReplayMods,
        string? CompatibilityWarning);

    /// <summary>
    /// Resuelve el perfil de compatibilidad una sola vez al inicializar una sesión o reconstrucción
    /// (cero overhead por frame en Update/Draw).
    /// </summary>
    public static class ManiaCompatibilityResolver
    {
        public static ManiaProfileResolution ResolveForExternal(
            string? sourceFormat,
            bool? isScoreV1Flag,
            string? modsText,
            bool isLazerOrigin = false)
        {
            bool hasRandom = ContainsModToken(modsText, "RD");
            bool hasScoreV2 = ContainsModToken(modsText, "V2") || ContainsModToken(modsText, "ScoreV2");
            bool hasClassic = ContainsModToken(modsText, "CL") || ContainsModToken(modsText, "Classic");

            // Mirror (MR) es 100 % determinista sin semilla (col = keyCount - 1 - col) y está soportado.
            // Únicamente Random (RD) carece de semilla verificable para permutación histórica de columnas.
            string? modWarn = hasRandom
                ? "Mod Random (RD) detectado: la permutación histórica de columnas depende de semilla no verificable; la reconstrucción no es fiel."
                : null;

            if (isLazerOrigin)
            {
                if (hasClassic)
                {
                    return new ManiaProfileResolution(
                        ManiaCompatibilityProfile.OsuLazerClassic,
                        ManiaGameplayRuleset.Stable,
                        UsesScoreV1: false,
                        HasUnsupportedReplayMods: hasRandom,
                        CompatibilityWarning: modWarn ?? "Perfil osu!lazer Classic: compatibilidad parcial en colas LN y scoring estandarizado.");
                }

                return new ManiaProfileResolution(
                    ManiaCompatibilityProfile.OsuLazerNative,
                    ManiaGameplayRuleset.Lazer,
                    UsesScoreV1: false,
                    HasUnsupportedReplayMods: hasRandom,
                    CompatibilityWarning: modWarn);
            }

            if (hasScoreV2 || isScoreV1Flag == false)
            {
                return new ManiaProfileResolution(
                    ManiaCompatibilityProfile.OsuStableScoreV2,
                    ManiaGameplayRuleset.Lazer,
                    UsesScoreV1: false,
                    HasUnsupportedReplayMods: hasRandom,
                    CompatibilityWarning: modWarn);
            }

            if (isScoreV1Flag == true || string.Equals(sourceFormat, "osr", StringComparison.OrdinalIgnoreCase))
            {
                return new ManiaProfileResolution(
                    ManiaCompatibilityProfile.OsuStableScoreV1,
                    ManiaGameplayRuleset.Stable,
                    UsesScoreV1: true,
                    HasUnsupportedReplayMods: hasRandom,
                    CompatibilityWarning: modWarn);
            }

            return new ManiaProfileResolution(
                ManiaCompatibilityProfile.Indeterminate,
                ManiaGameplayRuleset.Stable,
                UsesScoreV1: true,
                HasUnsupportedReplayMods: hasRandom,
                CompatibilityWarning: modWarn ?? "Perfil de compatibilidad indeterminado por metadatos insuficientes.");
        }

        public static bool ContainsModToken(string? modsText, string token)
        {
            if (string.IsNullOrWhiteSpace(modsText)) return false;
            foreach (string part in modsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Equals(token, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }
}
