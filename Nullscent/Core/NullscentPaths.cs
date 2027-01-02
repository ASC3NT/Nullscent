#nullable enable

using System;
using System.IO;

namespace Nullscent.Core
{
    public enum NullscentRuntimeMode
    {
        Production,
        Development,
        Portable,
        Custom
    }

    /// <summary>
    /// Fuente única de verdad para todas las rutas de instalación, datos persistentes, caché y logs.
    /// Separa estrictamente los binarios de instalación (solo lectura) de los datos de usuario,
    /// aislando los entornos de Producción (%LocalAppData%\Nullscent.Data), Desarrollo (%LocalAppData%\Nullscent.Dev)
    /// y Modo Portable explícito (portable.txt / --portable).
    /// </summary>
    public sealed class NullscentPaths
    {
        public const string ProductionDataFolderName = "Nullscent.Data";
        public const string DevelopmentDataFolderName = "Nullscent.Dev";
        public const string PortableMarkerFileName = "portable.txt";
        public const string PortableDotMarkerFileName = ".portable";
        public const string DataDirEnvVar = "NULLSCENT_DATA_DIR";
        public const string EnvironmentEnvVar = "NULLSCENT_ENV";

        private static NullscentPaths? _current;
        private static readonly object InitGate = new();

        public NullscentRuntimeMode Mode { get; }
        public string InstallDirectory { get; }
        public string DataDirectory { get; }
        public string CacheDirectory { get; }
        public string LogsDirectory { get; }

        public string BuiltInSkinsDirectory => Path.Combine(InstallDirectory, "Skins");
        public string DefaultFontPath => Path.Combine(InstallDirectory, "fuente.otf");

        public string SettingsFilePath => Path.Combine(DataDirectory, "settings.json");
        public string ScoresFilePath => Path.Combine(DataDirectory, "scores.json");
        public string PlayerHistoryFilePath => Path.Combine(DataDirectory, "play_history.jsonl");
        public string PracticeDataFilePath => Path.Combine(DataDirectory, "practice-data.json");
        public string PracticeCollectionsFilePath => Path.Combine(DataDirectory, "practice-collections.json");
        public string ProfilesDirectory => Path.Combine(DataDirectory, "Profiles");
        public string HudPresetsDirectory => Path.Combine(DataDirectory, "HudPresets");
        public string HudLayoutFilePath => Path.Combine(DataDirectory, "hud-layout.json");
        public string ThemeFilePath => Path.Combine(DataDirectory, "theme.json");
        public string SongsDirectory => Path.Combine(DataDirectory, "Songs");
        public string SkinsDirectory => Path.Combine(DataDirectory, "Skins");
        public string ReplaysDirectory => Path.Combine(DataDirectory, "Replays");
        public string ScreenshotsDirectory => Path.Combine(DataDirectory, "Screenshots");
        public string DefaultBeatmapCachePath => Path.Combine(CacheDirectory, "beatmap-cache.json");
        public string ErrorLogFilePath => Path.Combine(LogsDirectory, "nullscent-errors.log");

        private NullscentPaths(NullscentRuntimeMode mode, string installDirectory, string dataDirectory)
        {
            Mode = mode;
            InstallDirectory = NormalizeDirectory(installDirectory);
            DataDirectory = NormalizeDirectory(dataDirectory);
            CacheDirectory = Path.Combine(DataDirectory, "Cache");
            LogsDirectory = mode == NullscentRuntimeMode.Portable
                ? DataDirectory
                : Path.Combine(DataDirectory, "Logs");
        }

        public static NullscentPaths Current
        {
            get
            {
                if (_current != null) return _current;
                lock (InitGate)
                {
                    return _current ??= ResolveDefault(Array.Empty<string>());
                }
            }
        }

        /// <summary>
        /// Inicializa la instancia global con los argumentos de línea de comandos del proceso.
        /// Debe llamarse una sola vez al inicio de Program.Main antes de acceder a cualquier store.
        /// </summary>
        public static NullscentPaths Initialize(string[] args)
        {
            lock (InitGate)
            {
                _current = ResolveDefault(args ?? Array.Empty<string>());
                return _current;
            }
        }

        public string GetLogFilePath(bool diagnosticRun) =>
            diagnosticRun
                ? Path.Combine(InstallDirectory, "nullscent-tests.log")
                : Path.Combine(LogsDirectory, "nullscent_log.txt");

