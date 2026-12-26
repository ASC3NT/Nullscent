#nullable enable

using System;
using System.Reflection;

namespace Nullscent.Core
{
    public enum UpdateChannel
    {
        Stable = 0,
        Alpha = 1,
        Tester = 2
    }

    /// <summary>
    /// Metadatos inmutables de compilación (versión SemVer, hash de commit y esquema de datos)
    /// para logs, reportes de error y verificación de compatibilidad de actualizaciones.
    /// </summary>
    public static class AppBuildInfo
    {
        /// <summary>
        /// Versión actual del esquema de datos persistentes en Nullscent.Data.
        /// Incrementar solo cuando un cambio en archivos persistentes rompa compatibilidad hacia atrás.
        /// </summary>
        public const int CurrentDataSchemaVersion = 1;

        /// <summary>
        /// Versión mínima hacia la que un downgrade mantiene compatibilidad segura con el esquema actual.
        /// </summary>
        public const string MinDowngradeCompatibleVersion = "0.1.3-alpha";

        public const string GitHubRepositoryUrl = "https://github.com/ASC3NT/Nullscent";

        public static string InformationalVersion { get; }
        public static string Version { get; }
        public static string CommitHash { get; }

        static AppBuildInfo()
        {
            var asm = typeof(AppBuildInfo).Assembly;
            string raw = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? asm.GetName().Version?.ToString()
                ?? "0.0.0-dev";

            InformationalVersion = raw;
            int plus = raw.IndexOf('+');
            if (plus >= 0)
            {
                Version = raw[..plus];
                string commit = raw[(plus + 1)..].Trim();
                CommitHash = commit.Length > 8 ? commit[..8] : (commit.Length > 0 ? commit : "unknown");
            }
            else
            {
                Version = raw;
                CommitHash = "unknown";
            }
        }

        public static string ChannelId(UpdateChannel channel) => channel switch
        {
            UpdateChannel.Stable => "win-stable",
            UpdateChannel.Alpha => "win-alpha",
            UpdateChannel.Tester => "win-tester",
            _ => "win-alpha"
        };

        public static string ChannelDisplayName(UpdateChannel channel) => channel switch
        {
            UpdateChannel.Stable => "Estable",
            UpdateChannel.Alpha => "Alpha",
            UpdateChannel.Tester => "Tester",
            _ => "Alpha"
        };

        public static bool IncludesPrereleases(UpdateChannel channel) => channel != UpdateChannel.Stable;

        public static string FormatBuildTag(UpdateChannel channel) =>
            $"v{Version} ({ChannelId(channel)}, commit {CommitHash})";
    }
}
