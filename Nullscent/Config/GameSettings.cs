#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Nullscent.Skin;

namespace Nullscent.Config
{
    public enum FrameLimiterMode
    {
        VSync, VSyncVrr, Refresh2x, Refresh4x, Refresh8x, BasicallyUnlimited, Uncapped
    }

    public enum HitErrorBarStyle
    {
        Lazer,
        Legacy
    }

    public enum KeyOverlayVisibility
    {
        Off,
        ReplaysOnly,
        Always
    }

    public enum KeyOverlayStyle
    {
        Flow,
        Compact
    }

    public enum KeyOverlayPosition
    {
        Right,
        Left
    }

    public enum MapProgressStyle
    {
        Off,
        HorizontalBar,
        Circular,
        VerticalBar,
        TextOnly,
        BarWithText
    }

    public enum MapProgressTimeMode
    {
        ElapsedAndTotal,
        Remaining,
        Percentage,
        ElapsedRemainingPercent
    }

    public enum ManiaGameplayRuleset
    {
        Stable,
        Lazer
    }

    public enum WindowDisplayMode
    {
        Windowed,
        Borderless,
        ExclusiveFullscreen
    }

    public enum PresentationBackend
    {
        /// <summary>
        /// Hybrid DXGI: FlipDiscard en Windowed y Borderless; Sequential nativo en ExclusiveFullscreen.
        /// Conserva el valor serializado 0 para compatibilidad con configuraciones existentes.
        /// </summary>
        HybridDxgi = 0,

        /// <summary>
        /// Flip Model: FlipDiscard (3 buffers, MaxFrameLatency=2 sin VSync / 1 con VSync) en
        /// Windowed, Borderless y ExclusiveFullscreen. Predeterminado para nuevas instalaciones.
        /// Conserva el valor serializado 1 de la opción experimental previa.
        /// </summary>
        FlipModel = 1,

        /// <summary>
        /// Legacy DXGI: backend nativo de MonoGame WindowsDX (Sequential) para máxima compatibilidad.
        /// Conserva el valor serializado 2.
        /// </summary>
        LegacyDxgi = 2
    }

    /// <summary>
    /// Configuración global del juego.
    /// Almacena preferencias del usuario, rutas, ajustes de audio/video/gameplay.
    /// Se serializa/deserializa desde un archivo JSON.
    /// </summary>
    public class GameSettings
    {
        // === RUTAS ===

        /// <summary>
        /// Directorio donde se encuentran las canciones/beatmaps.
        /// Default: ./Songs/
        /// </summary>
        public string SongsDirectory { get; set; } = "./Songs/";
        public string? StableLibraryPath { get; set; }

        /// <summary>
        /// Ruta heredada de instalaciones anteriores. Se conserva para migración.
        /// </summary>
        public string SkinDirectory { get; set; } = "./Skins/";

        public string? SkinsRootDirectory { get; set; }
        public string? SelectedSkinDirectory { get; set; }

        public string ResolveSongsDirectory(string? baseDirectory = null)
        {
            if (string.IsNullOrWhiteSpace(baseDirectory))
                return Core.NullscentPaths.Current.ResolveUserPath(SongsDirectory, Core.NullscentPaths.Current.SongsDirectory);

            string raw = string.IsNullOrWhiteSpace(SongsDirectory) ? "./Songs/" : SongsDirectory.Trim();
            return Path.IsPathRooted(raw) ? Path.GetFullPath(raw) : Path.GetFullPath(raw, baseDirectory);
        }

        public (string Root, string? Selected) ResolveSkinPaths(string? baseDirectory = null)
        {
            string anchor = string.IsNullOrWhiteSpace(baseDirectory)
                ? Core.NullscentPaths.Current.DataDirectory
                : baseDirectory;
            if (!string.IsNullOrWhiteSpace(SkinsRootDirectory))
            {
                string? selected = string.IsNullOrWhiteSpace(SelectedSkinDirectory) ? null
                    : SelectedSkinDirectory.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase)
                        ? SelectedSkinDirectory : Path.GetFullPath(SelectedSkinDirectory, anchor);
                return (Path.GetFullPath(SkinsRootDirectory, anchor), selected);
            }

