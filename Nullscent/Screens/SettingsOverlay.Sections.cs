#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Config;
using Nullscent.Core;
using Nullscent.UI;
using Nullscent.Skin;
using System;
using System.Collections.Generic;
using System.IO;

namespace Nullscent.Screens
{
    public partial class SettingsOverlay
    {
        private void AddLibrarySettings()
        {
            AddSection("BIBLIOTECA");
            _librarySelector = OverlaySettingItem.CreateSelector("Ruta de osu!stable",
                new[] { "Pegar ruta del portapapeles", "Elegir carpeta…", "Actualizar biblioteca", "Desconectar" },
                () => -1,
                index =>
                {
                    if (index == 0)
                    {
                        try
                        {
                            string path = System.Windows.Forms.Clipboard.GetText().Trim();
                            if (path.Length > 0) _game.SetStableLibrary(path);
                            else _game.Notify("Copia primero la ruta de osu!stable.", Nullscent.Core.NoticeKind.Warning);
                        }
                        catch (Exception ex) { _game.Notify("No se pudo leer el portapapeles.", Nullscent.Core.NoticeKind.Warning, ex); }
                    }
                    else if (index == 1)
                    {
                        using var browser = new System.Windows.Forms.FolderBrowserDialog
                        {
                            Description = "Carpeta de osu!stable (solo lectura)",
                            ShowNewFolderButton = false
                        };
                        if (browser.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                            _game.SetStableLibrary(browser.SelectedPath);
                    }
                    else if (index == 2) _game.RefreshLibrary();
                    else if (index == 3) _game.SetStableLibrary(null);
                });
            _settingItems.Add(_librarySelector);

            // --- CATEGORÍA: GAMEPLAY ---
        }

        private void AddSkinSettings()
        {
            _settingItems.Add(OverlaySettingItem.CreateHeader("SKIN & VISUALS"));
            // Selector de Skins
            _skinSelector = OverlaySettingItem.CreateSelector(
                "Current Skin",
                _skins.ConvertAll(s => s.Name).ToArray(),
                () => {
                    string currentFull = _game.SkinManager.CurrentSkinDirectory;
                    for (int i = 1; i < _skins.Count; i++)
                    {
                        if (string.Equals(_skins[i].Path, currentFull, StringComparison.OrdinalIgnoreCase))
                        {
                            return i;
                        }
                    }
                    return 0;
                },
                (index) => {
                    if (index >= 0 && index < _skins.Count)
                    {
                        _game.SelectSkin(_skins[index].Path);
                    }
                }
            );
            _settingItems.Add(_skinSelector);

            _settingItems.Add(OverlaySettingItem.CreateSelector(
                "Legacy Skin Profile",
                new[] { "osu!stable", "osu!lazer (experimental)" },
                () => _settings.LegacySkinCompatibilityMode == LegacySkinCompatibilityMode.Lazer ? 1 : 0,
                index =>
                {
                    if (index == 0)
                        _game.SetLegacySkinCompatibilityMode(LegacySkinCompatibilityMode.Stable);
                    else if (index == 1)
                        _game.SetLegacySkinCompatibilityMode(LegacySkinCompatibilityMode.Lazer);
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateSelector(
                "Skin Resolution",
                new[] { "LowResolution (SD)", "HighResolution (HD)" },
                () => _settings.HighResolutionSkins ? 1 : 0,
                index => _game.SetHighResolutionSkinAssets(index == 1)
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Hit Lighting",
                () => _settings.MyPcSucks ? "OFF (MyPcSucks)" : _settings.ShowHitLighting ? "ON" : "OFF",
                () =>
                {
                    Core.SettingsService.Instance.ShowHitLighting = !_settings.ShowHitLighting;
                    _settings.Save();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "MyPcSucks",
                () => _settings.MyPcSucks ? "ON" : "OFF",
                () => { _settings.MyPcSucks = !_settings.MyPcSucks; _settings.Save(); }
            ));



            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Note Height Scale",
                0.5f, 2.0f,
                () => _settings.SkinNoteHeightScale,
                (val) => {

                    Core.SettingsService.Instance.SkinNoteHeightScale = val;
                },
                () => $"{_settings.SkinNoteHeightScale:F2}x"
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Receptor Height Scale",
                0.5f, 2.0f,
                () => _settings.SkinReceptorHeightScale,
                (val) => {

                    Core.SettingsService.Instance.SkinReceptorHeightScale = val;
                },
                () => $"{_settings.SkinReceptorHeightScale:F2}x"
            ));

        }

        private void AddControlsSettings()
        {
            _settingItems.Add(OverlaySettingItem.CreateHeader("CONTROLS"));
            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Configure Keys",
                () => "CONFIGURE...",
                () => { _showKeybinds = true; }
            ));
        }