        /// <summary>
        /// Resuelve una ruta configurada por el usuario. Las rutas relativas se anclan siempre
        /// a DataDirectory (nunca a Environment.CurrentDirectory).
        /// </summary>
        public string ResolveUserPath(string? configuredPath, string defaultFullPath)
        {
            if (string.IsNullOrWhiteSpace(configuredPath))
                return NormalizeDirectory(defaultFullPath);

            string trimmed = configuredPath.Trim();
            string resolved = Path.IsPathRooted(trimmed)
                ? Path.GetFullPath(trimmed)
                : Path.GetFullPath(trimmed, DataDirectory);
            return NormalizeDirectory(resolved);
        }

        public void EnsureBaseDirectories()
        {
            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(CacheDirectory);
            Directory.CreateDirectory(LogsDirectory);
        }

        private static NullscentPaths ResolveDefault(string[] args)
        {
#if DEBUG
            const bool isDebugBuild = true;
#else
            const bool isDebugBuild = false;
#endif
            string installDir = AppContext.BaseDirectory;
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string? dataDirEnv = Environment.GetEnvironmentVariable(DataDirEnvVar);
            string? envName = Environment.GetEnvironmentVariable(EnvironmentEnvVar);
            bool hasPortableMarker = File.Exists(Path.Combine(installDir, PortableMarkerFileName))
                || File.Exists(Path.Combine(installDir, PortableDotMarkerFileName));

            return Resolve(installDir, localAppData, args, dataDirEnv, envName, hasPortableMarker, isDebugBuild);
        }

        /// <summary>
        /// Resolución pura y determinista del entorno sin heurísticas basadas en nombres de carpetas.
        /// Prioridad explícita:
        /// 1. --data-dir / NULLSCENT_DATA_DIR (Custom)
        /// 2. --portable / portable.txt / .portable (Portable)
        /// 3. #if DEBUG / NULLSCENT_ENV=Development (Development)
        /// 4. Production (%LocalAppData%\Nullscent.Data)
        /// </summary>
        internal static NullscentPaths Resolve(
            string installDirectory,
            string localAppDataDirectory,
            string[] args,
            string? dataDirEnvironmentVariable,
            string? environmentName,
            bool hasPortableMarker,
            bool isDebugBuild)
        {
            if (string.IsNullOrWhiteSpace(installDirectory))
                throw new ArgumentException("Install directory is required.", nameof(installDirectory));

            string? cliDataDir = ParseDataDirArg(args);
            string? explicitDataDir = !string.IsNullOrWhiteSpace(cliDataDir)
                ? cliDataDir
                : (!string.IsNullOrWhiteSpace(dataDirEnvironmentVariable) ? dataDirEnvironmentVariable : null);

            if (!string.IsNullOrWhiteSpace(explicitDataDir))
            {
                string resolvedCustom = Path.IsPathRooted(explicitDataDir.Trim())
                    ? explicitDataDir.Trim()
                    : Path.GetFullPath(explicitDataDir.Trim(), installDirectory);
                return new NullscentPaths(NullscentRuntimeMode.Custom, installDirectory, resolvedCustom);
            }

            if (HasFlag(args, "--portable") || hasPortableMarker)
            {
                return new NullscentPaths(NullscentRuntimeMode.Portable, installDirectory, installDirectory);
            }

            bool explicitDevelopment = string.Equals(environmentName?.Trim(), "Development", StringComparison.OrdinalIgnoreCase);
            bool explicitProduction = string.Equals(environmentName?.Trim(), "Production", StringComparison.OrdinalIgnoreCase);

            if ((isDebugBuild && !explicitProduction) || explicitDevelopment)
            {
                string devRoot = string.IsNullOrWhiteSpace(localAppDataDirectory)
                    ? Path.Combine(installDirectory, DevelopmentDataFolderName)
                    : Path.Combine(localAppDataDirectory, DevelopmentDataFolderName);
                return new NullscentPaths(NullscentRuntimeMode.Development, installDirectory, devRoot);
            }

            string prodRoot = string.IsNullOrWhiteSpace(localAppDataDirectory)
                ? Path.Combine(installDirectory, ProductionDataFolderName)
                : Path.Combine(localAppDataDirectory, ProductionDataFolderName);
            return new NullscentPaths(NullscentRuntimeMode.Production, installDirectory, prodRoot);
        }

        private static string? ParseDataDirArg(string[] args)
        {
            if (args == null || args.Length == 0) return null;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg.Equals("--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    return args[i + 1];
                if (arg.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
                    return arg.Substring("--data-dir=".Length);
            }
            return null;
        }

        private static bool HasFlag(string[] args, string flag)
        {
            if (args == null || args.Length == 0) return false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static string NormalizeDirectory(string path) =>
            Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