            string raw = string.IsNullOrWhiteSpace(SkinDirectory) ? "./Skins/" : SkinDirectory;
            string legacy = Path.GetFullPath(raw, anchor);
            string trimmedLegacy = legacy.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileName(trimmedLegacy);
            if (name.Equals("Skin", StringComparison.OrdinalIgnoreCase))
            {
                // Avoid creating a duplicate "Skin" directory alongside the standard "Skins" folder
                // unless the legacy "Skin" folder already exists with user content.
                string siblingSkins = Path.Combine(Path.GetDirectoryName(trimmedLegacy) ?? anchor, "Skins");
                bool legacyHasContent = Directory.Exists(trimmedLegacy) && Directory.EnumerateFileSystemEntries(trimmedLegacy).Any();
                if (!legacyHasContent && Directory.Exists(siblingSkins))
                    return (Path.GetFullPath(siblingSkins), null);
                return (trimmedLegacy, null);
            }
            if (name.Equals("Skins", StringComparison.OrdinalIgnoreCase))
                return (trimmedLegacy, null);
            return (Path.GetDirectoryName(trimmedLegacy) ?? Path.GetFullPath("./Skins/", anchor), trimmedLegacy);
        }

        // === AUDIO ===

        /// <summary>
        /// Volumen global del juego (0.0 - 1.0).
        /// </summary>
        public float MasterVolume { get; set; } = 0.30f;

        /// <summary>
        /// Volumen de la música (0.0 - 1.0).
        /// </summary>
        public float MusicVolume { get; set; } = 0.8f;

        /// <summary>
        /// Volumen de los hitsounds (0.0 - 1.0).
        /// </summary>
        public float HitsoundVolume { get; set; } = 0.6f;

        /// <summary>
        /// Offset global de audio en milisegundos.
        /// Positivo = audio adelantado (notas aparecen antes).
        /// Negativo = audio atrasado (notas aparecen después).
        /// </summary>
        public double GlobalAudioOffset { get; set; } = 0.0;

        // === GAMEPLAY ===

        /// <summary>
        /// Velocidad de scroll (1-40). Controla qué tan rápido bajan las notas.
        /// Más alto = notas más rápidas (menos tiempo visible).
        /// </summary>
        public int ScrollSpeed { get; set; } = 20;

        /// <summary>
        /// Posición del receptor (hit position) como porcentaje de la altura de pantalla (0.0 - 1.0).
        /// Default: 0.88 (88% desde arriba = cerca de la parte inferior).
        /// </summary>
        public float ReceptorPosition { get; set; } = 0.88f;

        /// <summary>
        /// Use the active skin's hit position. When disabled, ReceptorPosition is the
        /// explicit user override and takes precedence over the skin.
        /// </summary>
        public bool UseSkinReceptorPosition { get; set; } = true;

        /// <summary>Use the active skin's stage orientation when it defines one.</summary>
        public bool UseSkinScrollDirection { get; set; } = true;

        /// <summary>
        /// Indica si el scroll es hacia abajo (true) o hacia arriba (false).
        /// Default: true (notas caen hacia abajo, estilo osu!mania).
        /// </summary>
        public bool DownScroll { get; set; } = true;

        /// <summary>
        /// Indica si el health drain está habilitado (modo hardcore).
        /// False = modo práctica (no puedes morir).
        /// </summary>
        public bool HealthDrainEnabled { get; set; } = false;

        /// <summary>
        /// Reglas de gameplay de osu!mania (ventanas de OD, HP, precisión, LN y combo).
        /// Default: Stable (osu!stable Classic).
        /// </summary>
        public ManiaGameplayRuleset GameplayRuleset { get; set; } = ManiaGameplayRuleset.Stable;

        // === DISCORD RICH PRESENCE (FASE 8) ===

