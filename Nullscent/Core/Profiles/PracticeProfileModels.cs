#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Nullscent.Config;
using Nullscent.Skin;

namespace Nullscent.Core.Profiles
{
    /// <summary>
    /// Perfil versionado de práctica personal (Fase 4).
    /// Separado estrictamente de la configuración global y de hardware:
    /// JAMÁS incluye resolución, DisplayMode, PresentationBackend, audio, rutas de biblioteca ni canal de actualizaciones.
    /// </summary>
    public sealed class PracticeProfile
    {
        public const int CurrentSchemaVersion = 1;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public string Name { get; set; } = "Predeterminado";
        public int? BoundKeyCount { get; set; }
        public string? LinkedHudPresetName { get; set; }

        // Ajustes personales de práctica y gameplay
        public int ScrollSpeed { get; set; } = 20;
        public bool ScaleScrollSpeedWithBPM { get; set; } = false;
        public float ReceptorPosition { get; set; } = 0.88f;
        public bool UseSkinReceptorPosition { get; set; } = true;
        public bool DownScroll { get; set; } = true;
        public bool UseSkinScrollDirection { get; set; } = true;
        public double PersonalOffsetMs { get; set; } = 0.0;
        public ManiaGameplayRuleset GameplayRuleset { get; set; } = ManiaGameplayRuleset.Stable;
        public float BackgroundDim { get; set; } = 0.70f;
        public bool ShowHitLighting { get; set; } = true;
        public HitErrorBarStyle HitErrorBarStyle { get; set; } = HitErrorBarStyle.Lazer;
        public float ScoreMeterScale { get; set; } = 1.0f;

        // Preferencias de skin y cursor del perfil
        public string? SelectedSkinDirectory { get; set; }
        public bool HighResolutionSkins { get; set; } = true;
        public LegacySkinCompatibilityMode LegacySkinCompatibilityMode { get; set; } = LegacySkinCompatibilityMode.Stable;
        public float SkinNoteHeightScale { get; set; } = 1.0f;
        public float SkinReceptorHeightScale { get; set; } = 1.0f;
        public float CursorSize { get; set; } = 1.0f;

        // Keybinds personales (opcional)
        public string? CustomKeybinds { get; set; }

        public void Validate()
        {
            if (SchemaVersion < CurrentSchemaVersion)
                SchemaVersion = CurrentSchemaVersion;
            Name = string.IsNullOrWhiteSpace(Name) ? "Perfil" : Name.Trim();
            if (BoundKeyCount.HasValue && (BoundKeyCount.Value < 1 || BoundKeyCount.Value > 18))
                BoundKeyCount = null;
            ScrollSpeed = Math.Clamp(ScrollSpeed, 1, 40);
            ReceptorPosition = float.IsFinite(ReceptorPosition) ? Math.Clamp(ReceptorPosition, 0.1f, 0.95f) : 0.88f;
            PersonalOffsetMs = double.IsFinite(PersonalOffsetMs) ? Math.Clamp(PersonalOffsetMs, -500.0, 500.0) : 0.0;
            BackgroundDim = float.IsFinite(BackgroundDim) ? Math.Clamp(BackgroundDim, 0f, 1f) : 0.70f;
            ScoreMeterScale = float.IsFinite(ScoreMeterScale) ? Math.Clamp(ScoreMeterScale, 0.5f, 3.0f) : 1.0f;
            SkinNoteHeightScale = float.IsFinite(SkinNoteHeightScale) ? Math.Clamp(SkinNoteHeightScale, 0.5f, 2.0f) : 1.0f;
            SkinReceptorHeightScale = float.IsFinite(SkinReceptorHeightScale) ? Math.Clamp(SkinReceptorHeightScale, 0.5f, 2.0f) : 1.0f;
            CursorSize = float.IsFinite(CursorSize) ? Math.Clamp(CursorSize, 0.1f, 2.0f) : 1.0f;
            if (!Enum.IsDefined(GameplayRuleset)) GameplayRuleset = ManiaGameplayRuleset.Stable;
            if (!Enum.IsDefined(HitErrorBarStyle)) HitErrorBarStyle = HitErrorBarStyle.Lazer;
            if (!Enum.IsDefined(LegacySkinCompatibilityMode)) LegacySkinCompatibilityMode = LegacySkinCompatibilityMode.Stable;
        }

