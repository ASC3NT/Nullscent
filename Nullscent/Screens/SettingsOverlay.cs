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
    /// <summary>
    /// Panel global de configuración deslizable (estilo McOsu / osu!lazer).
    /// Se activa con Ctrl+O y se desliza desde la izquierda.
    /// Bloquea el input de pantallas inferiores cuando está completamente abierto.
    /// </summary>
    public class SettingsOverlay
    {
        private readonly Game1 _game;
        private readonly InputManager _inputManager;
        private readonly TrueTypeFontRenderer _fontRenderer;
        private readonly GameSettings _settings;

        private readonly List<OverlaySettingItem> _settingItems = new();
        private OverlaySettingItem? _skinSelector;
        private OverlaySettingItem? _librarySelector;
        private List<(string Name, string? Path)> _skins = new();
        private int _selectedIndex = 0;
        private int _scrollOffset = 0;

        private KeyboardState _previousKeyState;
        private MouseState _prevMouseState;
        private float[] _hoverProgressArray = Array.Empty<float>();

        // Animación de deslizamiento
        public bool IsOpen { get; private set; } = false;
        private float _currentX = -PANEL_WIDTH - 30f;
        private const float PANEL_WIDTH = 520f;

        // Arrastre de sliders
        private int _draggingIndex = -1;
        private float _lastDragFraction = -1;
        private bool _dragChanged;
        private bool _dismissalPending;
        private int _dropdownOffset;
        private const int OptionHeight = 26;

        // Configuración visual de Keybinds en el panel
        private bool _isBindingKey;
        private int _bindingKeyCount = 4;
        private int _bindingColumnIndex = -1;
        private bool _showKeybinds = false;

        public bool OwnsInput => IsOpen || IsVisible || _dismissalPending;
        public bool IsVisible => _currentX > -PANEL_WIDTH + 1.0f;

        private bool EffectiveDownScroll
        {
            get
            {
                int keyCount = Math.Clamp(_inputManager.ActiveKeyCount, 1, 18);
                bool? skinUpsideDown = _game.SkinManager.GetUpsideDownPreference(keyCount);
                return ManiaSkinRules.ResolveDownScroll(_settings.DownScroll,
                    _settings.UseSkinScrollDirection, skinUpsideDown);
            }
        }

        public SettingsOverlay(Game1 game, InputManager inputManager, TrueTypeFontRenderer fontRenderer)
        {
            _game = game;
            _inputManager = inputManager;
            _fontRenderer = fontRenderer;
            _settings = game.Settings;
            _game.SkinCatalog.CatalogChanged += RefreshSkinSelector;
        }

        private void RefreshSkinSelector()
        {
            _skins = new List<(string Name, string? Path)> { ("Nullscent (interna)", null) };
            foreach (var entry in _game.SkinCatalog.Entries)
            {
                string prefix = entry.Status == SkinValidity.Invalid ? "[inválida] "
                    : entry.Status == SkinValidity.Partial ? "[parcial] " : "";
                bool external = _game.SkinCatalog.ExternalRoot is { } root && Nullscent.IO.StableLibrary.Contains(root, entry.Directory);
                _skins.Add((prefix + Path.GetFileName(entry.Directory) + (external ? " · osu!" : ""), entry.Directory));
            }
            if (_skinSelector != null) _skinSelector.SelectorOptions = _skins.ConvertAll(s => s.Name).ToArray();
        }
        // Common row helpers. See the settings guide for examples.
        private void AddSection(string title) => _settingItems.Add(OverlaySettingItem.CreateHeader(title));
        private void AddToggle(string name, Func<bool> read, Action<bool> write) => _settingItems.Add(OverlaySettingItem.CreateToggle(name, () => read() ? "ON" : "OFF", () => write(!read())));
        private void AddSlider(string name, float min, float max, Func<float> read, Action<float> write, Func<float, string> format) => _settingItems.Add(OverlaySettingItem.CreateSlider(name, min, max, read, write, () => format(read())));
        private void AddSelector(string name, string[] options, Func<int> read, Action<int> write) => _settingItems.Add(OverlaySettingItem.CreateSelector(name, options, read, write));

        public void Initialize()
        {
            Console.WriteLine("[SettingsOverlay] Initializing global settings panel...");

            _settingItems.Clear();
            RefreshSkinSelector();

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

            _settingItems.Add(OverlaySettingItem.CreateHeader("CONTROLS"));
            _settingItems.Add(OverlaySettingItem.CreateToggle(
                "Configure Keys",
                () => "CONFIGURE...",
                () => { _showKeybinds = true; }
            ));
            _bindingKeyCount = _inputManager.ActiveKeyCount;
            _previousKeyState = Keyboard.GetState();
            _prevMouseState = _game.GetUiMouseState();
            _hoverProgressArray = new float[_settingItems.Count];
        }

        public void Toggle()
        {
            if (IsOpen)
            {
                Close();
                return;
            }

            IsOpen = true;
            _dismissalPending = false;
            _bindingKeyCount = _inputManager.ActiveKeyCount;
            _previousKeyState = Keyboard.GetState();
            _prevMouseState = _game.GetUiMouseState();
        }

        private Rectangle CloseBounds => new((int)_currentX + (int)PANEL_WIDTH - 85, 25, 60, 27);

        private void Close()
        {
            FinishDrag();
            IsOpen = false;
            _showKeybinds = false;
            _isBindingKey = false;
            _dismissalPending = true;
            foreach (var item in _settingItems)
                item.IsSelectorOpen = false;
        }

        private void FinishDrag()
        {
            _draggingIndex = -1;
            _lastDragFraction = -1;
            if (_dragChanged)
                _settings.Save();
            _dragChanged = false;
        }

        private void ApplySlider(OverlaySettingItem item, Rectangle bounds, int mouseX)
        {
            float fraction = Math.Clamp((float)(mouseX - bounds.X) / bounds.Width, 0f, 1f);
            if (fraction == _lastDragFraction) return;
            _lastDragFraction = fraction;
            item.OnSliderChanged(item.MinSliderValue + fraction * (item.MaxSliderValue - item.MinSliderValue));
            _dragChanged = true;
        }

        private Rectangle DropdownBounds(OverlaySettingItem item, int listX, int listWidth, int rowY)
        {
            int height = OptionHeight * Math.Min(item.SelectorOptions.Length, Math.Max(1, (_game.WindowHeight - 96) / OptionHeight));
            int y = Math.Clamp(rowY + 23, 65, Math.Max(65, _game.WindowHeight - height - 12));
            return item == _skinSelector || item == _librarySelector
                ? new Rectangle(listX, y, listWidth, height)
                : new Rectangle(listX + listWidth - 225, y, 210, height);
        }

        private int GetFirstOption(OverlaySettingItem item, Rectangle bounds) =>
            Math.Clamp(_dropdownOffset, 0, Math.Max(0, item.SelectorOptions.Length - bounds.Height / OptionHeight));

        public void Update(GameTime gameTime) =>
            UpdateInput((float)gameTime.ElapsedGameTime.TotalSeconds, Keyboard.GetState(), _game.GetUiMouseState(), _game.IsActive);

        internal void UpdateInput(float dt, KeyboardState currentKeyState, MouseState currentMouseState, bool isActive)
        {

            float targetX = IsOpen ? 0f : -PANEL_WIDTH - 20f;
            _currentX = MathHelper.Lerp(_currentX, targetX, 1f - MathF.Exp(-dt * 22f));

            if (!isActive)
            {
                FinishDrag();
                _previousKeyState = currentKeyState;
                _prevMouseState = currentMouseState;
                return;
            }

            bool clicked = currentMouseState.LeftButton == ButtonState.Pressed &&
                _prevMouseState.LeftButton == ButtonState.Released;

            if (!IsOpen)
            {
                if (!IsVisible && currentKeyState.IsKeyUp(Keys.Escape) &&
                    currentKeyState.IsKeyUp(Keys.Enter) && currentKeyState.IsKeyUp(Keys.Space) &&
                    currentMouseState.LeftButton == ButtonState.Released)
                    _dismissalPending = false;
                return;
            }

            if (clicked && (CloseBounds.Contains(currentMouseState.Position) ||
                currentMouseState.X >= _currentX + PANEL_WIDTH))
            {
                Close();
                return;
            }

            if (!_isBindingKey && IsKeyPressed(currentKeyState, Keys.Escape))
            {
                if (_showKeybinds)
                    _showKeybinds = false;
                else
                    Close();
                _previousKeyState = currentKeyState;
                return;
            }

            // Manejar captura de tecla para Keybind
            if (_isBindingKey)
            {
                var pressedKeys = currentKeyState.GetPressedKeys();
                foreach (var key in pressedKeys)
                {
                    if (_previousKeyState.IsKeyUp(key))
                    {
                        if (key == Keys.Escape)
                        {
                            _isBindingKey = false;
                        }
                        else
                        {
                            _inputManager.SetKeybind(_bindingKeyCount, _bindingColumnIndex, key);
                            _isBindingKey = false;
                            _settings.CustomKeybinds = _inputManager.SerializeCustomKeybinds();
                            _settings.Save();
                            Console.WriteLine($"[SettingsOverlay] Bound {_bindingKeyCount}K Col {_bindingColumnIndex} to {key}");
                        }
                        break;
                    }
                }
                _previousKeyState = currentKeyState;
                _prevMouseState = currentMouseState;
                return;
            }

            int py = 80;
            int ph = _game.WindowHeight - py - 100;
            int ih = 44;
            int maxVisibleItems = Math.Max(1, ph / ih);

            int lx = (int)_currentX + 20;
            int lw = (int)PANEL_WIDTH - 40;

            _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, _settingItems.Count - maxVisibleItems));

            // Si el mapper de keybinds está visible en pantalla (progreso > 0.5), el scroll y hover normal se desactiva
            if (!_showKeybinds)
            {
                // Actualizar transiciones de hover normales
                if (_hoverProgressArray.Length != _settingItems.Count)
                {
                    _hoverProgressArray = new float[_settingItems.Count];
                }

                for (int i = 0; i < _settingItems.Count; i++)
                {
                    if (_settingItems[i].IsHeader) continue;

                    bool active = (i == _selectedIndex);
                    int yPos = py + 30 + (i - _scrollOffset) * ih;
                    var itemRect = new Rectangle(lx, yPos - 5, lw, ih - 6);

                    if (itemRect.Contains(currentMouseState.X, currentMouseState.Y))
                    {
                        active = true;
                    }

                    float target = active ? 1.0f : 0.0f;
                    _hoverProgressArray[i] += (target - _hoverProgressArray[i]) * dt * 10f;
                }

                int wheelDelta = currentMouseState.ScrollWheelValue - _prevMouseState.ScrollWheelValue;
                if (_draggingIndex < 0 && wheelDelta != 0)
                {
                    int direction = -Math.Sign(wheelDelta);
                    int selectorIndex = _settingItems.FindIndex(item => item.IsSelectorOpen);
                    if (selectorIndex >= 0)
                    {
                        var selector = _settingItems[selectorIndex];
                        var bounds = DropdownBounds(selector, lx, lw, py + 30 + (selectorIndex - _scrollOffset) * ih);
                        _dropdownOffset = Math.Clamp(_dropdownOffset + direction, 0,
                            Math.Max(0, selector.SelectorOptions.Length - bounds.Height / OptionHeight));
                    }
                    else
                        _scrollOffset = Math.Clamp(_scrollOffset + direction, 0, Math.Max(0, _settingItems.Count - maxVisibleItems));
                }

                // Manejar arrastre continuo de Sliders
                if (_draggingIndex != -1)
                {
                    if (currentMouseState.LeftButton == ButtonState.Pressed)
                    {
                        var item = _settingItems[_draggingIndex];
                        if (item.IsSlider && item.SliderBounds != null)
                        {
                            ApplySlider(item, item.SliderBounds.Value, currentMouseState.X);
                        }
                    }
                    else
                    {
                        FinishDrag();
                    }
                }
            }

            // Procesar Clics del mouse
            if (clicked)
            {
                if (_showKeybinds)
                {
                    // === Clics en el Sub-Panel de Keybinds Mapper ===
                    int kX = lx;
                    int kY = py + 30;

                    // Botón "Back"
                    var backRect = new Rectangle(kX + 10, kY, 80, 26);
                    if (backRect.Contains(currentMouseState.X, currentMouseState.Y))
                    {
                        _showKeybinds = false;
                        _prevMouseState = currentMouseState;
                        return;
                    }

                    // Selector de K (4K - 7K)
                    int selectorY = kY + 50;
                    int btnW = 55;
                    int btnH = 28;
                    int spacing = 8;
                    int startBtnX = kX + (lw - (4 * btnW + 3 * spacing)) / 2;

                    for (int k = 4; k <= 7; k++)
                    {
                        var btnRect = new Rectangle(startBtnX + (k - 4) * (btnW + spacing), selectorY, btnW, btnH);
                        if (btnRect.Contains(currentMouseState.X, currentMouseState.Y))
                        {
                            _bindingKeyCount = k;
                            break;
                        }
                    }

                    // Selector de columna individual
                    int keyRowsY = selectorY + 50;
                    int rowH = 28;
                    if (_inputManager.Keybinds.TryGetValue(_bindingKeyCount, out Keys[]? keys))
                    {
                        for (int c = 0; c < _bindingKeyCount; c++)
                        {
                            int rowY = keyRowsY + c * (rowH + 6);
                            var bindBtnRect = new Rectangle(kX + 130, rowY, lw - 140, rowH);
                            if (bindBtnRect.Contains(currentMouseState.X, currentMouseState.Y))
                            {
                                _isBindingKey = true;
                                _bindingColumnIndex = c;
                                break;
                            }
                        }
                    }
                }
                else
                {
                    // === Clics en el Listado de Ajustes Estándar ===
                    
                    // 1. Comprobar si hay algún selector abierto
                    OverlaySettingItem? openSelector = null;
                    int openSelectorIndex = -1;
                    for (int i = 0; i < _settingItems.Count; i++)
                    {
                        if (_settingItems[i].IsSelector && _settingItems[i].IsSelectorOpen)
                        {
                            openSelector = _settingItems[i];
                            openSelectorIndex = i;
                            break;
                        }
                    }

                    if (openSelector != null)
                    {
                        int yPos = py + 30 + (openSelectorIndex - _scrollOffset) * ih;
                        var dropdownRect = DropdownBounds(openSelector, lx, lw, yPos);
                        if (dropdownRect.Contains(currentMouseState.Position))
                        {
                            int firstOption = GetFirstOption(openSelector, dropdownRect);
                            int clickedOption = firstOption + (currentMouseState.Y - dropdownRect.Y) / OptionHeight;
                            openSelector.OnSelectorChanged?.Invoke(clickedOption);
                        }
                        openSelector.IsSelectorOpen = false;
                        _previousKeyState = currentKeyState;
                        _prevMouseState = currentMouseState;
                        return;
                    }

                    // 2. Clics normales en items
                    int startIndex = _scrollOffset;
                    int endIndex = Math.Min(_scrollOffset + maxVisibleItems, _settingItems.Count);

                    for (int i = startIndex; i < endIndex; i++)
                    {
                        var item = _settingItems[i];
                        if (item.IsHeader) continue;

                        int yPos = py + 30 + (i - _scrollOffset) * ih;
                        var itemRect = new Rectangle(lx, yPos - 5, lw, ih - 6);

                        if (itemRect.Contains(currentMouseState.X, currentMouseState.Y))
                        {
                            _selectedIndex = i;

                            if (item.IsSlider)
                            {
                                var sliderRect = new Rectangle(lx + lw - 170, yPos + 6, 110, 16);
                                item.SliderBounds = sliderRect;
                                if (sliderRect.Contains(currentMouseState.Position))
                                {
                                    _draggingIndex = i;
                                    ApplySlider(item, sliderRect, currentMouseState.X);
                                }
                            }
                            else if (item.IsToggle)
                            {
                                item.OnToggle?.Invoke();
                            }
                            else if (item.IsSelector)
                            {
                                item.IsSelectorOpen = true;
                                _dropdownOffset = 0;
                            }
                            break;
                        }
                    }
                }
            }

            _previousKeyState = currentKeyState;
            _prevMouseState = currentMouseState;
        }

        public void Draw(GameTime gameTime)
        {
            if (!IsVisible) return;

            var spriteBatch = _game.SpriteBatch;
            var mouseState = _game.GetUiMouseState();

            // Dibujar fondo oscurecido para la pantalla inferior
            float dimAlpha = IsOpen ? Math.Clamp((_currentX + PANEL_WIDTH) / PANEL_WIDTH * 0.4f, 0.0f, 0.4f) : 0.0f;
            if (dimAlpha > 0.01f)
            {
                spriteBatch.Begin();
                _fontRenderer.DrawBox(new Rectangle(0, 0, _game.WindowWidth, _game.WindowHeight), Color.Black * dimAlpha);
                spriteBatch.End();
            }

            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);

            // 1. Dibujar Contenedor del Panel
            var panelRect = new Rectangle((int)_currentX, 0, (int)PANEL_WIDTH, _game.WindowHeight);
            _fontRenderer.DrawBox(panelRect, new Color(18, 18, 24, 250)); // Panel oscuro con alta opacidad

            // Línea de borde derecho neón rosa
            var borderRect = new Rectangle((int)(_currentX + PANEL_WIDTH - 2), 0, 2, _game.WindowHeight);
            _fontRenderer.DrawBox(borderRect, new Color(60, 190, 130));

            // Sombra a la derecha
            for (int i = 0; i < 15; i++)
            {
                var shadowLine = new Rectangle((int)(_currentX + PANEL_WIDTH + i), 0, 1, _game.WindowHeight);
                _fontRenderer.DrawBox(shadowLine, Color.Black * (0.18f * (1.0f - (i / 15f))));
            }

            int py = 80;
            int ph = _game.WindowHeight - py - 100;
            int ih = 44;
            int maxVisibleItems = Math.Max(1, ph / ih);

            int lx = (int)_currentX + 20;
            int lw = (int)PANEL_WIDTH - 40;

            // Offsets de deslizamiento lateral entre los dos sub-paneles

            // Título de Configuración (desliza con el panel estándar)
            _fontRenderer.SetFontSize(32);
            if (!_showKeybinds) _fontRenderer.DrawText("SETTINGS", new Vector2(lx + 10, 25), new Color(60, 190, 130), 1.0f);
            if (!_showKeybinds && _game.StableLibraryPath is { } libraryPath && _scrollOffset < 2)
            {
                _fontRenderer.SetFontSize(12);
                _fontRenderer.DrawText(FitSelectorText(libraryPath, lw - 20), lx + 10, 65, Color.LightGray);
            }

            // --- 2. RENDERIZAR AJUSTES ESTÁNDAR ---
            int startIndex = _scrollOffset;
            int endIndex = Math.Min(_scrollOffset + maxVisibleItems, _settingItems.Count);

            for (int i = startIndex; !_showKeybinds && i < endIndex; i++)
            {
                var item = _settingItems[i];
                int yPos = py + 30 + (i - _scrollOffset) * ih;

                if (item.IsHeader)
                {
                    _fontRenderer.DrawBox(new Rectangle(lx, yPos - 5, lw, ih - 6), new Color(60, 190, 130, 14));
                    _fontRenderer.DrawBox(new Rectangle(lx, yPos - 5, 3, ih - 6), new Color(60, 190, 130) * 0.6f);
                    _fontRenderer.SetFontSize(14);
                    _fontRenderer.DrawText(item.Name, new Vector2(lx + 10, yPos + 4), new Color(60, 190, 130) * 0.8f, 1.0f);
                    // Línea decorativa
                    var lineRect = new Rectangle(lx + 10, yPos + 22, lw - 20, 1);
                    _fontRenderer.DrawBox(lineRect, Color.White * 0.08f);
                    continue;
                }

                float progress = i < _hoverProgressArray.Length ? _hoverProgressArray[i] : 0.0f;
                var itemRect = new Rectangle(lx, yPos - 5, lw, ih - 6);

                // Animación hover
                if (progress > 0.01f)
                {
                    _fontRenderer.DrawBox(itemRect, new Color(60, 190, 130, 30) * progress);
                    _fontRenderer.DrawBoxBorder(itemRect, new Color(60, 190, 130) * progress, 1);
                }

                // Nombre
                _fontRenderer.SetFontSize(16);
                Color textColor = Color.Lerp(new Color(200, 200, 210), Color.White, progress);
                _fontRenderer.DrawText(FitSelectorText(item.Name, item.IsSelector ? lw - 250 : item.IsSlider ? lw - 195 : lw - 165),
                    new Vector2(lx + 12, yPos), textColor, 1.0f);

                if (item.IsSlider)
                {
                    var sliderRect = new Rectangle(lx + lw - 170, yPos + 6, 110, 16);
                    item.SliderBounds = sliderRect;
                    DrawSlider(sliderRect, item.GetSliderValue(), item.MinSliderValue, item.MaxSliderValue, item.GetValue(), progress > 0.5f);
                }
                else if (item.IsToggle)
                {
                    var toggleRect = new Rectangle(lx + lw - 140, yPos + 1, 125, 22);
                    bool isON = item.GetValue().Contains("ON");
                    Color pillColor = isON ? new Color(60, 190, 130) : new Color(50, 50, 60);
                    _fontRenderer.DrawBox(toggleRect, pillColor);
                    _fontRenderer.DrawBoxBorder(toggleRect, Color.White * 0.4f, 1);

                    _fontRenderer.SetFontSize(12);
                    _fontRenderer.DrawTextCentered(item.GetValue(), toggleRect.X + toggleRect.Width / 2, toggleRect.Y + toggleRect.Height / 2, isON ? new Color(15, 35, 25) : Color.White);
                }
                else if (item.IsSelector)
                {
                    var selectorRect = new Rectangle(lx + lw - 225, yPos + 1, 210, 22);
                    Color selectorColor = item.IsSelectorOpen ? new Color(40, 40, 50) : new Color(30, 30, 40);
                    _fontRenderer.DrawBox(selectorRect, selectorColor);
                    _fontRenderer.DrawBoxBorder(selectorRect, progress > 0.5f || item.IsSelectorOpen ? new Color(60, 190, 130) : Color.White * 0.3f, 1);

                    _fontRenderer.SetFontSize(12);
                    _fontRenderer.DrawTextCentered(FitSelectorText(item == _librarySelector ? (_game.StableLibraryPath == null ? "Desconectada" : "Solo lectura")
                        : item.Name == "Resolution" ? $"{_game.WindowWidth}×{_game.WindowHeight}" : item.GetValue(), selectorRect.Width - 24), selectorRect.X + (selectorRect.Width - 16) / 2, selectorRect.Y + selectorRect.Height / 2, Color.White);

                    int arrowX = selectorRect.X + selectorRect.Width - 14;
                    int arrowY = selectorRect.Y + (selectorRect.Height - 10) / 2;
                    _fontRenderer.SetFontSize(10);
                    _fontRenderer.DrawText(item.IsSelectorOpen ? "^" : "v", new Vector2(arrowX, arrowY - 2), new Color(60, 190, 130));
                }
            }

            // Scrollbar indicador
            if (_settingItems.Count > maxVisibleItems && !_showKeybinds)
            {
                int scrollbarHeight = Math.Max(20, (ph * maxVisibleItems) / _settingItems.Count);
                float scrollPercent = (float)_scrollOffset / (_settingItems.Count - maxVisibleItems + 1);
                int scrollbarY = py + 20 + (int)((ph - scrollbarHeight - 30) * scrollPercent);

                var scrollbarRect = new Rectangle(lx + lw - 4, scrollbarY, 3, scrollbarHeight);
                _fontRenderer.DrawBox(scrollbarRect, new Color(60, 190, 130));
            }

            // --- 3. RENDERIZAR SUB-PANEL KEYBINDS MAPPER (SLIDING FROM RIGHT) ---
            if (_showKeybinds)
            {
                int kX = lx;
                int kY = py + 30;

                // Título de la sección
                _fontRenderer.SetFontSize(24);
                _fontRenderer.DrawText("KEY BINDINGS", new Vector2(kX + 10, 20), new Color(60, 190, 130), 1.0f);

                // Botón "Back"
                var backRect = new Rectangle(kX + 10, kY, 80, 26);
                bool backHovered = backRect.Contains(mouseState.X, mouseState.Y);
                _fontRenderer.DrawBox(backRect, backHovered ? new Color(50, 50, 60) : new Color(30, 30, 40));
                _fontRenderer.DrawBoxBorder(backRect, backHovered ? new Color(60, 190, 130) : Color.Gray, 1);
                _fontRenderer.SetFontSize(12);
                _fontRenderer.DrawTextCentered("<- Back", backRect.X + backRect.Width / 2, backRect.Y + backRect.Height / 2, Color.White);

                // Selector de K (4K - 7K)
                int selectorY = kY + 50;
                int btnW = 55;
                int btnH = 28;
                int spacing = 8;
                int startBtnX = kX + (lw - (4 * btnW + 3 * spacing)) / 2;

                for (int k = 4; k <= 7; k++)
                {
                    int btnX = startBtnX + (k - 4) * (btnW + spacing);
                    var btnRect = new Rectangle(btnX, selectorY, btnW, btnH);
                    bool isBtnHovered = btnRect.Contains(mouseState.X, mouseState.Y);
                    bool isBtnActive = _bindingKeyCount == k;

                    Color btnBg = isBtnActive ? new Color(60, 190, 130) : (isBtnHovered ? new Color(50, 50, 65) : new Color(30, 30, 40));
                    _fontRenderer.DrawBox(btnRect, btnBg);
                    _fontRenderer.DrawBoxBorder(btnRect, isBtnActive ? Color.White : Color.Gray, 1);

                    _fontRenderer.SetFontSize(14);
                    _fontRenderer.DrawTextCentered($"{k}K", btnX + btnW / 2, selectorY + btnH / 2, Color.White);
                }

                // Filas de columnas para keybinds
                int keyRowsY = selectorY + 50;
                int rowH = 28;
                if (_inputManager.Keybinds.TryGetValue(_bindingKeyCount, out Keys[]? keys))
                {
                    for (int c = 0; c < _bindingKeyCount; c++)
                    {
                        int rowY = keyRowsY + c * (rowH + 6);
                        if (rowY > _game.WindowHeight - 20) break; // Culling por si sale de pantalla

                        _fontRenderer.SetFontSize(14);
                        _fontRenderer.DrawText($"Col {c + 1}:", new Vector2(kX + 20, rowY + 5), Color.White, 1.0f);

                        var bindBtnRect = new Rectangle(kX + 130, rowY, lw - 140, rowH);
                        bool isBindHovered = bindBtnRect.Contains(mouseState.X, mouseState.Y);
                        bool isBindingThis = _isBindingKey && _bindingColumnIndex == c;

                        Color bindBtnColor = isBindingThis ? Color.Yellow * 0.25f : (isBindHovered ? new Color(50, 50, 60) : new Color(30, 30, 40));
                        Color borderCol = isBindingThis ? Color.Yellow : (isBindHovered ? new Color(60, 190, 130) : Color.Gray);
                        _fontRenderer.DrawBox(bindBtnRect, bindBtnColor);
                        _fontRenderer.DrawBoxBorder(bindBtnRect, borderCol, 1);

                        _fontRenderer.SetFontSize(14);
                        string keyText = isBindingThis ? "[ Press... ]" : keys[c].ToString();
                        _fontRenderer.DrawTextCentered(keyText, bindBtnRect.X + bindBtnRect.Width / 2, bindBtnRect.Y + bindBtnRect.Height / 2, isBindingThis ? Color.Yellow : Color.White);
                    }
                }
            }

            // --- 4. DIBUJAR MENÚ FLOTANTE DE SELECTOR DE FORMA SOBREPUESTA (OVERLAY) ---
            OverlaySettingItem? activeOpenSelector = null;
            int activeOpenIndex = -1;
            for (int i = startIndex; i < endIndex; i++)
            {
                if (_settingItems[i].IsSelector && _settingItems[i].IsSelectorOpen)
                {
                    activeOpenSelector = _settingItems[i];
                    activeOpenIndex = i;
                    break;
                }
            }

            if (activeOpenSelector != null && !_showKeybinds)
            {
                int yPos = py + 30 + (activeOpenIndex - _scrollOffset) * ih;
                var dropdownRect = DropdownBounds(activeOpenSelector, lx, lw, yPos);

                // Dibujar caja de fondo del menú flotante con sombra y bordes neón
                _fontRenderer.DrawBox(dropdownRect, new Color(22, 22, 28, 255));
                _fontRenderer.DrawBoxBorder(dropdownRect, new Color(60, 190, 130), 2);

                int firstOption = GetFirstOption(activeOpenSelector, dropdownRect);
                for (int o = firstOption; o < Math.Min(activeOpenSelector.SelectorOptions.Length, firstOption + dropdownRect.Height / OptionHeight); o++)
                {
                    var optRect = new Rectangle(dropdownRect.X, dropdownRect.Y + (o - firstOption) * OptionHeight, dropdownRect.Width, OptionHeight);
                    bool optHovered = optRect.Contains(mouseState.X, mouseState.Y);
                    bool optSelected = o == activeOpenSelector.GetSelectorIndex();

                    if (optHovered)
                    {
                        _fontRenderer.DrawBox(optRect, new Color(60, 190, 130, 50));
                    }
                    else if (optSelected)
                    {
                        _fontRenderer.DrawBox(optRect, new Color(60, 190, 130, 20));
                    }

                    _fontRenderer.SetFontSize(12);
                    Color optColor = optHovered || optSelected ? Color.White : new Color(200, 200, 200);
                    _fontRenderer.DrawTextCentered(FitSelectorText(activeOpenSelector.SelectorOptions[o], optRect.Width - 14), optRect.X + optRect.Width / 2, optRect.Y + optRect.Height / 2, optColor);
                }
            }

            var close = CloseBounds;
            _fontRenderer.DrawBox(close, close.Contains(mouseState.Position) ? new Color(60, 190, 130) : new Color(48, 48, 60));
            _fontRenderer.SetFontSize(14);
            _fontRenderer.DrawTextCentered("Close", close.Center.X, close.Center.Y, close.Contains(mouseState.Position) ? new Color(15, 35, 25) : Color.White);
            spriteBatch.End();
        }

        private string FitSelectorText(string value, int maxWidth)
        {
            if (_fontRenderer.MeasureText(value).X <= maxWidth) return value;
            const string ellipsis = "...";
            while (value.Length > 0 && _fontRenderer.MeasureText(value + ellipsis).X > maxWidth)
                value = value[..^1];
            return value + ellipsis;
        }

        private void DrawSlider(Rectangle bounds, float value, float min, float max, string displayValue, bool highlighted)
        {
            var trackRect = new Rectangle(bounds.X, bounds.Y + bounds.Height / 2 - 2, bounds.Width, 4);
            _fontRenderer.DrawBox(trackRect, new Color(50, 50, 60));

            float percent = Math.Clamp((value - min) / (max - min), 0f, 1f);
            int fillW = (int)(bounds.Width * percent);
            var fillRect = new Rectangle(bounds.X, bounds.Y + bounds.Height / 2 - 2, fillW, 4);
            _fontRenderer.DrawBox(fillRect, new Color(60, 190, 130));

            int knobX = bounds.X + fillW;
            var knobRect = new Rectangle(knobX - 4, bounds.Y + bounds.Height / 2 - 6, 8, 12);
            _fontRenderer.DrawBox(knobRect, Color.White);
            _fontRenderer.DrawBoxBorder(knobRect, highlighted ? new Color(60, 190, 130) : Color.Gray, 1);

            _fontRenderer.SetFontSize(12);
            _fontRenderer.DrawText(displayValue, new Vector2(bounds.X + bounds.Width + 8, bounds.Y + bounds.Height / 2 - 6), Color.White, 1.0f);
        }

        private bool IsKeyPressed(KeyboardState currentState, Keys key)
        {
            return currentState.IsKeyDown(key) && _previousKeyState.IsKeyUp(key);
        }
    }

    /// <summary>
    /// Item de ajuste para el SettingsOverlay.
    /// </summary>
    internal class OverlaySettingItem
    {
        public string Name { get; }
        public Func<string> GetValue { get; }
        public bool IsSlider { get; }
        public float MinSliderValue { get; }
        public float MaxSliderValue { get; }
        public Func<float> GetSliderValue { get; }
        public Action<float> OnSliderChanged { get; }
        public bool IsToggle { get; }
        public Action OnToggle { get; }
        public bool IsHeader { get; }
        public Rectangle? SliderBounds { get; set; }

        // Propiedades de selector dropdown
        public bool IsSelector { get; set; }
        public string[] SelectorOptions { get; set; } = Array.Empty<string>();
        public Func<int> GetSelectorIndex { get; set; } = () => 0;
        public Action<int> OnSelectorChanged { get; set; } = _ => {};
        public bool IsSelectorOpen { get; set; }

        public OverlaySettingItem(
            string name, 
            Func<string> getValue, 
            bool isSlider, 
            float min, 
            float max, 
            Func<float> getSlider, 
            Action<float> onSliderChanged, 
            bool isToggle, 
            Action onToggle,
            bool isHeader)
        {
            Name = name;
            GetValue = getValue;
            IsSlider = isSlider;
            MinSliderValue = min;
            MaxSliderValue = max;
            GetSliderValue = getSlider;
            OnSliderChanged = onSliderChanged;
            IsToggle = isToggle;
            OnToggle = onToggle;
            IsHeader = isHeader;
        }

        public static OverlaySettingItem CreateSlider(string name, float min, float max, Func<float> getSlider, Action<float> onSliderChanged, Func<string> getValue)
        {
            return new OverlaySettingItem(name, getValue, true, min, max, getSlider, onSliderChanged, false, () => {}, false);
        }

        public static OverlaySettingItem CreateToggle(string name, Func<string> getValue, Action onToggle)
        {
            return new OverlaySettingItem(name, getValue, false, 0, 0, () => 0, _ => {}, true, onToggle, false);
        }

        public static OverlaySettingItem CreateHeader(string title)
        {
            return new OverlaySettingItem(title, () => "", false, 0, 0, () => 0, _ => {}, false, () => {}, true);
        }

        public static OverlaySettingItem CreateSelector(string name, string[] options, Func<int> getIndex, Action<int> onChanged)
        {
            OverlaySettingItem? item = null;
            item = new OverlaySettingItem(name, () => {
                int idx = getIndex();
                return idx >= 0 && idx < item!.SelectorOptions.Length ? item.SelectorOptions[idx] : "";
            }, false, 0, 0, () => 0, _ => {}, false, () => {}, false);
            item.IsSelector = true;
            item.SelectorOptions = options;
            item.GetSelectorIndex = getIndex;
            item.OnSelectorChanged = onChanged;
            return item;
        }
    }
}