        /// <summary>
        /// Nivel de privacidad de Discord Rich Presence (Desactivado, Básico o Detallado).
        /// Aplicable en caliente sin reiniciar el cliente.
        /// </summary>
        public Core.Discord.DiscordPrivacyMode DiscordRpcMode { get; set; } = Core.Discord.DiscordPrivacyMode.Disabled;

        /// <summary>
        /// Override opcional del Application ID de Discord. Si está vacío, se usa el Application ID oficial de producción
        /// (1588772215770325126) o la variable de entorno NULLSCENT_DISCORD_APP_ID.
        /// </summary>
        public string DiscordApplicationId { get; set; } = string.Empty;

        // === ADVANCED PRACTICE SYSTEM (FASE 9) ===

        public Core.Practice.AbLoopConfig AbLoop { get; set; } = new();
        public Core.Practice.ProgressiveRateConfig ProgressiveRate { get; set; } = new();
        public Core.Practice.SmartAutoRetryConfig SmartAutoRetry { get; set; } = new();
        public Core.Practice.CountdownConfig Countdown { get; set; } = new();
        public Core.Practice.ColumnPracticeConfig ColumnPractice { get; set; } = new();
        public Core.Practice.MetronomeConfig Metronome { get; set; } = new();

        // === SETTINGS DISCOVERY (FASE 9L) ===
        public System.Collections.Generic.List<string> FavoriteSettingIds { get; set; } = new();
        public System.Collections.Generic.List<string> RecentSettingIds { get; set; } = new();

        // === VIDEO ===

        /// <summary>
        /// Ancho de ventana en píxeles.
        /// </summary>
        public int WindowWidth { get; set; } = 1280;

        /// <summary>
        /// Alto de ventana en píxeles.
        /// </summary>
        public int WindowHeight { get; set; } = 720;

        /// <summary>
        /// Indica si la ventana está en modo fullscreen (campo legado sincronizado con DisplayMode).
        /// </summary>
        public bool Fullscreen { get; set; } = false;