        public PracticeProfile Clone(string? newName = null) => new()
        {
            SchemaVersion = SchemaVersion,
            Name = newName ?? Name,
            BoundKeyCount = BoundKeyCount,
            LinkedHudPresetName = LinkedHudPresetName,
            ScrollSpeed = ScrollSpeed,
            ScaleScrollSpeedWithBPM = ScaleScrollSpeedWithBPM,
            ReceptorPosition = ReceptorPosition,
            UseSkinReceptorPosition = UseSkinReceptorPosition,
            DownScroll = DownScroll,
            UseSkinScrollDirection = UseSkinScrollDirection,
            PersonalOffsetMs = PersonalOffsetMs,
            GameplayRuleset = GameplayRuleset,
            BackgroundDim = BackgroundDim,
            ShowHitLighting = ShowHitLighting,
            HitErrorBarStyle = HitErrorBarStyle,
            ScoreMeterScale = ScoreMeterScale,
            SelectedSkinDirectory = SelectedSkinDirectory,
            HighResolutionSkins = HighResolutionSkins,
            LegacySkinCompatibilityMode = LegacySkinCompatibilityMode,
            SkinNoteHeightScale = SkinNoteHeightScale,
            SkinReceptorHeightScale = SkinReceptorHeightScale,
            CursorSize = CursorSize,
            CustomKeybinds = CustomKeybinds
        };

        public static PracticeProfile CaptureFrom(GameSettings settings, string name, double hardwareCalibrationOffsetMs = 0.0)
        {
            var p = new PracticeProfile
            {
                Name = name,
                ScrollSpeed = settings.ScrollSpeed,
                ScaleScrollSpeedWithBPM = settings.ScaleScrollSpeedWithBPM,
                ReceptorPosition = settings.ReceptorPosition,
                UseSkinReceptorPosition = settings.UseSkinReceptorPosition,
                DownScroll = settings.DownScroll,
                UseSkinScrollDirection = settings.UseSkinScrollDirection,
                PersonalOffsetMs = settings.GlobalAudioOffset - hardwareCalibrationOffsetMs,
                GameplayRuleset = settings.GameplayRuleset,
                BackgroundDim = settings.BackgroundDim,
                ShowHitLighting = settings.ShowHitLighting,
                HitErrorBarStyle = settings.HitErrorBarStyle,
                ScoreMeterScale = settings.ScoreMeterScale,
                SelectedSkinDirectory = settings.SelectedSkinDirectory,
                HighResolutionSkins = settings.HighResolutionSkins,
                LegacySkinCompatibilityMode = settings.LegacySkinCompatibilityMode,
                SkinNoteHeightScale = settings.SkinNoteHeightScale,
                SkinReceptorHeightScale = settings.SkinReceptorHeightScale,
                CursorSize = settings.CursorSize,
                CustomKeybinds = settings.CustomKeybinds
            };
            p.Validate();
            return p;
        }
    }

    /// <summary>
    /// Precedencia explícita: Hardware/Global (no sobrescrito por perfiles) > Perfil vinculado a Keycount > Perfil activo > Defaults.
    /// </summary>
    public static class ProfilePrecedenceResolver
    {
        public static PracticeProfile? ResolveEffectiveProfile(
            int keyCount,
            PracticeProfile? activeProfile,
            IReadOnlyList<PracticeProfile> allProfiles)
        {
            for (int i = 0; i < allProfiles.Count; i++)
            {
                if (allProfiles[i].BoundKeyCount == keyCount)
                    return allProfiles[i];
            }
            return activeProfile;
        }

        public static double ComputeEffectiveOffsetMs(double hardwareCalibrationOffsetMs, PracticeProfile? profile) =>
            hardwareCalibrationOffsetMs + (profile?.PersonalOffsetMs ?? 0.0);
    }

    /// <summary>
    /// Gestor atómico y seguro de perfiles de práctica (CRUD, import/export, protección path traversal,
    /// nombres duplicados, recuperación ante corrupción y aplicación transaccional).
    /// </summary>
    public sealed class PracticeProfileManager
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        private readonly string _directory;
        private readonly List<PracticeProfile> _profiles = new();

        public string DirectoryPath => _directory;
        public IReadOnlyList<PracticeProfile> Profiles => _profiles;
        public string? ActiveProfileName { get; private set; }
        public int CorruptedFilesSkipped { get; private set; }

        public PracticeProfileManager(string directory)
        {
            _directory = Path.GetFullPath(directory);
        }

