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

            AddSelector(
                "Canal de actualizaciones",
                new[] { "Estable", "Alpha", "Tester" },
                () => (int)_settings.UpdateChannel,
                index =>
                {
                    if (index < 0 || index > 2) return;
                    _settings.UpdateChannel = (UpdateChannel)index;
                    ClientNotifications.ActiveDiagnosticChannel = _settings.UpdateChannel;
                    _settings.Save();
                    Console.WriteLine($"[Settings] Update channel set to {AppBuildInfo.ChannelId(_settings.UpdateChannel)}");
                });

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                $"Actualizaciones (v{AppBuildInfo.Version})",
                () => _game.UpdateService?.State == UpdateServiceState.ReadyToRestart,
                () =>
                {
                    var updater = _game.UpdateService;
                    if (updater == null) return;
                    if (updater.State == UpdateServiceState.ReadyToRestart)
                        updater.RequestRestartToApply();
                    else
                        _ = updater.CheckForUpdatesManualAsync();
                },
                () => _game.UpdateService?.StatusSummary ?? "Inactivo"));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Carpeta de logs",
                () => false,
                () =>
                {
                    try
                    {
                        string logsDir = NullscentPaths.Current.LogsDirectory;
                        Directory.CreateDirectory(logsDir);
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(logsDir) { UseShellExecute = true });
                    }
                    catch (Exception ex)
                    {
                        _game.Notify("No se pudo abrir la carpeta de logs.", NoticeKind.Warning, ex);
                    }
                },
                () => "Abrir…"));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Sincronizar puntuaciones externas (osu!)",
                () => _settings.EnableExternalScoreSync,
                () =>
                {
                    _settings.EnableExternalScoreSync = !_settings.EnableExternalScoreSync;
                    _settings.Save();
                    _game.RefreshExternalScoreSyncConfig();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Recomendaciones de práctica",
                () => _settings.EnablePracticeRecommendations,
                () =>
                {
                    _settings.EnablePracticeRecommendations = !_settings.EnablePracticeRecommendations;
                    _settings.Save();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Asistente de conexión con osu!",
                () => _game.IsUnifiedScoreHistoryOpen,
                () => _game.OpenUnifiedScoreHistory(null, 1.0, null, initialTab: UnifiedScoreHistoryOverlay.OverlayTab.ConnectOsu),
                () => "Abrir…"
            ));

            // --- CATEGORÍA: GAMEPLAY ---
        }

        private void AddAppearanceSettings()
        {
            AddSection("APARIENCIA", "TEMA");

            UiTheme[] basePresets = { UiTheme.Default, ThemeManager.LightPreset, ThemeManager.SlatePreset };
            AddSelector(
                "Tema base",
                new[] { "Nullscent (oscuro)", "Claro", "Pizarra", "Personalizado" },
                () =>
                {
                    var current = UiTheme.Current.Colors;
                    for (int i = 0; i < basePresets.Length; i++)
                    {
                        var c = basePresets[i].Colors;
                        if (current.Canvas == c.Canvas && current.Panel == c.Panel)
                            return i;
                    }
                    return 3;
                },
                index =>
                {
                    if (index < 0 || index >= basePresets.Length) return;
                    var preset = basePresets[index];
                    var current = UiTheme.Current;
                    _game.ThemeManager.Preview(current with { Name = preset.Name, Colors = preset.Colors });
                });

            string[] accentNames = Array.ConvertAll(ThemeManager.AccentChoices, c => c.Name);
            AddSelector(
                "Color de acento",
                accentNames,
                () =>
                {
                    var brand = UiTheme.Current.Colors.BrandAccent;
                    for (int i = 0; i < ThemeManager.AccentChoices.Length; i++)
                        if (ThemeManager.AccentChoices[i].Color == brand) return i;
                    return 0;
                },
                index =>
                {
                    if (index < 0 || index >= ThemeManager.AccentChoices.Length) return;
                    var current = UiTheme.Current;
                    var accent = ThemeManager.AccentChoices[index].Color;
                    var palette = new UiPalette(accent, current.Colors.Canvas, current.Colors.Panel);
                    _game.ThemeManager.Preview(current with { Colors = palette });
                });

            AddSelector(
                "Densidad",
                new[] { "Compacta", "Normal", "Cómoda" },
                () => (int)UiTheme.Current.Density,
                index =>
                {
                    if (index < 0 || index > 2) return;
                    _game.ThemeManager.Preview(UiTheme.Current with { Density = (UiDensity)index });
                });

            AddSlider(
                "Escala de texto",
                0.90f, 1.10f,
                () => UiTheme.Current.TypographyScale,
                val =>
                {
                    float snapped = Math.Clamp(MathF.Round(val * 20f) / 20f, 0.90f, 1.10f);
                    if (MathF.Abs(snapped - UiTheme.Current.TypographyScale) >= 0.001f)
                        _game.ThemeManager.Preview(UiTheme.Current with { TypographyScale = snapped });
                },
                val => $"{MathF.Round(val * 100f):F0}%",
                persistsInSettings: false);

            AddToggle(
                "Reducir movimiento",
                () => UiTheme.Current.ReducedMotion,
                val => _game.ThemeManager.Preview(UiTheme.Current with { ReducedMotion = val }));

            _themeActionsSelector = OverlaySettingItem.CreateSelector(
                "Acciones de tema",
                new[]
                {
                    "Aplicar y guardar",
                    "Cancelar cambios",
                    "Restablecer por defecto",
                    "Importar tema (.json)…",
                    "Exportar tema (.json)…"
                },
                () => -1,
                index =>
                {
                    try
                    {
                        if (index == 0)
                        {
                            _game.ThemeManager.Apply(UiTheme.Current);
                            _game.Notify($"Tema «{UiTheme.Current.Name}» guardado.");
                        }
                        else if (index == 1)
                        {
                            if (_game.ThemeManager.CancelPreview())
                                _game.Notify("Cambios de tema revertidos.");
                            else
                                _game.Notify("No hay cambios pendientes en el tema.");
                        }
                        else if (index == 2)
                        {
                            _game.ThemeManager.Reset();
                            _game.Notify("Tema restablecido a Nullscent.");
                        }
                        else if (index == 3)
                        {
                            using var dialog = new System.Windows.Forms.OpenFileDialog
                            {
                                Title = "Importar tema de Nullscent",
                                Filter = "Tema de Nullscent (*.json)|*.json",
                                CheckFileExists = true
                            };
                            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                            {
                                var imported = _game.ThemeManager.ImportAndPreview(dialog.FileName);
                                _game.Notify($"Vista previa de «{imported.Name}». Elige «Aplicar y guardar» para conservarlo.");
                            }
                        }
                        else if (index == 4)
                        {
                            using var dialog = new System.Windows.Forms.SaveFileDialog
                            {
                                Title = "Exportar tema de Nullscent",
                                Filter = "Tema de Nullscent (*.json)|*.json",
                                DefaultExt = "json",
                                FileName = "nullscent-theme.json",
                                OverwritePrompt = true
                            };
                            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                            {
                                _game.ThemeManager.ExportCurrent(dialog.FileName, _game.StableLibraryPath);
                                _game.Notify($"Tema exportado: {Path.GetFileName(dialog.FileName)}");
                            }
                        }
                    }
                    catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
                    {
                        _game.Notify(ex.Message, NoticeKind.Warning, ex);
                    }
                });
            _settingItems.Add(_themeActionsSelector);
        }

        private void AddSkinSettings()
        {
            AddSection("SKIN Y EFECTOS", "SKIN");
            // Selector de Skins
            _skinSelector = OverlaySettingItem.CreateSelector(
                "Skin actual",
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
                "Perfil de skin legacy",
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
                "Resolución de la skin",
                new[] { "Baja (SD)", "Alta (HD)" },
                () => _settings.HighResolutionSkins ? 1 : 0,
                index => _game.SetHighResolutionSkinAssets(index == 1)
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Destellos al acertar",
                () => !_settings.MyPcSucks && _settings.ShowHitLighting,
                () =>
                {
                    Core.SettingsService.Instance.ShowHitLighting = !_settings.ShowHitLighting;
                    _settings.Save();
                }, () => _settings.MyPcSucks ? "No (MyPcSucks)" : "No"
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "MyPcSucks",
                () => _settings.MyPcSucks,
                () => { _settings.MyPcSucks = !_settings.MyPcSucks; _settings.Save(); }
            ));



            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Tamaño del cursor",
                0.1f, 2.0f,
                () => _settings.CursorSize,
                val =>
                {
                    float snapped = Math.Clamp(MathF.Round(val * 20f) / 20f, 0.1f, 2.0f);
                    _settings.CursorSize = snapped;
                },
                () => $"{_settings.CursorSize:F2}x"
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Altura de las notas",
                0.5f, 2.0f,
                () => _settings.SkinNoteHeightScale,
                (val) => {

                    Core.SettingsService.Instance.SkinNoteHeightScale = val;
                },
                () => $"{_settings.SkinNoteHeightScale:F2}x"
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Altura de los receptores",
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
            _settingItems.Add(OverlaySettingItem.CreateHeader("CONTROLES"));
            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Asignación de teclas",
                () => false,
                () => { _showKeybinds = true; }, () => "Configurar…"
            ));
            AddToggle(
                "Bloquear tecla Windows en partida",
                () => _settings.DisableWindowsKeyInGameplay,
                value =>
                {
                    _settings.DisableWindowsKeyInGameplay = value;
                    _settings.Save();
                });
        }

        private void AddIntegrationsSettings()
        {
            AddSection("INTEGRACIONES", "RPC");

            AddSelector(
                "Discord Rich Presence",
                new[] { "Desactivado", "Básico", "Detallado" },
                () => (int)_settings.DiscordRpcMode,
                index =>
                {
                    if (index < 0 || index > 2) return;
                    _settings.DiscordRpcMode = (Core.Discord.DiscordPrivacyMode)index;
                    _settings.Save();
                    _game.ConfigureDiscordRichPresence();
                });

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Estado de Discord",
                () => _game.RichPresence.IsConnected,
                () => _game.ConfigureDiscordRichPresence(),
                () => _game.RichPresence.StatusSummary
            ));
        }

        private void AddHudSettings()
        {
            AddSection("HUD");

            _settingItems.Add(OverlaySettingItem.CreateSelector(
                "Barra de precisión",
                new[] { "Lazer", "Legacy", "Desactivada" },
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
                "Tamaño de la barra", 0.5f, 3f,
                () => _settings.ScoreMeterScale,
                value => { _settings.ScoreMeterScale = MathF.Round(value, 1); },
                () => $"{_settings.ScoreMeterScale:F1}x"
            ));

            AddSelector(
                "Overlay de teclas",
                new[] { "Desactivado", "Solo replays", "Siempre" },
                () => (int)_settings.KeyOverlayVisibility,
                index =>
                {
                    if (index < 0 || index > 2) return;
                    _settings.KeyOverlayVisibility = (KeyOverlayVisibility)index;
                    _settings.Save();
                });

            AddSelector(
                "Estilo del overlay",
                new[] { "Flujo", "Compacto" },
                () => (int)_settings.KeyOverlayStyle,
                index =>
                {
                    if (index < 0 || index > 1) return;
                    _settings.KeyOverlayStyle = (KeyOverlayStyle)index;
                    _settings.Save();
                });

            AddSelector(
                "Posición del overlay",
                new[] { "Derecha", "Izquierda" },
                () => (int)_settings.KeyOverlayPosition,
                index =>
                {
                    if (index < 0 || index > 1) return;
                    _settings.KeyOverlayPosition = (KeyOverlayPosition)index;
                    _settings.Save();
                });

            AddToggle(
                "Mostrar KPS en overlay",
                () => _settings.KeyOverlayShowKps,
                val =>
                {
                    _settings.KeyOverlayShowKps = val;
                    _settings.Save();
                });

            AddSlider(
                "Escala del overlay",
                0.5f, 1.5f,
                () => _settings.KeyOverlayScale,
                val => _settings.KeyOverlayScale = Math.Clamp(MathF.Round(val * 20f) / 20f, 0.5f, 1.5f),
                val => $"{val:F2}x");

            AddSelector(
                "Indicador de progreso",
                new[] { "Desactivado", "Barra horizontal", "Circular", "Barra vertical", "Solo texto", "Barra y texto" },
                () => (int)_settings.MapProgressStyle,
                index =>
                {
                    if (index < 0 || index > 5) return;
                    _settings.MapProgressStyle = (MapProgressStyle)index;
                    _settings.Save();
                });

            AddSelector(
                "Formato de tiempo",
                new[] { "Transcurrido / Total", "Restante", "Porcentaje", "Completo" },
                () => (int)_settings.MapProgressTimeMode,
                index =>
                {
                    if (index < 0 || index > 3) return;
                    _settings.MapProgressTimeMode = (MapProgressTimeMode)index;
                    _settings.Save();
                });

            AddToggle(
                "Tiempo real (ajustado al rate)",
                () => _settings.MapProgressUseRealTime,
                val =>
                {
                    _settings.MapProgressUseRealTime = val;
                    _settings.Save();
                });

            AddToggle(
                "Contadores de práctica en HUD",
                () => _settings.ShowPracticeCounters,
                val =>
                {
                    _settings.ShowPracticeCounters = val;
                    _settings.Save();
                });

            AddToggle(
                "Estadísticas en vivo en HUD",
                () => _settings.ShowLiveStatsHud,
                val =>
                {
                    _settings.ShowLiveStatsHud = val;
                    _settings.Save();
                });

            string[] hudPresetNames = new[]
            {
                Rulesets.Mania.UI.HudPresetManager.PresetMinimalista,
                Rulesets.Mania.UI.HudPresetManager.PresetCompetitivo,
                Rulesets.Mania.UI.HudPresetManager.PresetAnalisis,
                Rulesets.Mania.UI.HudPresetManager.PresetPractica,
                Rulesets.Mania.UI.HudPresetManager.PresetReplay,
                Rulesets.Mania.UI.HudPresetManager.PresetPersonalizado
            };
            AddSelector(
                "Preset de HUD",
                hudPresetNames,
                () =>
                {
                    string active = _game.HudPresetManager?.ActiveLayout.Name ?? Rulesets.Mania.UI.HudPresetManager.PresetPersonalizado;
                    int idx = Array.FindIndex(hudPresetNames, n => string.Equals(n, active, StringComparison.OrdinalIgnoreCase));
                    return idx >= 0 ? idx : hudPresetNames.Length - 1;
                },
                index =>
                {
                    if (index >= 0 && index < hudPresetNames.Length)
                        _game.ApplyHudPreset(hudPresetNames[index]);
                });

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Editor visual de HUD",
                () => _game.IsHudEditorOpen,
                () => _game.OpenHudEditor(),
                () => "Abrir editor…"));

            _settingItems.Add(OverlaySettingItem.CreateSelector(
                "Presets HUD (importar/exportar)",
                new[] { "Importar preset HUD (.json)…", "Exportar preset HUD (.json)…" },
                () => -1,
                index =>
                {
                    try
                    {
                        if (index == 0)
                        {
                            using var dlg = new System.Windows.Forms.OpenFileDialog
                            {
                                Title = "Importar preset de HUD",
                                Filter = "Preset de HUD (*.json)|*.json",
                                CheckFileExists = true
                            };
                            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                            {
                                var imported = _game.HudPresetManager.ImportPreset(dlg.FileName);
                                _game.HudPresetManager.SaveActiveLayout(imported);
                                _game.SyncSettingsFromHudLayout(imported);
                                _game.Notify($"Preset HUD importado: {imported.Name}");
                            }
                        }
                        else if (index == 1)
                        {
                            using var dlg = new System.Windows.Forms.SaveFileDialog
                            {
                                Title = "Exportar preset de HUD",
                                Filter = "Preset de HUD (*.json)|*.json",
                                DefaultExt = "json",
                                FileName = "nullscent-hud-preset.json",
                                OverwritePrompt = true
                            };
                            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                            {
                                _game.HudPresetManager.ExportPreset(_game.HudPresetManager.ActiveLayout, dlg.FileName);
                                _game.Notify($"Preset HUD exportado: {Path.GetFileName(dlg.FileName)}");
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                    {
                        _game.Notify(ex.Message, NoticeKind.Warning, ex);
                    }
                }));

        }

        private void AddPracticeSettings()
        {
            AddSection("PRÁCTICA", "PRAC");

            // Metrónomo
            AddToggle(
                "Metrónomo (Shift+M)",
                () => _settings.Metronome.Enabled,
                val => { _settings.Metronome.Enabled = val; _settings.Save(); });

            AddSelector(
                "Sonido metrónomo",
                new[] { "Click", "Woodblock", "Beep" },
                () => (int)_settings.Metronome.SoundStyle,
                index => { if (index is >= 0 and <= 2) { _settings.Metronome.SoundStyle = (Core.Practice.MetronomeSoundStyle)index; _settings.Save(); } });

            AddSelector(
                "Subdivisión",
                new[] { "1/1 (Negras)", "1/2 (Corcheas)", "1/4 (Semicorcheas)" },
                () => _settings.Metronome.Subdivision switch { 2 => 1, 4 => 2, _ => 0 },
                index => { _settings.Metronome.Subdivision = index switch { 1 => 2, 2 => 4, _ => 1 }; _settings.Save(); });

            AddSlider(
                "Volumen metrónomo",
                0f, 1f,
                () => _settings.Metronome.Volume,
                val => _settings.Metronome.Volume = Math.Clamp(val, 0f, 1f),
                val => $"{(int)MathF.Round(val * 100f)}%");

            // Cuenta regresiva
            AddSelector(
                "Cuenta regresiva",
                new[] { "Desactivada", "1 s", "2 s", "3 s", "4 s", "5 s" },
                () => Math.Clamp(_settings.Countdown.DurationSeconds, 0, 5),
                index => { _settings.Countdown.DurationSeconds = Math.Clamp(index, 0, 5); _settings.Save(); });

            AddToggle(
                "Sonido cuenta reg.",
                () => _settings.Countdown.PlaySound,
                val => { _settings.Countdown.PlaySound = val; _settings.Save(); });

            // Smart Auto Retry (con umbrales configurables en UI)
            AddToggle(
                "Auto Retry (Alt+R)",
                () => _settings.SmartAutoRetry.Enabled,
                val => { _settings.SmartAutoRetry.Enabled = val; _settings.Save(); });

            double?[] retryAccValues = { null, 90.0, 93.0, 95.0, 96.0, 97.0, 98.0, 99.0 };
            AddSelector(
                "Retry: Precisión mín.",
                new[] { "Desactivado", "90%", "93%", "95%", "96%", "97%", "98%", "99%" },
                () =>
                {
                    if (!_settings.SmartAutoRetry.MinAccuracy.HasValue) return 0;
                    for (int i = 1; i < retryAccValues.Length; i++)
                        if (Math.Abs(retryAccValues[i]!.Value - _settings.SmartAutoRetry.MinAccuracy.Value) < 0.5) return i;
                    return 0;
                },
                index => { if (index >= 0 && index < retryAccValues.Length) { _settings.SmartAutoRetry.MinAccuracy = retryAccValues[index]; _settings.Save(); } });

            int?[] retryMissValues = { null, 0, 1, 2, 3, 5, 10 };
            AddSelector(
                "Retry: Misses máx.",
                new[] { "Desactivado", "0 (FC)", "1", "2", "3", "5", "10" },
                () =>
                {
                    if (!_settings.SmartAutoRetry.MaxMisses.HasValue) return 0;
                    for (int i = 1; i < retryMissValues.Length; i++)
                        if (retryMissValues[i]!.Value == _settings.SmartAutoRetry.MaxMisses.Value) return i;
                    return 0;
                },
                index => { if (index >= 0 && index < retryMissValues.Length) { _settings.SmartAutoRetry.MaxMisses = retryMissValues[index]; _settings.Save(); } });

            AddToggle(
                "Retry: Al fallar",
                () => _settings.SmartAutoRetry.RetryOnFail,
                val => { _settings.SmartAutoRetry.RetryOnFail = val; _settings.Save(); });

            // Velocidad progresiva (Progressive Rate Training)
            AddToggle(
                "Velocidad progresiva",
                () => _settings.ProgressiveRate.Enabled,
                val => { _settings.ProgressiveRate.Enabled = val; _settings.Save(); });

            double[] progInitRates = { 0.70, 0.75, 0.80, 0.85, 0.90, 0.95, 1.00, 1.10 };
            AddSelector(
                "Progresiva: Inicio",
                new[] { "0.70x", "0.75x", "0.80x", "0.85x", "0.90x", "0.95x", "1.00x", "1.10x" },
                () =>
                {
                    for (int i = 0; i < progInitRates.Length; i++)
                        if (Math.Abs(progInitRates[i] - _settings.ProgressiveRate.InitialRate) < 0.025) return i;
                    return 2;
                },
                index => { if (index >= 0 && index < progInitRates.Length) { _settings.ProgressiveRate.InitialRate = progInitRates[index]; _settings.ProgressiveRate.Validate(); _settings.Save(); } });

            double[] progTargetRates = { 0.85, 0.90, 0.95, 1.00, 1.10, 1.20, 1.30, 1.50 };
            AddSelector(
                "Progresiva: Objetivo",
                new[] { "0.85x", "0.90x", "0.95x", "1.00x", "1.10x", "1.20x", "1.30x", "1.50x" },
                () =>
                {
                    for (int i = 0; i < progTargetRates.Length; i++)
                        if (Math.Abs(progTargetRates[i] - _settings.ProgressiveRate.TargetRate) < 0.025) return i;
                    return 3;
                },
                index => { if (index >= 0 && index < progTargetRates.Length) { _settings.ProgressiveRate.TargetRate = progTargetRates[index]; _settings.ProgressiveRate.Validate(); _settings.Save(); } });

            AddSelector(
                "Progresiva: Paso",
                new[] { "+0.05x", "+0.10x" },
                () => _settings.ProgressiveRate.StepUp >= 0.08 ? 1 : 0,
                index => { _settings.ProgressiveRate.StepUp = index == 1 ? 0.10 : 0.05; _settings.Save(); });

            double[] progAccs = { 92.0, 94.0, 95.0, 96.0, 97.0, 98.0, 99.0 };
            AddSelector(
                "Progresiva: Precisión",
                new[] { "92%", "94%", "95%", "96%", "97%", "98%", "99%" },
                () =>
                {
                    for (int i = 0; i < progAccs.Length; i++)
                        if (Math.Abs(progAccs[i] - _settings.ProgressiveRate.MinAccuracy) < 0.5) return i;
                    return 3;
                },
                index => { if (index >= 0 && index < progAccs.Length) { _settings.ProgressiveRate.MinAccuracy = progAccs[index]; _settings.Save(); } });

            // Práctica por columnas
            AddSelector(
                "Columnas activas",
                new[] { "Todas", "Mano izquierda", "Mano derecha" },
                () => _settings.ColumnPractice.Preset switch
                {
                    Core.Practice.ColumnPracticePreset.LeftHand => 1,
                    Core.Practice.ColumnPracticePreset.RightHand => 2,
                    _ => 0
                },
                index =>
                {
                    _settings.ColumnPractice.Preset = index switch
                    {
                        1 => Core.Practice.ColumnPracticePreset.LeftHand,
                        2 => Core.Practice.ColumnPracticePreset.RightHand,
                        _ => Core.Practice.ColumnPracticePreset.All
                    };
                    _settings.Save();
                });

            AddToggle(
                "Excluir columnas",
                () => _settings.ColumnPractice.ExcludeFromEvaluation,
                val => { _settings.ColumnPractice.ExcludeFromEvaluation = val; _settings.Save(); });

            OverlaySettingItem? profileSelector = null;
            string[] BuildProfileOptions()
            {
                var list = _game.ProfileManager?.Profiles;
                if (list == null || list.Count == 0) return new[] { "Sin perfiles guardados" };
                var arr = new string[list.Count];
                for (int i = 0; i < list.Count; i++)
                    arr[i] = list[i].BoundKeyCount.HasValue ? $"{list[i].Name} [{list[i].BoundKeyCount}K]" : list[i].Name;
                return arr;
            }
            profileSelector = OverlaySettingItem.CreateSelector(
                "Perfil de práctica activo",
                BuildProfileOptions(),
                () =>
                {
                    if (profileSelector != null) profileSelector.SelectorOptions = BuildProfileOptions();
                    var list = _game.ProfileManager?.Profiles;
                    string? active = _game.ProfileManager?.ActiveProfileName;
                    if (list == null || string.IsNullOrEmpty(active)) return -1;
                    for (int i = 0; i < list.Count; i++)
                        if (string.Equals(list[i].Name, active, StringComparison.OrdinalIgnoreCase)) return i;
                    return -1;
                },
                index =>
                {
                    var list = _game.ProfileManager?.Profiles;
                    if (list != null && index >= 0 && index < list.Count)
                        _game.ApplyPracticeProfile(list[index].Name);
                });
            _settingItems.Add(profileSelector);

            _settingItems.Add(OverlaySettingItem.CreateSelector(
                "Acciones de perfil de práctica",
                new[]
                {
                    "Crear perfil desde ajustes actuales",
                    "Duplicar perfil activo",
                    "Vincular activo a 4K",
                    "Vincular activo a 7K",
                    "Quitar vínculo de keycount",
                    "Eliminar perfil activo",
                    "Importar perfil (.json)…",
                    "Exportar perfil activo (.json)…"
                },
                () => -1,
                index =>
                {
                    var mgr = _game.ProfileManager;
                    if (mgr == null) return;
                    try
                    {
                        if (index == 0)
                        {
                            var p = Core.Profiles.PracticeProfile.CaptureFrom(_settings, mgr.MakeUniqueName("Práctica"));
                            p.LinkedHudPresetName = _game.HudPresetManager?.ActiveLayout.Name;
                            mgr.SaveProfile(p, allowOverwrite: false);
                            _game.Notify($"Perfil creado: {p.Name}");
                        }
                        else if (index == 1 && mgr.ActiveProfileName != null)
                        {
                            var dup = mgr.Duplicate(mgr.ActiveProfileName);
                            if (dup != null) _game.Notify($"Perfil duplicado: {dup.Name}");
                        }
                        else if ((index == 2 || index == 3 || index == 4) && mgr.ActiveProfileName != null)
                        {
                            var cur = mgr.FindByName(mgr.ActiveProfileName);
                            if (cur != null)
                            {
                                cur.BoundKeyCount = index == 2 ? 4 : index == 3 ? 7 : null;
                                mgr.SaveProfile(cur, allowOverwrite: true);
                                _game.Notify(cur.BoundKeyCount.HasValue
                                    ? $"Perfil «{cur.Name}» vinculado a {cur.BoundKeyCount}K."
                                    : $"Vínculo de keycount quitado de «{cur.Name}».");
                            }
                        }
                        else if (index == 5 && mgr.ActiveProfileName != null)
                        {
                            string removed = mgr.ActiveProfileName;
                            if (mgr.Delete(removed)) _game.Notify($"Perfil eliminado: {removed}");
                        }
                        else if (index == 6)
                        {
                            using var dlg = new System.Windows.Forms.OpenFileDialog
                            {
                                Title = "Importar perfil de práctica",
                                Filter = "Perfil de práctica (*.json)|*.json",
                                CheckFileExists = true
                            };
                            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                            {
                                var imported = mgr.ImportProfile(dlg.FileName);
                                _game.Notify($"Perfil importado: {imported.Name}");
                            }
                        }
                        else if (index == 7 && mgr.ActiveProfileName != null)
                        {
                            var cur = mgr.FindByName(mgr.ActiveProfileName);
                            if (cur != null)
                            {
                                using var dlg = new System.Windows.Forms.SaveFileDialog
                                {
                                    Title = "Exportar perfil de práctica",
                                    Filter = "Perfil de práctica (*.json)|*.json",
                                    DefaultExt = "json",
                                    FileName = $"{Core.Profiles.PracticeProfileManager.SanitizeFileName(cur.Name)}.json",
                                    OverwritePrompt = true
                                };
                                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                                {
                                    mgr.ExportProfile(cur, dlg.FileName);
                                    _game.Notify($"Perfil exportado: {Path.GetFileName(dlg.FileName)}");
                                }
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                    {
                        _game.Notify(ex.Message, NoticeKind.Warning, ex);
                    }
                }));
        }

        private void AddGameplaySettings()
        {
            AddSection("JUGABILIDAD", "JUEGO");

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Velocidad de desplazamiento",
                1.0f, 40.0f,
                () => (float)_settings.ScrollSpeed,
                (val) => {
                    int intVal = (int)Math.Round(val);

                    Core.SettingsService.Instance.ScrollSpeed = (double)intVal;
                },
                () =>
                {
                    double ms = Rulesets.Mania.UI.Drawables.DrawableManiaHitObject.CalculateScrollTime(_settings.ScrollSpeed, 1.0);
                    return $"{_settings.ScrollSpeed} ({ms:F0} ms)";
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Desplazamiento hacia abajo",
                () => EffectiveDownScroll,
                () => {
                    var settings = Core.SettingsService.Instance;
                    bool nextDownScroll = !EffectiveDownScroll;
                    settings.UseSkinScrollDirection = false;
                    settings.DownScroll = nextDownScroll;
                    _settings.Save();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Usar dirección de la skin",
                () => _settings.UseSkinScrollDirection,
                () => {
                    Core.SettingsService.Instance.UseSkinScrollDirection = !_settings.UseSkinScrollDirection;
                    _settings.Save();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Ajustar velocidad al BPM",
                () => _settings.ScaleScrollSpeedWithBPM,
                () => {
                    Core.SettingsService.Instance.ScaleScrollSpeedWithBPM = !_settings.ScaleScrollSpeedWithBPM;
                    _settings.Save();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Posición de los receptores",
                0.1f, 0.95f,
                () => _settings.ReceptorPosition,
                (val) => {
                    Core.SettingsService.Instance.ReceptorPosition = val;
                    Core.SettingsService.Instance.UseSkinReceptorPosition = false;
                },
                () => $"{(int)(_settings.ReceptorPosition * 100)}%"
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Usar posición de la skin",
                () => _settings.UseSkinReceptorPosition,
                () => {
                    Core.SettingsService.Instance.UseSkinReceptorPosition = !_settings.UseSkinReceptorPosition;
                    _settings.Save();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Oscurecer el fondo",
                0.0f, 1.0f,
                () => _settings.BackgroundDim,
                (val) => { _settings.BackgroundDim = val; },
                () => $"{(int)(_settings.BackgroundDim * 100)}%"
            ));

            _settingItems.Add(OverlaySettingItem.CreateSelector(
                "Reglas de juego",
                new[] { "osu!stable (clásico)", "osu!lazer" },
                () => _settings.GameplayRuleset == ManiaGameplayRuleset.Lazer ? 1 : 0,
                index =>
                {
                    _settings.GameplayRuleset = index == 1 ? ManiaGameplayRuleset.Lazer : ManiaGameplayRuleset.Stable;
                    _settings.Save();
                }
            ));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Pérdida de vida",
                () => _settings.HealthDrainEnabled,
                () => { _settings.HealthDrainEnabled = !_settings.HealthDrainEnabled; _settings.Save(); }, () => "No (práctica)"
            ));

            // --- CATEGORÍA: AUDIO ---
        }

        private void AddAudioSettings()
        {
            _settingItems.Add(OverlaySettingItem.CreateHeader("AUDIO"));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Volumen general",
                0.0f, 1.0f,
                () => _settings.MasterVolume,
                (val) => {

                    Core.SettingsService.Instance.MasterVolume = val;
                },
                () => $"{(int)(_settings.MasterVolume * 100)}%"
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Volumen de la música",
                0.0f, 1.0f,
                () => _settings.MusicVolume,
                (val) => {

                    Core.SettingsService.Instance.MusicVolume = val;
                },
                () => $"{(int)(_settings.MusicVolume * 100)}%"
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Volumen de los hitsounds",
                0.0f, 1.0f,
                () => _settings.HitsoundVolume,
                (val) => {

                    Core.SettingsService.Instance.HitsoundVolume = val;
                },
                () => $"{(int)(_settings.HitsoundVolume * 100)}%"
            ));

            _settingItems.Add(OverlaySettingItem.CreateSlider(
                "Offset global",
                -250f, 250f,
                () => (float)_settings.GlobalAudioOffset,
                (val) => {

                    Core.SettingsService.Instance.GlobalOffsetMs = (int)Math.Round(val);
                },
                () => $"{_settings.GlobalAudioOffset:F0}ms"
            ));
            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Asistente de calibración de offset",
                () => _game.IsOffsetCalibrationOpen,
                () => _game.OpenOffsetCalibration(),
                () => "Calibrar…"
            ));
            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Priorizar hitsounds de la skin",
                () => _settings.OverrideMapHitsounds,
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
            _settingItems.Add(OverlaySettingItem.CreateHeader("PANTALLA"));

            var displayModes = new[]
            {
                WindowDisplayMode.Windowed,
                WindowDisplayMode.Borderless,
                WindowDisplayMode.ExclusiveFullscreen
            };
            _settingItems.Add(OverlaySettingItem.CreateSelector(
                "Modo de pantalla",
                new[] { "Ventana", "Sin bordes", "Pantalla completa exclusiva" },
                () => Array.IndexOf(displayModes, _settings.EffectiveDisplayMode) is int idx and >= 0 ? idx : 0,
                (index) => {
                    if (index >= 0 && index < displayModes.Length)
                    {
                        _game.ApplyDisplayMode(_settings.WindowWidth, _settings.WindowHeight, displayModes[index]);
                    }
                }
            ));

            // Resoluciones según modo activo (Windowed / Borderless / ExclusiveFullscreen) y monitor actual (cacheado)
            var currentResolutions = _game.GetAvailableResolutions(_settings.EffectiveDisplayMode);
            string[] BuildResolutionNames(IReadOnlyList<(int Width, int Height, string Label)> list)
            {
                var names = new string[list.Count + 1];
                for (int i = 0; i < list.Count; i++) names[i] = list[i].Label;
                names[^1] = "Personalizada";
                return names;
            }

            _settingItems.Add(_resolutionSelector = OverlaySettingItem.CreateSelector(
                "Resolución",
                BuildResolutionNames(currentResolutions),
                () => {
                    var fresh = _game.GetAvailableResolutions(_settings.EffectiveDisplayMode);
                    if (!ReferenceEquals(fresh, currentResolutions))
                    {
                        currentResolutions = fresh;
                        _resolutionSelector!.SelectorOptions = BuildResolutionNames(currentResolutions);
                    }
                    for (int i = 0; i < currentResolutions.Count; i++)
                    {
                        if (currentResolutions[i].Width == _settings.WindowWidth && currentResolutions[i].Height == _settings.WindowHeight)
                            return i;
                    }
                    return currentResolutions.Count;
                },
                (index) => {
                    if (index >= 0 && index < currentResolutions.Count)
                    {
                        var res = currentResolutions[index];
                        _game.ApplyDisplayMode(res.Width, res.Height, _settings.EffectiveDisplayMode);
                    }
                }
            ));

            AddToggle("Mostrar FPS", () => _settings.ShowFPS, value => { _settings.ShowFPS = value; _settings.Save(); });

            var limiter = OverlaySettingItem.CreateSelector(
                "Límite de FPS",
                new[] { "VSync", "VSync (VRR)", "2× Hz del monitor", "4× Hz del monitor", "8× Hz del monitor",
                    "Casi sin límite (1000 FPS)", "Sin límite" },
                () => (int)_settings.EffectiveFrameLimiter,
                index => _game.SetFrameLimiter((FrameLimiterMode)index));
            _settingItems.Add(limiter);

            var presentationBackends = new[]
            {
                PresentationBackend.FlipModel,
                PresentationBackend.HybridDxgi,
                PresentationBackend.LegacyDxgi
            };
            _settingItems.Add(OverlaySettingItem.CreateSelector(
                "Backend de presentación",
                new[]
                {
                    "Flip Model (recomendado)",
                    "Hybrid DXGI",
                    "Legacy DXGI"
                },
                () => Array.IndexOf(presentationBackends, _settings.PresentationBackend) is int bIdx and >= 0 ? bIdx : 0,
                index =>
                {
                    if (index >= 0 && index < presentationBackends.Length)
                        _game.SetPresentationBackend(presentationBackends[index]);
                }));

            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Estado del backend (requiere reinicio)",
                () => _game.PresentationBackendRestartRequired,
                () =>
                {
                    if (_game.PresentationBackendRestartRequired)
                        _game.RequestControlledRestart();
                },
                () =>
                {
                    if (_game.PresentationBackendRestartRequired)
                        return "Reiniciar para aplicar";
                    if (_game.HasPresentationBackendCliOverride)
                        return $"CLI: {_game.ActivePresentationBackendLabel}";
                    return $"Activo: {_game.ActivePresentationBackendLabel}";
                }));

            _settingItems.Add(new OverlaySettingItem(
                "Detalle del backend",
                () => PresentationBackendPolicy.FormatDescription(_settings.PresentationBackend),
                isSlider: false, min: 0, max: 0, getSlider: () => 0, onSliderChanged: _ => { },
                isToggle: false, onToggle: () => { }, isHeader: false));

        }

    }
}