        /// <summary>
        /// Modo de pantalla explícito: Windowed, Borderless (DWM) o ExclusiveFullscreen (DXGI hardware flip, menor latencia).
        /// </summary>
        public WindowDisplayMode? DisplayMode { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public WindowDisplayMode EffectiveDisplayMode =>
            DisplayMode ?? (Fullscreen ? WindowDisplayMode.ExclusiveFullscreen : WindowDisplayMode.Windowed);

        /// <summary>
        /// Backend de presentación Direct3D 11 / DXGI.
        /// FlipModel = FlipDiscard (3B, Lat=2 sin VSync / 1 con VSync) en Windowed, Borderless y ExclusiveFullscreen (predeterminado);
        /// HybridDxgi = FlipDiscard en Ventana/Borderless y Sequential nativo en ExclusiveFullscreen;
        /// LegacyDxgi = backend nativo de MonoGame.
        /// </summary>
        public PresentationBackend PresentationBackend { get; set; } = PresentationBackend.FlipModel;

        /// <summary>
        /// Indica si VSync está habilitado.
        /// </summary>
        public bool VSync { get; set; } = true;

        /// <summary>
        /// Escala la velocidad base entre mapas según su BPM principal, tomando 120 BPM como referencia.
        /// </summary>
        public bool ScaleScrollSpeedWithBPM { get; set; } = false;

        /// <summary>Habilita la sincronización solo-lectura de puntuaciones externas (osu!stable scores.db y replays .osr).</summary>
        public bool EnableExternalScoreSync { get; set; } = true;

        /// <summary>Carpeta opcional de replays .osr exportados desde osu!lazer (solo lectura).</summary>
        public string OsuLazerExportsPath { get; set; } = string.Empty;

        /// <summary>Habilita las recomendaciones locales de práctica en Song Select y Analítica.</summary>
        public bool EnablePracticeRecommendations { get; set; } = true;

        /// <summary>
        /// Límite de FPS (0 = sin límite).
        /// </summary>
        public int FPSLimit { get; set; } = 0;

        // Null preserves the original VSync/FPSLimit preference when opening an older settings file.
        public FrameLimiterMode? FrameLimiter { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public FrameLimiterMode EffectiveFrameLimiter =>
            FrameLimiter is { } mode && Enum.IsDefined(mode) ? mode
                : VSync ? FrameLimiterMode.VSync : FrameLimiterMode.BasicallyUnlimited;

        /// <summary>
        /// Escala de UI (0.5 - 2.0).
        /// </summary>
        public float UIScale { get; set; } = 1.0f;

        // === SKINNING ===

        /// <summary>
        /// Indica si se prefieren texturas de alta resolución (@2x) si están disponibles.
        /// </summary>
        public bool HighResolutionSkins { get; set; } = true;
        public bool MyPcSucks { get; set; }

        /// <summary>
        /// Multiplicador de escala de altura para las notas en la skin (0.5 - 2.0).
        /// </summary>
        public float SkinNoteHeightScale { get; set; } = 1.0f;

        /// <summary>
        /// Multiplicador de escala de altura para los receptores en la skin (0.5 - 2.0).
        /// </summary>
        public float SkinReceptorHeightScale { get; set; } = 1.0f;

        /// <summary>Interpretation used for osu! legacy skins. Native skins are unaffected.</summary>
        public LegacySkinCompatibilityMode LegacySkinCompatibilityMode { get; set; } = Nullscent.Skin.LegacySkinCompatibilityMode.Stable;

        /// <summary>
        /// Indica si los hitsounds de la skin sobrescriben a los del beatmap.
        /// </summary>
        public bool OverrideMapHitsounds { get; set; } = false;

        /// <summary>
        public bool ShowFPS { get; set; } = false;

        /// <summary>
        /// Cadena de texto serializada con los mapeos de teclas del usuario.
        /// </summary>
        public string? CustomKeybinds { get; set; } = null;

        /// <summary>
        /// Dim del fondo (0.0 - 1.0, 0 = sin dim, 1 = totalmente oscuro).
        /// </summary>
        public float BackgroundDim { get; set; } = 0.7f;

        /// <summary>
        /// Mostrar approach circles.
        /// </summary>
        public bool ShowApproachCircles { get; set; } = true;

        /// <summary>
        /// Mostrar lighting de teclas.
        /// </summary>
        public bool ShowHitLighting { get; set; } = true;

        /// <summary>
        /// Mostrar barra de error de golpes (Hit Error Bar).
        /// </summary>
        public bool ShowHitErrorBar { get; set; } = true;
        public HitErrorBarStyle HitErrorBarStyle { get; set; } = HitErrorBarStyle.Lazer;
        public float ScoreMeterScale { get; set; } = 1f;

        /// <summary>
        /// Visibilidad del overlay de teclas en gameplay (Desactivado, Solo replays, Siempre).
        /// </summary>
        public KeyOverlayVisibility KeyOverlayVisibility { get; set; } = KeyOverlayVisibility.ReplaysOnly;
        public KeyOverlayStyle KeyOverlayStyle { get; set; } = KeyOverlayStyle.Flow;
        public KeyOverlayPosition KeyOverlayPosition { get; set; } = KeyOverlayPosition.Right;
        public bool KeyOverlayShowKps { get; set; } = true;
        public float KeyOverlayScale { get; set; } = 1.0f;

        /// <summary>
        /// Indicador dinámico de duración y progreso del mapa (Fase 1D).
        /// </summary>
        public MapProgressStyle MapProgressStyle { get; set; } = MapProgressStyle.HorizontalBar;
        public MapProgressTimeMode MapProgressTimeMode { get; set; } = MapProgressTimeMode.ElapsedAndTotal;
        public bool MapProgressUseRealTime { get; set; } = true;
        public float MapProgressScale { get; set; } = 1.0f;
        public float MapProgressOpacity { get; set; } = 0.90f;

        /// <summary>
        /// Contadores de práctica y panel de estadísticas en tiempo real (Fases 1E y 1F).
        /// </summary>
        public bool ShowPracticeCounters { get; set; } = false;
        public bool ShowLiveStatsHud { get; set; } = false;

        /// <summary>
        /// Mostrar divisores de lanes.
        /// </summary>
        public bool ShowLaneDividers { get; set; } = true;

        /// <summary>
        /// Multiplicador de velocidad de notas (0.5 - 2.0).
        /// </summary>
        public float NoteSpeedMultiplier { get; set; } = 1.0f;

        /// <summary>
        /// Ignorar samples del beatmap (usar skin siempre).
        /// </summary>
        public bool IgnoreBeatmapSamples { get; set; } = false;

        /// <summary>
        /// Preview de audio en song select.
        /// </summary>
        public bool AudioPreview { get; set; } = true;

        /// <summary>
        /// Sensibilidad del mouse.
        /// </summary>
        public float MouseSensitivity { get; set; } = 1.0f;

        /// <summary>
        /// Usar raw input.
        /// </summary>
        public bool RawInput { get; set; } = false;

        /// <summary>
        /// Deshabilitar scroll del mouse en gameplay.
        /// </summary>
        public bool DisableMouseWheelInGameplay { get; set; } = true;

        /// <summary>
        /// Usar hitsounds de la skin.
        /// </summary>
        public bool UseSkinHitsounds { get; set; } = true;

        /// <summary>
        /// Reservado para una fase posterior. No se presenta ni se aplica todavía.
        /// </summary>
        public bool UseBeatmapSkin { get; set; } = false;

        /// <summary>
        public float CursorSize { get; set; } = 1.0f;

        /// <summary>
        /// Indica si las capturas de pantalla se guardan comprimidas (PNG, true) o no (BMP, false).
        /// Default: true.
        /// </summary>
        public bool CompressScreenshots { get; set; } = true;

        /// <summary>
        /// Bloquea las teclas Windows (Izq/Der) únicamente durante gameplay activo.
        /// </summary>
        public bool DisableWindowsKeyInGameplay { get; set; } = false;

        // === ACTUALIZACIONES Y COMPATIBILIDAD DE DATOS ===

        /// <summary>
        /// Canal de actualizaciones de Velopack (Stable, Alpha o Tester). Predeterminado: Alpha.
        /// </summary>
        public Core.UpdateChannel UpdateChannel { get; set; } = Core.UpdateChannel.Alpha;

        /// <summary>
        /// Versión del esquema de datos persistentes con la que se guardó esta configuración.
        /// Se usa para validar compatibilidad antes de permitir un downgrade.
        /// </summary>
        public int DataSchemaVersion { get; set; } = Core.AppBuildInfo.CurrentDataSchemaVersion;

        // === MÉTODOS ===

        /// <summary>
        /// Ruta al archivo de configuración centralizada en NullscentPaths.
        /// </summary>
        private static string ConfigFilePath => Core.NullscentPaths.Current.SettingsFilePath;

        /// <summary>
        /// Guarda la configuración actual en un archivo JSON.
        /// </summary>
        public void Save()
        {
            TrySave();
        }

        public bool TrySave()
        {
            string? temporaryPath = null;
            try
            {
                var options = new JsonSerializerOptions 
                { 
                    WriteIndented = true 
                };

                string json = JsonSerializer.Serialize(this, options);

                // Asegurar que el directorio de destino exista (especialmente para AppData)
                string? directory = Path.GetDirectoryName(ConfigFilePath);
                if (directory != null)
                {
                    Directory.CreateDirectory(directory);
                }

                temporaryPath = ConfigFilePath + ".writing";
                File.WriteAllText(temporaryPath, json);
                File.Move(temporaryPath, ConfigFilePath, true);

                Console.WriteLine($"[GameSettings] Settings saved to {ConfigFilePath}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameSettings] Failed to save settings: {ex.Message}");
                try { if (temporaryPath != null && File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
                return false;
            }
        }

        /// <summary>
        /// Carga la configuración desde un archivo JSON.
        /// Si no existe, crea uno nuevo con valores predeterminados.
        /// </summary>
        /// <returns>Instancia de GameSettings cargada o nueva</returns>
        public static GameSettings Load()
        {
            try
            {
                if (File.Exists(ConfigFilePath))
                {
                    string json = File.ReadAllText(ConfigFilePath);
                    var settings = JsonSerializer.Deserialize<GameSettings>(json);

                    if (settings != null)
                    {
                        Console.WriteLine($"[GameSettings] Settings loaded from {ConfigFilePath}");
                        return settings;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameSettings] Failed to load settings: {ex.Message}");
            }

            // Si no existe o falla, crear configuración por defecto y guardarla
            Console.WriteLine("[GameSettings] Creating default settings");
            var defaultSettings = new GameSettings();
            defaultSettings.Save();
            return defaultSettings;
        }

        /// <summary>
        /// Valida y clampea valores de configuración a rangos válidos.
        /// </summary>
        public void Validate()
        {
            MasterVolume = Math.Clamp(MasterVolume, 0f, 1f);
            MusicVolume = Math.Clamp(MusicVolume, 0f, 1f);
            HitsoundVolume = Math.Clamp(HitsoundVolume, 0f, 1f);
            ScrollSpeed = Math.Clamp(ScrollSpeed, 1, 40);
            ReceptorPosition = Math.Clamp(ReceptorPosition, 0.1f, 0.95f);
            WindowWidth = Math.Max(WindowWidth, 800);
            WindowHeight = Math.Max(WindowHeight, 600);
            UIScale = Math.Clamp(UIScale, 0.5f, 2.0f);
            BackgroundDim = Math.Clamp(BackgroundDim, 0f, 1f);
            NoteSpeedMultiplier = Math.Clamp(NoteSpeedMultiplier, 0.5f, 2.0f);
            MouseSensitivity = Math.Clamp(MouseSensitivity, 0.1f, 3.0f);
            CursorSize = float.IsFinite(CursorSize) ? Math.Clamp(CursorSize, 0.1f, 2.0f) : 1.0f;
            if (!Enum.IsDefined(LegacySkinCompatibilityMode))
                LegacySkinCompatibilityMode = Nullscent.Skin.LegacySkinCompatibilityMode.Stable;
            if (!Enum.IsDefined(HitErrorBarStyle))
                HitErrorBarStyle = HitErrorBarStyle.Lazer;
            if (!Enum.IsDefined(GameplayRuleset))
                GameplayRuleset = ManiaGameplayRuleset.Stable;
            if (!Enum.IsDefined(PresentationBackend))
                PresentationBackend = PresentationBackend.FlipModel;
            if (!Enum.IsDefined(KeyOverlayVisibility))
                KeyOverlayVisibility = KeyOverlayVisibility.ReplaysOnly;
            if (!Enum.IsDefined(KeyOverlayStyle))
                KeyOverlayStyle = KeyOverlayStyle.Flow;
            if (!Enum.IsDefined(KeyOverlayPosition))
                KeyOverlayPosition = KeyOverlayPosition.Right;
            KeyOverlayScale = float.IsFinite(KeyOverlayScale) ? Math.Clamp(KeyOverlayScale, 0.5f, 1.5f) : 1.0f;
            if (!Enum.IsDefined(MapProgressStyle))
                MapProgressStyle = MapProgressStyle.HorizontalBar;
            if (!Enum.IsDefined(MapProgressTimeMode))
                MapProgressTimeMode = MapProgressTimeMode.ElapsedAndTotal;
            MapProgressScale = float.IsFinite(MapProgressScale) ? Math.Clamp(MapProgressScale, 0.5f, 1.5f) : 1.0f;
            MapProgressOpacity = float.IsFinite(MapProgressOpacity) ? Math.Clamp(MapProgressOpacity, 0.2f, 1.0f) : 0.90f;
            ScoreMeterScale = float.IsFinite(ScoreMeterScale) ? Math.Clamp(ScoreMeterScale, 0.5f, 3f) : 1f;
        }

        /// <summary>
        /// Resetea todas las configuraciones a sus valores por defecto.
        /// </summary>
        public void ResetToDefaults()
        {
            var defaults = new GameSettings();

            // Copiar todos los valores desde defaults a esta instancia
            MasterVolume = defaults.MasterVolume;
            MusicVolume = defaults.MusicVolume;
            HitsoundVolume = defaults.HitsoundVolume;
            GlobalAudioOffset = defaults.GlobalAudioOffset;
            ScrollSpeed = defaults.ScrollSpeed;
            ReceptorPosition = defaults.ReceptorPosition;
            UseSkinReceptorPosition = defaults.UseSkinReceptorPosition;
            UseSkinScrollDirection = defaults.UseSkinScrollDirection;
            LegacySkinCompatibilityMode = defaults.LegacySkinCompatibilityMode;
            DownScroll = defaults.DownScroll;
            HealthDrainEnabled = defaults.HealthDrainEnabled;
            GameplayRuleset = defaults.GameplayRuleset;
            WindowWidth = defaults.WindowWidth;
            WindowHeight = defaults.WindowHeight;
            Fullscreen = defaults.Fullscreen;
            DisplayMode = defaults.DisplayMode;
            PresentationBackend = defaults.PresentationBackend;
            VSync = defaults.VSync;
            ScaleScrollSpeedWithBPM = defaults.ScaleScrollSpeedWithBPM;
            FPSLimit = defaults.FPSLimit;
            FrameLimiter = defaults.FrameLimiter;
            UIScale = defaults.UIScale;
            ShowFPS = defaults.ShowFPS;
            CustomKeybinds = defaults.CustomKeybinds;
            BackgroundDim = defaults.BackgroundDim;
            ShowApproachCircles = defaults.ShowApproachCircles;
            ShowHitLighting = defaults.ShowHitLighting;
            MyPcSucks = defaults.MyPcSucks;
            HighResolutionSkins = defaults.HighResolutionSkins;
            ShowHitErrorBar = defaults.ShowHitErrorBar;
            HitErrorBarStyle = defaults.HitErrorBarStyle;
            ScoreMeterScale = defaults.ScoreMeterScale;
            KeyOverlayVisibility = defaults.KeyOverlayVisibility;
            KeyOverlayStyle = defaults.KeyOverlayStyle;
            KeyOverlayPosition = defaults.KeyOverlayPosition;
            KeyOverlayShowKps = defaults.KeyOverlayShowKps;
            KeyOverlayScale = defaults.KeyOverlayScale;
            MapProgressStyle = defaults.MapProgressStyle;
            MapProgressTimeMode = defaults.MapProgressTimeMode;
            MapProgressUseRealTime = defaults.MapProgressUseRealTime;
            MapProgressScale = defaults.MapProgressScale;
            MapProgressOpacity = defaults.MapProgressOpacity;
            ShowPracticeCounters = defaults.ShowPracticeCounters;
            ShowLiveStatsHud = defaults.ShowLiveStatsHud;
            ShowLaneDividers = defaults.ShowLaneDividers;
            NoteSpeedMultiplier = defaults.NoteSpeedMultiplier;
            IgnoreBeatmapSamples = defaults.IgnoreBeatmapSamples;
            AudioPreview = defaults.AudioPreview;
            MouseSensitivity = defaults.MouseSensitivity;
            RawInput = defaults.RawInput;
            DisableMouseWheelInGameplay = defaults.DisableMouseWheelInGameplay;
            UseSkinHitsounds = defaults.UseSkinHitsounds;
            CursorSize = defaults.CursorSize;
            CompressScreenshots = defaults.CompressScreenshots;
            DisableWindowsKeyInGameplay = defaults.DisableWindowsKeyInGameplay;

            Console.WriteLine("[GameSettings] Reset to defaults");
        }
    }
}