        public static string SanitizeFileName(string rawName)
        {
            string cleaned = (rawName ?? string.Empty).Trim();
            cleaned = cleaned.Replace("..", "_", StringComparison.Ordinal);
            var invalid = Path.GetInvalidFileNameChars();
            var chars = cleaned.Select(c => invalid.Contains(c) || c == '/' || c == '\\' ? '_' : c).ToArray();
            string result = new string(chars).Trim().Trim('.');
            if (string.IsNullOrWhiteSpace(result) || ReservedWindowsNames.Contains(result))
                result = "perfil";
            return result.Length > 64 ? result[..64] : result;
        }

        private string ResolveSafePath(string profileName)
        {
            string safeFile = SanitizeFileName(profileName) + ".json";
            string full = Path.GetFullPath(Path.Combine(_directory, safeFile));
            string rootWithSep = _directory.EndsWith(Path.DirectorySeparatorChar) ? _directory : _directory + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Ruta de perfil fuera del directorio permitido.");
            return full;
        }

        public string MakeUniqueName(string desiredName)
        {
            string baseName = string.IsNullOrWhiteSpace(desiredName) ? "Perfil" : desiredName.Trim();
            if (!_profiles.Any(p => p.Name.Equals(baseName, StringComparison.OrdinalIgnoreCase)))
                return baseName;
            for (int n = 2; n < 1000; n++)
            {
                string candidate = $"{baseName} ({n})";
                if (!_profiles.Any(p => p.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase)))
                    return candidate;
            }
            return $"{baseName}_{Guid.NewGuid():N}"[..32];
        }

        public void Reload()
        {
            _profiles.Clear();
            CorruptedFilesSkipped = 0;
            if (!Directory.Exists(_directory))
                return;

            foreach (string file in Directory.GetFiles(_directory, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    string json = File.ReadAllText(file);
                    var profile = JsonSerializer.Deserialize<PracticeProfile>(json);
                    if (profile == null || string.IsNullOrWhiteSpace(profile.Name))
                    {
                        CorruptedFilesSkipped++;
                        continue;
                    }
                    profile.Validate();
                    if (!_profiles.Any(p => p.Name.Equals(profile.Name, StringComparison.OrdinalIgnoreCase)))
                        _profiles.Add(profile);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    CorruptedFilesSkipped++;
                    Console.WriteLine($"[PracticeProfileManager] Skipped invalid profile '{Path.GetFileName(file)}': {ex.Message}");
                }
            }
        }

        public PracticeProfile SaveProfile(PracticeProfile profile, bool allowOverwrite = true)
        {
            profile.Validate();
            if (!allowOverwrite)
                profile.Name = MakeUniqueName(profile.Name);

            WriteAtomic(ResolveSafePath(profile.Name), profile);
            int idx = _profiles.FindIndex(p => p.Name.Equals(profile.Name, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _profiles[idx] = profile;
            else _profiles.Add(profile);
            return profile;
        }

        public PracticeProfile? Duplicate(string sourceName, string? newName = null)
        {
            var src = FindByName(sourceName);
            if (src == null) return null;
            var copy = src.Clone(MakeUniqueName(newName ?? src.Name));
            copy.BoundKeyCount = null;
            return SaveProfile(copy, allowOverwrite: false);
        }

        public bool Rename(string oldName, string newName)
        {
            var existing = FindByName(oldName);
            if (existing == null || string.IsNullOrWhiteSpace(newName))
                return false;

            string unique = MakeUniqueName(newName.Trim());
            string oldPath = ResolveSafePath(existing.Name);
            existing.Name = unique;
            WriteAtomic(ResolveSafePath(existing.Name), existing);
            if (!string.Equals(oldPath, ResolveSafePath(existing.Name), StringComparison.OrdinalIgnoreCase) && File.Exists(oldPath))
                File.Delete(oldPath);
            if (string.Equals(ActiveProfileName, oldName, StringComparison.OrdinalIgnoreCase))
                ActiveProfileName = existing.Name;
            return true;
        }

        public bool Delete(string name)
        {
            var existing = FindByName(name);
            if (existing == null) return false;
            string path = ResolveSafePath(existing.Name);
            if (File.Exists(path)) File.Delete(path);
            _profiles.Remove(existing);
            if (string.Equals(ActiveProfileName, existing.Name, StringComparison.OrdinalIgnoreCase))
                ActiveProfileName = null;
            return true;
        }

        public PracticeProfile? FindByName(string? name) =>
            string.IsNullOrWhiteSpace(name) ? null : _profiles.FirstOrDefault(p => p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Aplicación transaccional sobre GameSettings: respalda el estado personal previo,
        /// aplica únicamente campos de práctica (jamás modifica resolución, DXGI, audio, rutas ni canal)
        /// y revierte si la persistencia falla.
        /// </summary>
        public bool TryApplyToSettings(
            PracticeProfile profile,
            GameSettings settings,
            Func<bool> saveSettings,
            Action<string?>? applySkin = null,
            double hardwareCalibrationOffsetMs = 0.0)
        {
            profile.Validate();
            var backup = PracticeProfile.CaptureFrom(settings, "__rollback__", hardwareCalibrationOffsetMs);
            try
            {
                ApplyFieldsOnly(profile, settings, hardwareCalibrationOffsetMs);
                if (!saveSettings())
                {
                    ApplyFieldsOnly(backup, settings, hardwareCalibrationOffsetMs);
                    return false;
                }
                if (applySkin != null && !string.IsNullOrWhiteSpace(profile.SelectedSkinDirectory) &&
                    (profile.SelectedSkinDirectory.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase) || Directory.Exists(profile.SelectedSkinDirectory)))
                {
                    applySkin(profile.SelectedSkinDirectory);
                }
                ActiveProfileName = profile.Name;
                return true;
            }
            catch
            {
                ApplyFieldsOnly(backup, settings, hardwareCalibrationOffsetMs);
                return false;
            }
        }

        private static void ApplyFieldsOnly(PracticeProfile profile, GameSettings settings, double hardwareCalibrationOffsetMs)
        {
            settings.ScrollSpeed = profile.ScrollSpeed;
            settings.ScaleScrollSpeedWithBPM = profile.ScaleScrollSpeedWithBPM;
            settings.ReceptorPosition = profile.ReceptorPosition;
            settings.UseSkinReceptorPosition = profile.UseSkinReceptorPosition;
            settings.DownScroll = profile.DownScroll;
            settings.UseSkinScrollDirection = profile.UseSkinScrollDirection;
            settings.GlobalAudioOffset = hardwareCalibrationOffsetMs + profile.PersonalOffsetMs;
            settings.GameplayRuleset = profile.GameplayRuleset;
            settings.BackgroundDim = profile.BackgroundDim;
            settings.ShowHitLighting = profile.ShowHitLighting;
            settings.HitErrorBarStyle = profile.HitErrorBarStyle;
            settings.ScoreMeterScale = profile.ScoreMeterScale;
            settings.SelectedSkinDirectory = profile.SelectedSkinDirectory;
            settings.HighResolutionSkins = profile.HighResolutionSkins;
            settings.LegacySkinCompatibilityMode = profile.LegacySkinCompatibilityMode;
            settings.SkinNoteHeightScale = profile.SkinNoteHeightScale;
            settings.SkinReceptorHeightScale = profile.SkinReceptorHeightScale;
            settings.CursorSize = profile.CursorSize;
            settings.CustomKeybinds = profile.CustomKeybinds;
        }

        public void ExportProfile(PracticeProfile profile, string targetFilePath)
        {
            profile.Validate();
            // Al exportar, limpiar SelectedSkinDirectory si es ruta local absoluta para evitar filtrar rutas privadas
            var clean = profile.Clone();
            if (!string.IsNullOrWhiteSpace(clean.SelectedSkinDirectory) &&
                !clean.SelectedSkinDirectory.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase) &&
                Path.IsPathRooted(clean.SelectedSkinDirectory))
            {
                clean.SelectedSkinDirectory = null;
            }
            WriteAtomic(targetFilePath, clean);
        }

        public PracticeProfile ImportProfile(string sourceFilePath)
        {
            if (!File.Exists(sourceFilePath))
                throw new FileNotFoundException("El archivo de perfil no existe.", sourceFilePath);

            string json = File.ReadAllText(sourceFilePath);
            var imported = JsonSerializer.Deserialize<PracticeProfile>(json)
                ?? throw new InvalidDataException("El archivo JSON de perfil está vacío o es inválido.");
            imported.Validate();
            return SaveProfile(imported, allowOverwrite: false);
        }

        private static void WriteAtomic(string path, PracticeProfile profile)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string temp = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(profile, JsonOptions));
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