        private void AddGameplaySettings()
        {
            _settingItems.Add(OverlaySettingItem.CreateHeader("GAMEPLAY"));

            _settingItems.Add(OverlaySettingItem.CreateSelector(
                "Hit Error Meter",
                new[] { "Lazer", "Legacy", "Off" },
                () => !_settings.ShowHitErrorBar ? 2 : _settings.HitErrorBarStyle == HitErrorBarStyle.Legacy ? 1 : 0,
                index =>
                {
                    if (index < 2)
                        _settings.HitErrorBarStyle = index == 1 ? HitErrorBarStyle.Legacy : HitErrorBarStyle.Lazer;
                    Core.SettingsService.Instance.ShowHitErrorBar = index < 2;
                    _settings.Save();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Hit Error Meter Scale", 0.5f, 3f,
                () => _settings.ScoreMeterScale,
                value => { _settings.ScoreMeterScale = MathF.Round(value, 1); },
                () => $"{_settings.ScoreMeterScale:F1}x"
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Scroll Speed",
                1.0f, 40.0f,
                () => (float)_settings.ScrollSpeed,
                (val) => {
                    int intVal = (int)Math.Round(val);

                    Core.SettingsService.Instance.ScrollSpeed = (double)intVal;
                },
                () => _settings.ScrollSpeed.ToString()
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Down Scroll",
                () => EffectiveDownScroll ? "ON" : "OFF",
                () => {
                    var settings = Core.SettingsService.Instance;
                    bool nextDownScroll = !EffectiveDownScroll;
                    settings.UseSkinScrollDirection = false;
                    settings.DownScroll = nextDownScroll;
                    _settings.Save();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Use Skin Scroll Direction",
                () => _settings.UseSkinScrollDirection ? "ON" : "OFF",
                () => {
                    Core.SettingsService.Instance.UseSkinScrollDirection = !_settings.UseSkinScrollDirection;
                    _settings.Save();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Scale Base Scroll by Map BPM",
                () => _settings.ScaleScrollSpeedWithBPM ? "ON" : "OFF",
                () => {
                    Core.SettingsService.Instance.ScaleScrollSpeedWithBPM = !_settings.ScaleScrollSpeedWithBPM;
                    _settings.Save();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Receptor Position",
                0.1f, 0.95f,
                () => _settings.ReceptorPosition,
                (val) => {
                    Core.SettingsService.Instance.ReceptorPosition = val;
                    Core.SettingsService.Instance.UseSkinReceptorPosition = false;
                },
                () => $"{(int)(_settings.ReceptorPosition * 100)}%"
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Use Skin Hit Position",
                () => _settings.UseSkinReceptorPosition ? "ON" : "OFF",
                () => {
                    Core.SettingsService.Instance.UseSkinReceptorPosition = !_settings.UseSkinReceptorPosition;
                    _settings.Save();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Background Dim",
                0.0f, 1.0f,
                () => _settings.BackgroundDim,
                (val) => { _settings.BackgroundDim = val; },
                () => $"{(int)(_settings.BackgroundDim * 100)}%"
            ));

            _settingItems.Add(OverlaySettingItem.CreateSelector(
                "Gameplay Ruleset",
                new[] { "osu!stable (Classic)", "osu!lazer" },
                () => _settings.GameplayRuleset == ManiaGameplayRuleset.Lazer ? 1 : 0,
                index =>
                {
                    _settings.GameplayRuleset = index == 1 ? ManiaGameplayRuleset.Lazer : ManiaGameplayRuleset.Stable;
                    _settings.Save();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Health Drain",
                () => _settings.HealthDrainEnabled ? "ON" : "OFF (Practice)",
                () => { _settings.HealthDrainEnabled = !_settings.HealthDrainEnabled; _settings.Save(); }
            ));

            // --- CATEGORÍA: AUDIO ---
        }

        private void AddAudioSettings()
        {
            _settingItems.Add(OverlaySettingItem.CreateHeader("AUDIO"));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Master Volume",
                0.0f, 1.0f,
                () => _settings.MasterVolume,
                (val) => {

                    Core.SettingsService.Instance.MasterVolume = val;
                },
                () => $"{(int)(_settings.MasterVolume * 100)}%"
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Music Volume",
                0.0f, 1.0f,
                () => _settings.MusicVolume,
                (val) => {

                    Core.SettingsService.Instance.MusicVolume = val;
                },
                () => $"{(int)(_settings.MusicVolume * 100)}%"
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Hitsound Volume",
                0.0f, 1.0f,
                () => _settings.HitsoundVolume,
                (val) => {

                    Core.SettingsService.Instance.HitsoundVolume = val;
                },
                () => $"{(int)(_settings.HitsoundVolume * 100)}%"
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Global Offset",
                -250f, 250f,
                () => (float)_settings.GlobalAudioOffset,
                (val) => {

                    Core.SettingsService.Instance.GlobalOffsetMs = (int)Math.Round(val);
                },
                () => $"{_settings.GlobalAudioOffset:F0}ms"
            ));
            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Override Hitsounds",
                () => _settings.OverrideMapHitsounds ? "ON" : "OFF",
                () => {
                    _settings.OverrideMapHitsounds = !_settings.OverrideMapHitsounds;
                    _settings.Save();
                    Core.SettingsService.Instance.OverrideMapHitsounds = _settings.OverrideMapHitsounds;
                }
            ));

            // --- CATEGORÍA: SYSTEM ---
        }

        private void AddDisplaySettings()
        {
            _settingItems.Add(OverlaySettingItem.CreateHeader("DISPLAY"));

            var displayModes = new[]
            {
                WindowDisplayMode.Windowed,
                WindowDisplayMode.Borderless,
                WindowDisplayMode.ExclusiveFullscreen
            };
            _settingItems.Add(OverlaySettingItem.CreateSelector(
                "Display Mode",
                new[] { "Windowed", "Borderless", "Fullscreen (Exclusive)" },
                () => Array.IndexOf(displayModes, _settings.EffectiveDisplayMode) is int idx and >= 0 ? idx : 0,
                (index) => {
                    if (index >= 0 && index < displayModes.Length)
                    {
                        _game.ApplyDisplayMode(_settings.WindowWidth, _settings.WindowHeight, displayModes[index]);
                    }
                }
            ));

            // Resoluciones 16:9 y 4:3 estándar
            var predefined = new (int Width, int Height, string Label)[]
            {
                (1920, 1080, "1920x1080 (16:9)"),
                (1600, 900, "1600x900 (16:9)"),
                (1366, 768, "1366x768 (16:9)"),
                (1360, 768, "1360x768 (16:9)"),
                (1280, 720, "1280x720 (16:9)"),
                (1440, 1080, "1440x1080 (4:3)"),
                (1280, 960, "1280x960 (4:3)"),
                (1024, 768, "1024x768 (4:3)"),
                (800, 600, "800x600 (4:3)")
            };
            string[] resNames = new string[predefined.Length + 1];
            resNames[^1] = "Custom";
            for (int i = 0; i < predefined.Length; i++)
            {
                resNames[i] = predefined[i].Label;
            }

            _settingItems.Add(OverlaySettingItem.CreateSelector(
                "Resolution",
                resNames,
                () => {
                    for (int i = 0; i < predefined.Length; i++)
                    {
                        if (predefined[i].Width == _settings.WindowWidth && predefined[i].Height == _settings.WindowHeight)
                        {
                            return i;
                        }
                    }
                    return predefined.Length;
                },
                (index) => {
                    if (index >= 0 && index < predefined.Length)
                    {
                        var res = predefined[index];
                        _game.ApplyDisplayMode(res.Width, res.Height, _settings.EffectiveDisplayMode);
                    }
                }
            ));

            AddToggle("Show FPS", () => _settings.ShowFPS, value => { _settings.ShowFPS = value; _settings.Save(); });

            var limiter = OverlaySettingItem.CreateSelector(
                "Frame limiter",
                new[] { "VSync", "VSync (VRR)", "2× refresh rate", "4× refresh rate", "8× refresh rate",
                    "Basically unlimited (1000)", "Uncapped" },
                () => (int)_settings.EffectiveFrameLimiter,
                index => _game.SetFrameLimiter((FrameLimiterMode)index));
            _settingItems.Add(limiter);

        }

    }
}
