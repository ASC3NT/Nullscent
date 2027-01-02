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
using System.Globalization;
using System.IO;
using System.Text;

namespace Nullscent.Screens
{
    /// <summary>
    /// Panel global de configuración deslizable (estilo McOsu / osu!lazer).
    /// Se activa con Ctrl+O y se desliza desde la izquierda.
    /// Bloquea el input de pantallas inferiores cuando está completamente abierto.
    /// </summary>
    public partial class SettingsOverlay
    {
        private static UiPalette Palette => UiPalette.Current;
        private readonly Game1 _game;
        private readonly InputManager _inputManager;
        private readonly TrueTypeFontRenderer _fontRenderer;
        private readonly GameSettings _settings;

        private readonly List<OverlaySettingItem> _settingItems = new();
        private OverlaySettingItem? _skinSelector;
        private OverlaySettingItem? _librarySelector;
        private OverlaySettingItem? _resolutionSelector;
        private OverlaySettingItem? _themeActionsSelector;
        private List<(string Name, string? Path)> _skins = new();
        private readonly List<int> _sections = new();
        private readonly List<int> _visibleIndices = new();
        private readonly Core.Settings.SettingsRegistry _registry = new();
        private readonly HashSet<int> _collapsedHeaders = new();
        private Core.Settings.SettingsSearchResponse? _lastSearchResponse;
        private bool _showGuidedDiscovery;
        private int _focusedSettingIndex = -1;
        private int _tooltipCandidateIndex = -1;
        private double _tooltipHoverSeconds;
        private const double TooltipDelaySeconds = 0.16;
        private int _cachedTooltipIndex = -1;
        private int _cachedTooltipWidth = -1;
        private string? _cachedTooltipReasonKey;
        private readonly List<string> _cachedTooltipDescLines = new(4);
        private readonly List<string> _cachedTooltipClarifLines = new(4);
        private readonly List<string> _cachedTooltipReasonLines = new(3);
        private int _jumpedSection = -1;
        private string _searchQuery = string.Empty;
        private double _caretTimer;
        private bool _textInputSubscribed;
        private static int RowHeight => UiTheme.Current.Metrics.SettingsRow;
        private const int FirstRow = UiMetrics.FirstRow;
        internal const int SidebarWidth = 52;
        internal const int ContentLeftPadding = SidebarWidth + 16;
        internal static int VisibleRows(int height) => Math.Max(1, (height - FirstRow - 18) / RowHeight);

        internal static Rectangle SidebarBounds(int left, int height) =>
            new(left, 0, SidebarWidth, height);

        internal static Rectangle SearchBounds(int left) =>
            new(left + ContentLeftPadding, 62, (int)PANEL_WIDTH - ContentLeftPadding - 110, 30);

        internal static Rectangle GuidedButtonBounds(int left)
        {
            var s = SearchBounds(left);
            return new Rectangle(s.Right + 6, s.Y, 88, s.Height);
        }

        internal static Rectangle SearchClearBounds(Rectangle searchRect) =>
            new(searchRect.Right - 26, searchRect.Y + 3, 22, searchRect.Height - 6);

        internal static Rectangle SectionBounds(int left, int height, int index, int count)
        {
            if (count <= 0) return Rectangle.Empty;
            const int topStart = 76;
            const int bottomMargin = 16;
            const int idealSize = 40;
            const int idealGap = 8;
            int available = Math.Max(count * 24, height - topStart - bottomMargin);
            int step = Math.Min(idealSize + idealGap, available / count);
            int size = Math.Clamp(step - 6, 22, idealSize);
            int x = left + (SidebarWidth - size) / 2;
            int y = topStart + index * step;
            return new Rectangle(x, y, size, size);
        }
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
        private const int OptionHeight = UiDropdown.OptionHeight;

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
        private void AddSection(string title, string? tabLabel = null) => _settingItems.Add(OverlaySettingItem.CreateHeader(title, tabLabel));
        private void AddToggle(string name, Func<bool> read, Action<bool> write) => _settingItems.Add(OverlaySettingItem.CreateToggle(name, read, () => write(!read())));
        private void AddSlider(string name, float min, float max, Func<float> read, Action<float> write, Func<float, string> format, bool persistsInSettings = true) =>
            _settingItems.Add(OverlaySettingItem.CreateSlider(name, min, max, read, write, () => format(read()), persistsInSettings));
        private void AddSelector(string name, string[] options, Func<int> read, Action<int> write) => _settingItems.Add(OverlaySettingItem.CreateSelector(name, options, read, write));

        public void Initialize()
        {
            Console.WriteLine("[SettingsOverlay] Initializing global settings panel...");

            _settingItems.Clear();
            RefreshSkinSelector();

            AddLibrarySettings();
            AddDisplaySettings();
            AddAppearanceSettings();
            AddSkinSettings();
            AddControlsSettings();
            AddGameplaySettings();
            AddPracticeSettings();
            AddHudSettings();
            AddAudioSettings();
            AddIntegrationsSettings();
            _sections.Clear();
            _registry.Clear();
            var currentCategory = Core.Settings.SettingCategoryId.Library;
            for (int i = 0; i < _settingItems.Count; i++)
            {
                var item = _settingItems[i];
                if (item.IsHeader)
                {
                    _sections.Add(i);
                    currentCategory = ResolveCategoryFromHeader(item.Name);
                }
                string stableId = $"{currentCategory.ToString().ToLowerInvariant()}.{Core.Settings.SettingsRegistry.Normalize(item.Name).Replace(' ', '_')}";
                var kind = item.IsHeader ? Core.Settings.SettingControlKind.Header
                    : item.IsSlider ? Core.Settings.SettingControlKind.Slider
                    : item.IsSelector ? Core.Settings.SettingControlKind.Selector
                    : Core.Settings.SettingControlKind.Toggle;
                var apply = item.Name.Contains("Backend", StringComparison.OrdinalIgnoreCase)
                    ? Core.Settings.SettingApplyBehavior.RestartRequired
                    : Core.Settings.SettingApplyBehavior.Immediate;
                string kw = Core.Settings.SettingsRegistry.InferDefaultKeywords(item.Name, currentCategory, item.TabLabel ?? "");
                var semantic = item.IsHeader ? null : Core.Settings.SettingsIntentEngine.BuildSemanticProfile(item.Name, currentCategory);
                string desc = semantic?.SimpleDescription ?? Core.Settings.SettingsRegistry.InferDescription(item.Name, currentCategory);
                _registry.Register(new Core.Settings.SettingDescriptor(
                    Id: stableId,
                    DisplayName: item.Name,
                    Category: currentCategory,
                    Subcategory: item.TabLabel ?? "",
                    ControlKind: kind,
                    ApplyBehavior: apply,
                    ItemIndex: i,
                    Description: desc,
                    Keywords: kw,
                    CanFavorite: !item.IsHeader,
                    Semantic: semantic));
            }
            RebuildVisibleIndices();
            if (!_textInputSubscribed)
            {
                _game.Window.TextInput += OnTextInput;
                _textInputSubscribed = true;
            }
            _bindingKeyCount = _inputManager.ActiveKeyCount;
            _previousKeyState = Keyboard.GetState();
            _prevMouseState = _game.GetUiMouseState();
            _hoverProgressArray = new float[_settingItems.Count];
        }

        private void OnTextInput(object? sender, TextInputEventArgs e)
        {
            if (!IsOpen || _showKeybinds || _isBindingKey || !_game.IsActive)
                return;

            var kb = Keyboard.GetState();
            if (kb.IsKeyDown(Keys.LeftControl) || kb.IsKeyDown(Keys.RightControl) ||
                kb.IsKeyDown(Keys.LeftAlt) || kb.IsKeyDown(Keys.RightAlt))
                return;

            if (e.Character == '\b')
            {
                if (_searchQuery.Length > 0)
                {
                    _searchQuery = _searchQuery[..^1];
                    ApplySearchFilter();
                }
                return;
            }

            if (char.IsControl(e.Character) || _searchQuery.Length >= 48)
                return;

            _searchQuery += e.Character;
            ApplySearchFilter();
        }

        private void ApplySearchFilter()
        {
            FinishDrag();
            foreach (var item in _settingItems)
                item.IsSelectorOpen = false;
            _jumpedSection = -1;
            _scrollOffset = 0;
            RebuildVisibleIndices();
        }

        private void ClearSearch()
        {
            if (_searchQuery.Length == 0) return;
            _searchQuery = string.Empty;
            ApplySearchFilter();
        }

        private static Core.Settings.SettingCategoryId ResolveCategoryFromHeader(string headerName)
        {
            string n = Core.Settings.SettingsRegistry.Normalize(headerName);
            if (n.Contains("biblioteca")) return Core.Settings.SettingCategoryId.Library;
            if (n.Contains("pantalla")) return Core.Settings.SettingCategoryId.Display;
            if (n.Contains("apariencia")) return Core.Settings.SettingCategoryId.Appearance;
            if (n.Contains("skin")) return Core.Settings.SettingCategoryId.Skin;
            if (n.Contains("control")) return Core.Settings.SettingCategoryId.Controls;
            if (n.Contains("practica")) return Core.Settings.SettingCategoryId.Practice;
            if (n.Contains("hud")) return Core.Settings.SettingCategoryId.Hud;
            if (n.Contains("audio")) return Core.Settings.SettingCategoryId.Audio;
            if (n.Contains("integracion")) return Core.Settings.SettingCategoryId.Integrations;
            return Core.Settings.SettingCategoryId.Gameplay;
        }

        private void RebuildVisibleIndices()
        {
            _visibleIndices.Clear();
            if (_registry.Count == _settingItems.Count && _registry.Count > 0)
            {
                _lastSearchResponse = _registry.Search(
                    _searchQuery, _sections, _collapsedHeaders,
                    _settings.FavoriteSettingIds, _settings.RecentSettingIds);
                _visibleIndices.AddRange(_lastSearchResponse.VisibleIndices);
            }
            else
            {
                _lastSearchResponse = null;
                _visibleIndices.AddRange(FilterItemIndices(_settingItems, _searchQuery));
            }
            if (_searchQuery.Length > 0)
                _showGuidedDiscovery = false;
        }

        internal static List<int> FilterItemIndices(IReadOnlyList<OverlaySettingItem> items, string query)
        {
            var result = new List<int>(items.Count);
            string normalizedQuery = NormalizeSearchText(query);
            if (string.IsNullOrEmpty(normalizedQuery))
            {
                for (int i = 0; i < items.Count; i++)
                    result.Add(i);
                return result;
            }

            string[] tokens = normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int currentHeaderIndex = -1;
            string currentHeaderNorm = string.Empty;
            bool headerAdded = false;

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.IsHeader)
                {
                    currentHeaderIndex = i;
                    currentHeaderNorm = NormalizeSearchText(item.Name + " " + (item.TabLabel ?? ""));
                    headerAdded = false;
                    continue;
                }

                string itemNorm = NormalizeSearchText(item.Name);
                bool allMatch = true;
                for (int t = 0; t < tokens.Length; t++)
                {
                    if (!itemNorm.Contains(tokens[t], StringComparison.Ordinal) &&
                        !currentHeaderNorm.Contains(tokens[t], StringComparison.Ordinal))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                {
                    if (currentHeaderIndex >= 0 && !headerAdded)
                    {
                        result.Add(currentHeaderIndex);
                        headerAdded = true;
                    }
                    result.Add(i);
                }
            }

            return result;
        }

        internal static string NormalizeSearchText(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            string decomposed = value.Trim().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (char ch in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        public void Toggle()
        {
            if (IsOpen)
            {
                Close();
                return;
            }

            IsOpen = true;
            _game.HitSoundPlayer?.PlayInterfaceSfx("menuclick");
            _dismissalPending = false;
            _bindingKeyCount = _inputManager.ActiveKeyCount;
            _previousKeyState = Keyboard.GetState();
            _prevMouseState = _game.GetUiMouseState();
        }

        private Rectangle CloseBounds => new((int)_currentX + (int)PANEL_WIDTH - 78, 18, 62, 26);

        private void Close()
        {
            FinishDrag();
            if (_game.ThemeManager.CancelPreview())
                _game.Notify("Vista previa de tema cancelada.");
            IsOpen = false;
            if (!_game.IsHudEditorOpen)
                _game.HitSoundPlayer?.PlayInterfaceSfx("menuback");
            _showKeybinds = false;
            _isBindingKey = false;
            _searchQuery = string.Empty;
            RebuildVisibleIndices();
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
            float fraction = UiSlider.Fraction(bounds, mouseX);
            if (fraction == _lastDragFraction) return;
            _lastDragFraction = fraction;
            item.OnSliderChanged(item.MinSliderValue + fraction * (item.MaxSliderValue - item.MinSliderValue));
            if (item.PersistsInSettings)
                _dragChanged = true;
        }

        private Rectangle DropdownBounds(OverlaySettingItem item, int listX, int listWidth, int rowY)
        {
            bool wide = item == _skinSelector || item == _librarySelector || item == _themeActionsSelector;
            int selW = Math.Min(200, Math.Max(140, listWidth - 180));
            var anchor = new Rectangle(wide ? listX : listX + listWidth - selW - 8, rowY + 1, wide ? listWidth : selW, 22);
            return UiDropdown.Bounds(anchor, _game.WindowHeight, item.SelectorOptions.Length);
        }

        private int GetFirstOption(OverlaySettingItem item, Rectangle bounds) =>
            Math.Clamp(_dropdownOffset, 0, Math.Max(0, item.SelectorOptions.Length - bounds.Height / OptionHeight));

        public void Update(GameTime gameTime) =>
            UpdateInput((float)gameTime.ElapsedGameTime.TotalSeconds, Keyboard.GetState(), _game.GetUiMouseState(), _game.IsActive);

        internal void UpdateInput(float dt, KeyboardState currentKeyState, MouseState currentMouseState, bool isActive)
        {

            float targetX = IsOpen ? 0f : -PANEL_WIDTH - 20f;
            _currentX = MathHelper.Lerp(_currentX, targetX, UiTheme.Current.Motion.Blend(UiMotion.Panel, dt));

            if (!isActive)
            {
                FinishDrag();
                _previousKeyState = currentKeyState;
                _prevMouseState = currentMouseState;
                return;
            }

            bool clicked = UiInputRouter.Pressed(_prevMouseState, currentMouseState);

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
                else if (_searchQuery.Length > 0)
                    ClearSearch();
                else
                    Close();
                _previousKeyState = currentKeyState;
                return;
            }

            // Ctrl+Backspace limpia el buscador de una vez
            if (!_isBindingKey && !_showKeybinds && _searchQuery.Length > 0 &&
                (currentKeyState.IsKeyDown(Keys.LeftControl) || currentKeyState.IsKeyDown(Keys.RightControl)) &&
                IsKeyPressed(currentKeyState, Keys.Back))
            {
                ClearSearch();
                _previousKeyState = currentKeyState;
                _prevMouseState = currentMouseState;
                return;
            }

            _caretTimer += dt;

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

            int ih = RowHeight;
            int maxVisibleItems = VisibleRows(_game.WindowHeight);

            int lx = (int)_currentX + ContentLeftPadding;
            int lw = (int)PANEL_WIDTH - ContentLeftPadding - 16;

            int visibleCount = _visibleIndices.Count;
            _scrollOffset = Math.Clamp(_jumpedSection >= 0 && _searchQuery.Length == 0 ? _jumpedSection : _scrollOffset,
                0, Math.Max(0, visibleCount - maxVisibleItems));

            // Si el mapper de keybinds está visible en pantalla, el scroll y hover normal se desactiva
            if (!_showKeybinds)
            {
                // Actualizar transiciones de hover normales
                if (_hoverProgressArray.Length != _settingItems.Count)
                {
                    _hoverProgressArray = new float[_settingItems.Count];
                }

                float hoverBlend = UiTheme.Current.Motion.Blend(10, dt);
                for (int idx = 0; idx < _settingItems.Count; idx++)
                {
                    if (_settingItems[idx].IsHeader) continue;
                    bool active = _settingItems[idx].IsSelectorOpen || idx == _draggingIndex;
                    if (!active)
                    {
                        int visPos = _visibleIndices.IndexOf(idx);
                        if (visPos >= _scrollOffset && visPos < _scrollOffset + maxVisibleItems)
                        {
                            int yPos = FirstRow + (visPos - _scrollOffset) * ih;
                            var itemRect = new Rectangle(lx, yPos - 5, lw, ih - 6);
                            if (itemRect.Contains(currentMouseState.X, currentMouseState.Y))
                                active = true;
                        }
                    }

                    float target = active ? 1.0f : 0.0f;
                    _hoverProgressArray[idx] = MathHelper.Lerp(_hoverProgressArray[idx], target, hoverBlend);
                }

                int wheelDelta = currentMouseState.ScrollWheelValue - _prevMouseState.ScrollWheelValue;
                if (_draggingIndex < 0 && wheelDelta != 0)
                {
                    int direction = -Math.Sign(wheelDelta);
                    int openVisPos = -1;
                    for (int v = _scrollOffset; v < Math.Min(_scrollOffset + maxVisibleItems, visibleCount); v++)
                    {
                        if (_settingItems[_visibleIndices[v]].IsSelectorOpen)
                        {
                            openVisPos = v;
                            break;
                        }
                    }

                    if (openVisPos >= 0)
                    {
                        var selector = _settingItems[_visibleIndices[openVisPos]];
                        var bounds = DropdownBounds(selector, lx, lw, FirstRow + (openVisPos - _scrollOffset) * ih);
                        _dropdownOffset = Math.Clamp(_dropdownOffset + direction, 0,
                            Math.Max(0, selector.SelectorOptions.Length - bounds.Height / OptionHeight));
                    }
                    else
                    {
                        _jumpedSection = -1;
                        _scrollOffset = Math.Clamp(_scrollOffset + direction, 0, Math.Max(0, visibleCount - maxVisibleItems));
                    }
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
                var guidedBtn = GuidedButtonBounds((int)_currentX);
                if (guidedBtn.Contains(currentMouseState.Position))
                {
                    _showKeybinds = false;
                    _showGuidedDiscovery = !_showGuidedDiscovery;
                    _previousKeyState = currentKeyState;
                    _prevMouseState = currentMouseState;
                    return;
                }

                if (_showGuidedDiscovery && !_showKeybinds)
                {
                    int gx = (int)_currentX + ContentLeftPadding;
                    int gw = (int)PANEL_WIDTH - ContentLeftPadding - 16;
                    var favChip = new Rectangle(gx, FirstRow + 28, (gw - 8) / 2, 26);
                    var recChip = new Rectangle(favChip.Right + 8, FirstRow + 28, gw - favChip.Width - 8, 26);
                    if (favChip.Contains(currentMouseState.Position))
                    {
                        _searchQuery = "@fav";
                        ApplySearchFilter();
                        _previousKeyState = currentKeyState;
                        _prevMouseState = currentMouseState;
                        return;
                    }
                    if (recChip.Contains(currentMouseState.Position))
                    {
                        _searchQuery = "@recent";
                        ApplySearchFilter();
                        _previousKeyState = currentKeyState;
                        _prevMouseState = currentMouseState;
                        return;
                    }

                    var goals = Core.Settings.SettingsIntentEngine.GuidedGoals;
                    for (int g = 0; g < goals.Length; g++)
                    {
                        var gRect = new Rectangle(gx, FirstRow + 66 + g * 38, gw, 32);
                        if (gRect.Contains(currentMouseState.Position))
                        {
                            _searchQuery = goals[g].Query;
                            ApplySearchFilter();
                            _previousKeyState = currentKeyState;
                            _prevMouseState = currentMouseState;
                            return;
                        }
                    }
                }

                // Barra lateral vertical de íconos (disponible incluso desde Keybinds para saltar directo a cualquier sección)
                for (int section = 0; section < _sections.Count; section++)
                {
                    if (!SectionBounds((int)_currentX, _game.WindowHeight, section, _sections.Count).Contains(currentMouseState.Position))
                        continue;
                    _showKeybinds = false;
                    _isBindingKey = false;
                    if (_searchQuery.Length > 0)
                        ClearSearch();
                    _jumpedSection = _sections[section];
                    if (_collapsedHeaders.Remove(_jumpedSection))
                        RebuildVisibleIndices();
                    int visTarget = _visibleIndices.IndexOf(_jumpedSection);
                    if (visTarget < 0) visTarget = 0;
                    _scrollOffset = Math.Min(visTarget, Math.Max(0, _visibleIndices.Count - maxVisibleItems));
                    _previousKeyState = currentKeyState;
                    _prevMouseState = currentMouseState;
                    return;
                }

                if (_showKeybinds)
                {
                    // === Clics en el Sub-Panel de Keybinds Mapper ===
                    int kX = lx;
                    int kY = FirstRow;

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
                    var searchRect = SearchBounds((int)_currentX);
                    if (_searchQuery.Length > 0 && SearchClearBounds(searchRect).Contains(currentMouseState.Position))
                    {
                        ClearSearch();
                        _previousKeyState = currentKeyState;
                        _prevMouseState = currentMouseState;
                        return;
                    }

                    // 1. Comprobar si hay algún selector abierto
                    OverlaySettingItem? openSelector = null;
                    int openSelectorVisPos = -1;
                    for (int v = 0; v < _visibleIndices.Count; v++)
                    {
                        var candidate = _settingItems[_visibleIndices[v]];
                        if (candidate.IsSelector && candidate.IsSelectorOpen)
                        {
                            openSelector = candidate;
                            openSelectorVisPos = v;
                            break;
                        }
                    }

                    if (openSelector != null)
                    {
                        int yPos = FirstRow + (openSelectorVisPos - _scrollOffset) * ih;
                        var dropdownRect = DropdownBounds(openSelector, lx, lw, yPos);
                        if (dropdownRect.Contains(currentMouseState.Position))
                        {
                            int firstOption = GetFirstOption(openSelector, dropdownRect);
                            int clickedOption = UiDropdown.Hit(dropdownRect, currentMouseState.Position, firstOption);
                            openSelector.OnSelectorChanged?.Invoke(clickedOption);
                        }
                        openSelector.IsSelectorOpen = false;
                        _previousKeyState = currentKeyState;
                        _prevMouseState = currentMouseState;
                        return;
                    }

                    // 2. Clics normales en items visibles
                    int startVis = _scrollOffset;
                    int endVis = Math.Min(_scrollOffset + maxVisibleItems, _visibleIndices.Count);

                    for (int v = startVis; v < endVis; v++)
                    {
                        int itemIndex = _visibleIndices[v];
                        var item = _settingItems[itemIndex];

                        int yPos = FirstRow + (v - _scrollOffset) * ih;
                        var itemRect = new Rectangle(lx, yPos - 5, lw, ih - 6);

                        if (item.IsHeader)
                        {
                            if (itemRect.Contains(currentMouseState.X, currentMouseState.Y) && string.IsNullOrEmpty(_searchQuery))
                            {
                                if (!_collapsedHeaders.Add(itemIndex))
                                    _collapsedHeaders.Remove(itemIndex);
                                RebuildVisibleIndices();
                                _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, _visibleIndices.Count - maxVisibleItems));
                                _previousKeyState = currentKeyState;
                                _prevMouseState = currentMouseState;
                                return;
                            }
                            continue;
                        }

                        if (itemRect.Contains(currentMouseState.X, currentMouseState.Y))
                        {
                            if (_registry.TryGetByItemIndex(itemIndex, out var interactedDesc) && interactedDesc != null && interactedDesc.CanFavorite)
                                Core.Settings.SettingsDiscoveryStore.RecordRecent(_settings.RecentSettingIds, interactedDesc.Id);
                            if (item.IsSlider)
                            {
                                var sliderRect = new Rectangle(lx + lw - 166, yPos + 6, 108, 16);
                                item.SliderBounds = sliderRect;
                                if (sliderRect.Contains(currentMouseState.Position))
                                {
                                    _draggingIndex = itemIndex;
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
                                _dropdownOffset = Math.Max(0, item.GetSelectorIndex() -
                                    DropdownBounds(item, lx, lw, yPos).Height / OptionHeight / 2);
                            }
                            break;
                        }
                    }
                }
            }

            // Navegación por teclado para accesibilidad de tooltips (Arriba / Abajo)
            if (!_showKeybinds && !_isBindingKey && !_showGuidedDiscovery && _visibleIndices.Count > 0)
            {
                bool upPressed = IsKeyPressed(currentKeyState, Keys.Up);
                bool downPressed = IsKeyPressed(currentKeyState, Keys.Down);
                if (upPressed || downPressed)
                {
                    int curVis = _focusedSettingIndex >= 0 ? _visibleIndices.IndexOf(_focusedSettingIndex) : -1;
                    int dir = downPressed ? 1 : -1;
                    int nextVis = curVis < 0 ? (downPressed ? 0 : _visibleIndices.Count - 1) : curVis + dir;
                    while (nextVis >= 0 && nextVis < _visibleIndices.Count && _settingItems[_visibleIndices[nextVis]].IsHeader)
                        nextVis += dir;
                    if (nextVis >= 0 && nextVis < _visibleIndices.Count)
                    {
                        _focusedSettingIndex = _visibleIndices[nextVis];
                        _tooltipCandidateIndex = _focusedSettingIndex;
                        _tooltipHoverSeconds = TooltipDelaySeconds;
                        if (nextVis < _scrollOffset) _scrollOffset = nextVis;
                        else if (nextVis >= _scrollOffset + maxVisibleItems) _scrollOffset = nextVis - maxVisibleItems + 1;
                    }
                }
            }

            // Clic derecho sobre cualquier ajuste: marcar/quitar Favorito
            bool rightClicked = currentMouseState.RightButton == ButtonState.Pressed && _prevMouseState.RightButton == ButtonState.Released;
            if (rightClicked && !_showKeybinds && !_showGuidedDiscovery)
            {
                int startVisR = _scrollOffset;
                int endVisR = Math.Min(_scrollOffset + maxVisibleItems, _visibleIndices.Count);
                for (int v = startVisR; v < endVisR; v++)
                {
                    int idx = _visibleIndices[v];
                    if (_settingItems[idx].IsHeader) continue;
                    int yPos = FirstRow + (v - _scrollOffset) * ih;
                    var rowR = new Rectangle(lx, yPos - 5, lw, ih - 6);
                    if (rowR.Contains(currentMouseState.Position) && _registry.TryGetByItemIndex(idx, out var descR) && descR != null && descR.CanFavorite)
                    {
                        bool added = Core.Settings.SettingsDiscoveryStore.ToggleFavorite(_settings.FavoriteSettingIds, descR.Id);
                        _settings.Save();
                        _game.Notify(added ? $"Añadido a favoritos: {descR.DisplayName}" : $"Quitado de favoritos: {descR.DisplayName}");
                        break;
                    }
                }
            }

            _previousKeyState = currentKeyState;
            _prevMouseState = currentMouseState;
        }

        public void Draw(GameTime gameTime)
        {
            if (!IsVisible) return;

            var ui = _game.Ui;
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

            // 1. Dibujar Contenedor del Panel + Barra Lateral Vertical Izquierda
            var panelRect = new Rectangle((int)_currentX, 0, (int)PANEL_WIDTH, _game.WindowHeight);
            _fontRenderer.DrawBox(panelRect, Palette.Dialog); // Panel oscuro con alta opacidad

            var sidebarRect = SidebarBounds((int)_currentX, _game.WindowHeight);
            _fontRenderer.DrawBox(sidebarRect, Palette.Panel);
            _fontRenderer.DrawBox(new Rectangle(sidebarRect.Right - 1, 0, 1, _game.WindowHeight), Palette.Outline * 0.65f);

            // Línea de borde derecho con color de acento del tema
            var borderRect = new Rectangle((int)(_currentX + PANEL_WIDTH - 2), 0, 2, _game.WindowHeight);
            _fontRenderer.DrawBox(borderRect, Palette.Accent);

            // Sombra a la derecha
            for (int i = 0; i < 15; i++)
            {
                var shadowLine = new Rectangle((int)(_currentX + PANEL_WIDTH + i), 0, 1, _game.WindowHeight);
                _fontRenderer.DrawBox(shadowLine, Color.Black * (0.18f * (1.0f - (i / 15f))));
            }

            int ih = RowHeight;
            int maxVisibleItems = VisibleRows(_game.WindowHeight);

            int lx = (int)_currentX + ContentLeftPadding;
            int lw = (int)PANEL_WIDTH - ContentLeftPadding - 16;

            // Título de Configuración
            ui.Use(UiType.Page);
            if (!_showKeybinds) _fontRenderer.DrawText("AJUSTES", new Vector2(lx + 4, 18), Palette.AccentText, 1.0f);

            // Barra de búsqueda en tiempo real (estilo osu!stable / osu!lazer)
            if (!_showKeybinds)
            {
                var searchRect = SearchBounds((int)_currentX);
                bool hasSearch = _searchQuery.Length > 0;
                bool searchHovered = searchRect.Contains(mouseState.Position);
                _fontRenderer.DrawBox(searchRect, hasSearch ? Palette.Panel : Palette.Control);
                _fontRenderer.DrawBoxBorder(searchRect, hasSearch || searchHovered ? Palette.Accent : Palette.Outline, 1);

                DrawSearchIcon(new Rectangle(searchRect.X + 8, searchRect.Y + 7, 16, 16),
                    hasSearch ? Palette.AccentText : Palette.Secondary);

                ui.Use(UiType.Label);
                int textLeft = searchRect.X + 30;
                int textMaxW = searchRect.Width - (hasSearch ? 62 : 38);
                if (hasSearch)
                {
                    bool caretOn = ((int)(_caretTimer * 2.0) & 1) == 0;
                    string display = FitSelectorText(_searchQuery, textMaxW);
                    _fontRenderer.DrawText(caretOn ? display + "|" : display, new Vector2(textLeft, searchRect.Y + 6), Palette.Text);

                    var clearRect = SearchClearBounds(searchRect);
                    bool clearHovered = clearRect.Contains(mouseState.Position);
                    _fontRenderer.DrawBox(clearRect, clearHovered ? Palette.Hover : Palette.Control);
                    _fontRenderer.DrawTextCentered("×", clearRect.Center.X, clearRect.Center.Y, clearHovered ? Palette.AccentText : Palette.Secondary);
                }
                else
                {
                    _fontRenderer.DrawText(FitSelectorText("Buscar ajuste… (escribe para filtrar)", textMaxW),
                        new Vector2(textLeft, searchRect.Y + 6), Palette.Secondary * 0.8f);
                }
            }

            // Botón de descubrimiento guiado ("¿Qué quieres hacer?")
            if (!_showKeybinds)
            {
                var guidedBtn = GuidedButtonBounds((int)_currentX);
                bool gHov = guidedBtn.Contains(mouseState.Position);
                _fontRenderer.DrawBox(guidedBtn, _showGuidedDiscovery ? Palette.Accent : (gHov ? Palette.Hover : Palette.Control));
                _fontRenderer.DrawBoxBorder(guidedBtn, _showGuidedDiscovery || gHov ? Palette.Accent : Palette.Outline * 0.6f, 1);
                ui.Use(UiType.Label);
                _fontRenderer.DrawTextCentered(_showGuidedDiscovery ? "Volver" : "Ayuda ?",
                    guidedBtn.Center.X, guidedBtn.Center.Y, _showGuidedDiscovery ? Palette.OnAccent : Palette.AccentText);
            }

            // --- 2. RENDERIZAR AJUSTES ESTÁNDAR (FILTRADOS O COMPLETOS) O DESCUBRIMIENTO GUIADO ---
            int startVis = _scrollOffset;
            int endVis = Math.Min(_scrollOffset + maxVisibleItems, _visibleIndices.Count);
            int hoveredSettingIndex = -1;
            Rectangle hoveredSettingRect = Rectangle.Empty;

            if (!_showKeybinds && _showGuidedDiscovery)
            {
                ui.Use(UiType.Section);
                _fontRenderer.DrawText("¿Qué quieres hacer?", new Vector2(lx, FirstRow), Palette.AccentText, 1.0f);

                var favChip = new Rectangle(lx, FirstRow + 28, (lw - 8) / 2, 26);
                var recChip = new Rectangle(favChip.Right + 8, FirstRow + 28, lw - favChip.Width - 8, 26);
                bool fHov = favChip.Contains(mouseState.Position);
                bool rHov = recChip.Contains(mouseState.Position);
                _fontRenderer.DrawBox(favChip, fHov ? Palette.Hover : Palette.Control);
                _fontRenderer.DrawBoxBorder(favChip, fHov ? Palette.Accent : Palette.Outline * 0.5f, 1);
                _fontRenderer.DrawBox(recChip, rHov ? Palette.Hover : Palette.Control);
                _fontRenderer.DrawBoxBorder(recChip, rHov ? Palette.Accent : Palette.Outline * 0.5f, 1);
                ui.Use(UiType.Label);
                _fontRenderer.DrawTextCentered($"★ Favoritos ({_settings.FavoriteSettingIds.Count})", favChip.Center.X, favChip.Center.Y, Palette.AccentText);
                _fontRenderer.DrawTextCentered($"Recientes ({_settings.RecentSettingIds.Count})", recChip.Center.X, recChip.Center.Y, Palette.Text);

                var goals = Core.Settings.SettingsIntentEngine.GuidedGoals;
                for (int g = 0; g < goals.Length; g++)
                {
                    var gRect = new Rectangle(lx, FirstRow + 66 + g * 38, lw, 32);
                    if (gRect.Bottom > _game.WindowHeight - 14) break;
                    bool gh = gRect.Contains(mouseState.Position);
                    _fontRenderer.DrawBox(gRect, gh ? Palette.Hover : Palette.Panel);
                    _fontRenderer.DrawBox(new Rectangle(gRect.X, gRect.Y, 3, gRect.Height), gh ? Palette.Accent : Palette.Accent * 0.45f);
                    _fontRenderer.DrawBoxBorder(gRect, gh ? Palette.Accent : Palette.Outline * 0.35f, 1);
                    ui.Use(UiType.Label);
                    _fontRenderer.DrawText(goals[g].Label, new Vector2(gRect.X + 10, gRect.Y + 3), Palette.Text, 1.0f);
                    ui.Use(UiType.Micro);
                    _fontRenderer.DrawText(FitSelectorText(goals[g].Hint, gRect.Width - 18), new Vector2(gRect.X + 10, gRect.Y + 18), Palette.Secondary, 1.0f);
                }
            }
            else if (!_showKeybinds && _visibleIndices.Count == 0 && _searchQuery.Length > 0)
            {
                ui.Use(UiType.Body);
                _fontRenderer.DrawTextCentered(FitSelectorText($"No encontramos ajustes para «{_searchQuery}»", lw - 20),
                    lx + lw / 2, FirstRow + 44, Palette.Secondary);
                ui.Use(UiType.Label);
                string sug = _lastSearchResponse != null && _lastSearchResponse.DidYouMeanSuggestions.Count > 0
                    ? "Prueba con: " + string.Join(", ", _lastSearchResponse.DidYouMeanSuggestions)
                    : "Pulsa 'Ayuda ?' arriba para explorar por objetivos cotidianos";
                _fontRenderer.DrawTextCentered(FitSelectorText(sug, lw - 20),
                    lx + lw / 2, FirstRow + 74, Palette.AccentText);
                _fontRenderer.DrawTextCentered("Pulsa Esc o × para limpiar la búsqueda",
                    lx + lw / 2, FirstRow + 100, Palette.Secondary * 0.75f);
            }

            for (int v = startVis; !_showKeybinds && !_showGuidedDiscovery && v < endVis; v++)
            {
                int i = _visibleIndices[v];
                var item = _settingItems[i];
                int yPos = FirstRow + (v - _scrollOffset) * ih;

                if (item.IsHeader)
                {
                    bool collapsed = _collapsedHeaders.Contains(i) && string.IsNullOrEmpty(_searchQuery);
                    _fontRenderer.DrawBox(new Rectangle(lx, yPos - 5, lw, ih - 6), Palette.Panel);
                    _fontRenderer.DrawBox(new Rectangle(lx, yPos - 5, 3, ih - 6), Palette.Accent * 0.6f);
                    ui.Use(UiType.Section);
                    _fontRenderer.DrawText(item.Name, new Vector2(lx + 10, yPos + 4), Palette.AccentText, 1.0f);
                    if (string.IsNullOrEmpty(_searchQuery))
                    {
                        ui.Use(UiType.Label);
                        _fontRenderer.DrawTextRight(collapsed ? "[+]" : "[−]", lx + lw - 10, yPos + 5, Palette.Secondary);
                    }
                    // Línea decorativa
                    var lineRect = new Rectangle(lx + 10, yPos + 22, lw - 20, 1);
                    _fontRenderer.DrawBox(lineRect, Palette.Text * 0.08f);
                    continue;
                }

                float progress = i < _hoverProgressArray.Length ? _hoverProgressArray[i] : 0.0f;
                var itemRect = new Rectangle(lx, yPos - 5, lw, ih - 6);
                if (itemRect.Contains(mouseState.Position))
                {
                    hoveredSettingIndex = i;
                    hoveredSettingRect = itemRect;
                }

                // Animación hover
                if (progress > 0.01f)
                {
                    _fontRenderer.DrawBox(itemRect, Color.Lerp(Palette.Dialog, Palette.Hover, progress));
                    _fontRenderer.DrawBoxBorder(itemRect, Palette.Accent * progress, 1);
                }

                // Fila informativa de solo lectura (sin control interactivo)
                if (!item.IsSlider && !item.IsToggle && !item.IsSelector)
                {
                    string infoText = item.GetValue();
                    bool isWarning = infoText.StartsWith("Aviso:", StringComparison.OrdinalIgnoreCase);
                    ui.Use(UiType.Micro);
                    _fontRenderer.DrawText(
                        FitSelectorText(infoText, lw - 20),
                        new Vector2(lx + 10, yPos + 3),
                        isWarning ? Palette.Warning : Palette.Secondary,
                        1.0f);
                    continue;
                }

                // Nombre (reparto optimizado para evitar truncamientos "...")
                int selW = Math.Min(164, Math.Max(126, lw - 230));
                ui.Use(UiType.Label);
                Color textColor = Color.Lerp(Palette.Secondary, Palette.Text, progress);
                _fontRenderer.DrawText(FitSelectorText(item.Name, item.IsSelector ? lw - selW - 22 : item.IsSlider ? lw - 180 : lw - 150),
                    new Vector2(lx + 10, yPos + 2), textColor, 1.0f);

                if (item.IsSlider)
                {
                    var sliderRect = new Rectangle(lx + lw - 166, yPos + 6, 108, 16);
                    item.SliderBounds = sliderRect;
                    UiSlider.Draw(ui, sliderRect, item.GetSliderValue(), item.MinSliderValue, item.MaxSliderValue, item.GetValue(), progress > 0.5f);
                }
                else if (item.IsToggle)
                {
                    var toggleRect = new Rectangle(lx + lw - 134, yPos + 1, 122, 22);
                    UiToggle.Draw(ui, toggleRect, item.GetValue(), item.ToggleEnabled());
                }
                else if (item.IsSelector)
                {
                    var selectorRect = new Rectangle(lx + lw - selW - 8, yPos + 1, selW, 22);
                    Color selectorColor = item.IsSelectorOpen ? Palette.Hover : Palette.Control;
                    _fontRenderer.DrawBox(selectorRect, selectorColor);
                    _fontRenderer.DrawBoxBorder(selectorRect, progress > 0.5f || item.IsSelectorOpen ? Palette.Accent : Palette.Text * 0.3f, 1);

                    ui.Use(UiType.Label);
                    string selectorLabel = item == _librarySelector
                        ? (_game.StableLibraryPath == null ? "Desconectada" : "Solo lectura")
                        : item == _resolutionSelector
                            ? $"{_game.WindowWidth}×{_game.WindowHeight}"
                            : item == _themeActionsSelector
                                ? (_game.ThemeManager.HasPendingPreview ? "Sin guardar…" : "Guardado")
                                : item.GetValue();
                    _fontRenderer.DrawTextCentered(FitSelectorText(selectorLabel, selectorRect.Width - 24), selectorRect.X + (selectorRect.Width - 16) / 2, selectorRect.Y + selectorRect.Height / 2, Palette.Text);

                    int arrowX = selectorRect.X + selectorRect.Width - 14;
                    int arrowY = selectorRect.Y + (selectorRect.Height - 10) / 2;
                    ui.Use(UiType.Micro);
                    _fontRenderer.DrawText(item.IsSelectorOpen ? "^" : "v", new Vector2(arrowX, arrowY - 2), Palette.AccentText);
                }
            }

            // Scrollbar indicador
            if (_visibleIndices.Count > maxVisibleItems && !_showKeybinds)
            {
                int track = maxVisibleItems * ih - 6;
                var scrollbarRect = UiScrollbar.Thumb(new Rectangle(lx + lw + 6, FirstRow - 5, 3, track),
                    maxVisibleItems, _visibleIndices.Count, _scrollOffset);
                _fontRenderer.DrawBox(scrollbarRect, Palette.Accent);
            }

            // Barra lateral vertical de íconos generados por código (estilo osu!stable)
            int activeSection = -1;
            if (!_showKeybinds && _searchQuery.Length == 0 && _visibleIndices.Count > 0)
            {
                int firstItemIdx = _visibleIndices[Math.Clamp(startVis, 0, _visibleIndices.Count - 1)];
                int lastItemIdx = _visibleIndices[Math.Clamp(endVis - 1, 0, _visibleIndices.Count - 1)];
                activeSection = _sections.Count - 1;
                while (activeSection > 0 && _sections[activeSection] > firstItemIdx) activeSection--;
                if (_jumpedSection >= firstItemIdx && _jumpedSection <= lastItemIdx)
                    activeSection = _sections.IndexOf(_jumpedSection);
            }

            int hoveredSidebarSection = -1;
            Rectangle hoveredSidebarRect = Rectangle.Empty;
            for (int i = 0; i < _sections.Count; i++)
            {
                var btn = SectionBounds((int)_currentX, _game.WindowHeight, i, _sections.Count);
                bool hovered = btn.Contains(mouseState.Position);
                bool isActiveSection = i == activeSection;
                if (hovered)
                {
                    hoveredSidebarSection = i;
                    hoveredSidebarRect = btn;
                }

                if (isActiveSection)
                {
                    _fontRenderer.DrawBox(btn, Palette.Selected);
                    _fontRenderer.DrawBox(new Rectangle((int)_currentX, btn.Y + 4, 3, btn.Height - 8), Palette.Accent);
                }
                else if (hovered)
                {
                    _fontRenderer.DrawBox(btn, Palette.Hover);
                }

                _fontRenderer.DrawBoxBorder(btn, isActiveSection ? Palette.Accent : (hovered ? Palette.Accent * 0.65f : Palette.Outline * 0.35f), 1);
                Color iconColor = isActiveSection ? Palette.AccentText : (hovered ? Palette.Text : Palette.Secondary);
                DrawSidebarIcon(btn, i, iconColor, Palette.Accent);
            }

            // --- 3. RENDERIZAR SUB-PANEL KEYBINDS MAPPER (SLIDING FROM RIGHT) ---
            if (_showKeybinds)
            {
                int kX = lx;
                int kY = FirstRow;

                // Título de la sección
                ui.Use(UiType.Title);
                _fontRenderer.DrawText("ASIGNACIÓN DE TECLAS", new Vector2(kX + 10, 20), Palette.AccentText, 1.0f);

                // Botón "Back"
                var backRect = new Rectangle(kX + 10, kY, 80, 26);
                bool backHovered = backRect.Contains(mouseState.X, mouseState.Y);
                _fontRenderer.DrawBox(backRect, backHovered ? Palette.Track : Palette.Control);
                _fontRenderer.DrawBoxBorder(backRect, backHovered ? Palette.Accent : Palette.Outline, 1);
                ui.Use(UiType.Label);
                _fontRenderer.DrawTextCentered("< Volver", backRect.X + backRect.Width / 2, backRect.Y + backRect.Height / 2, Palette.Text);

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

                    Color btnBg = isBtnActive ? Palette.Accent : (isBtnHovered ? Palette.Hover : Palette.Control);
                    _fontRenderer.DrawBox(btnRect, btnBg);
                    _fontRenderer.DrawBoxBorder(btnRect, isBtnActive ? Palette.Text : Palette.Outline, 1);

                    ui.Use(UiType.Section);
                    _fontRenderer.DrawTextCentered($"{k}K", btnX + btnW / 2, selectorY + btnH / 2, isBtnActive ? Palette.OnAccent : Palette.Text);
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

                        ui.Use(UiType.Section);
                        _fontRenderer.DrawText($"Columna {c + 1}:", new Vector2(kX + 20, rowY + 5), Palette.Text, 1.0f);

                        var bindBtnRect = new Rectangle(kX + 130, rowY, lw - 140, rowH);
                        bool isBindHovered = bindBtnRect.Contains(mouseState.X, mouseState.Y);
                        bool isBindingThis = _isBindingKey && _bindingColumnIndex == c;

                        Color bindBtnColor = isBindingThis ? Palette.Control : (isBindHovered ? Palette.Track : Palette.Control);
                        Color borderCol = isBindingThis ? Palette.Warning : (isBindHovered ? Palette.Accent : Palette.Outline);
                        _fontRenderer.DrawBox(bindBtnRect, bindBtnColor);
                        _fontRenderer.DrawBoxBorder(bindBtnRect, borderCol, 1);

                        ui.Use(UiType.Section);
                        string keyText = isBindingThis ? "Pulsa una tecla…" : keys[c].ToString();
                        _fontRenderer.DrawTextCentered(keyText, bindBtnRect.X + bindBtnRect.Width / 2, bindBtnRect.Y + bindBtnRect.Height / 2, isBindingThis ? Palette.Warning : Palette.Text);
                    }
                }
            }

            // --- 4. DIBUJAR MENÚ FLOTANTE DE SELECTOR DE FORMA SOBREPUESTA (OVERLAY) ---
            OverlaySettingItem? activeOpenSelector = null;
            int activeOpenVisPos = -1;
            for (int v = startVis; v < endVis; v++)
            {
                var candidate = _settingItems[_visibleIndices[v]];
                if (candidate.IsSelector && candidate.IsSelectorOpen)
                {
                    activeOpenSelector = candidate;
                    activeOpenVisPos = v;
                    break;
                }
            }

            if (activeOpenSelector != null && !_showKeybinds)
            {
                int yPos = FirstRow + (activeOpenVisPos - _scrollOffset) * ih;
                var dropdownRect = DropdownBounds(activeOpenSelector, lx, lw, yPos);

                // Dibujar caja de fondo del menú flotante con sombra y bordes neón
                _fontRenderer.DrawBox(dropdownRect, Palette.Panel);
                _fontRenderer.DrawBoxBorder(dropdownRect, Palette.Accent, 2);

                int firstOption = GetFirstOption(activeOpenSelector, dropdownRect);
                for (int o = firstOption; o < Math.Min(activeOpenSelector.SelectorOptions.Length, firstOption + dropdownRect.Height / OptionHeight); o++)
                {
                    var optRect = new Rectangle(dropdownRect.X, dropdownRect.Y + (o - firstOption) * OptionHeight, dropdownRect.Width, OptionHeight);
                    bool optHovered = optRect.Contains(mouseState.X, mouseState.Y);
                    bool optSelected = o == activeOpenSelector.GetSelectorIndex();

                    if (optHovered)
                    {
                        _fontRenderer.DrawBox(optRect, Palette.Hover);
                    }
                    else if (optSelected)
                    {
                        _fontRenderer.DrawBox(optRect, Palette.Selected);
                    }

                    ui.Use(UiType.Label);
                    Color optColor = optHovered || optSelected ? Palette.Text : Palette.Secondary;
                    _fontRenderer.DrawTextCentered(FitSelectorText(activeOpenSelector.SelectorOptions[o], optRect.Width - 14), optRect.X + optRect.Width / 2, optRect.Y + optRect.Height / 2, optColor);
                }
            }

            // Retraso breve anti-parpadeo + soporte de foco por teclado para el tooltip descriptivo estilo osu!
            int activeTipIdx = hoveredSettingIndex >= 0 ? hoveredSettingIndex : _focusedSettingIndex;
            if (activeTipIdx >= 0)
            {
                if (activeTipIdx != _tooltipCandidateIndex)
                {
                    _tooltipCandidateIndex = activeTipIdx;
                    _tooltipHoverSeconds = 0.0;
                }
                else if (_tooltipHoverSeconds < TooltipDelaySeconds)
                {
                    _tooltipHoverSeconds += gameTime.ElapsedGameTime.TotalSeconds;
                }
            }
            else
            {
                _tooltipCandidateIndex = -1;
                _tooltipHoverSeconds = 0.0;
            }

            if (activeOpenSelector == null && !_showKeybinds && !_showGuidedDiscovery &&
                activeTipIdx >= 0 && _tooltipHoverSeconds >= TooltipDelaySeconds &&
                _registry.TryGetByItemIndex(activeTipIdx, out var tipDesc) && tipDesc != null &&
                !string.IsNullOrWhiteSpace(tipDesc.Description))
            {
                Rectangle tipAnchor = hoveredSettingIndex >= 0 ? hoveredSettingRect : new Rectangle(lx, FirstRow + 40, lw, ih);
                DrawSettingTooltip(ui, tipDesc, tipAnchor);
            }

            // Tooltip flotante de la barra lateral de íconos (dibujado encima de las filas)
            if (hoveredSidebarSection >= 0 && hoveredSidebarSection < _sections.Count)
            {
                string tip = _settingItems[_sections[hoveredSidebarSection]].Name;
                ui.Use(UiType.Label);
                int tipW = (int)MathF.Ceiling(_fontRenderer.MeasureText(tip).X) + 20;
                int tipH = 26;
                var tipRect = new Rectangle(hoveredSidebarRect.Right + 8, hoveredSidebarRect.Center.Y - tipH / 2, tipW, tipH);
                _fontRenderer.DrawBox(tipRect, Palette.Panel);
                _fontRenderer.DrawBoxBorder(tipRect, Palette.Accent, 1);
                _fontRenderer.DrawTextCentered(tip, tipRect.Center.X, tipRect.Center.Y, Palette.AccentText);
            }

            var close = CloseBounds;
            _fontRenderer.DrawBox(close, close.Contains(mouseState.Position) ? Palette.Accent : Palette.Control);
            ui.Use(UiType.Section);
            _fontRenderer.DrawTextCentered("Cerrar", close.Center.X, close.Center.Y, close.Contains(mouseState.Position) ? Palette.OnAccent : Palette.Text);
            spriteBatch.End();
        }

        private void DrawSettingTooltip(UiContext ui, Core.Settings.SettingDescriptor desc, Rectangle rowRect)
        {
            int panelRight = (int)_currentX + (int)PANEL_WIDTH;
            int availRight = _game.WindowWidth - panelRight - 18;
            int tipW = availRight >= 220 ? Math.Min(350, availRight) : Math.Min(350, _game.WindowWidth - 24);
            int innerW = tipW - 22;

            string? matchReason = null;
            if (_searchQuery.Length > 0 && _lastSearchResponse != null)
                _lastSearchResponse.MatchReasons.TryGetValue(desc.ItemIndex, out matchReason);

            // Caché de líneas envueltas: 0 asignaciones en Draw mientras el cursor/foco permanece en el mismo ajuste
            if (_cachedTooltipIndex != desc.ItemIndex || _cachedTooltipWidth != innerW || !string.Equals(_cachedTooltipReasonKey, matchReason, StringComparison.Ordinal))
            {
                _cachedTooltipIndex = desc.ItemIndex;
                _cachedTooltipWidth = innerW;
                _cachedTooltipReasonKey = matchReason;
                ui.Use(UiType.Label);
                FillWrappedLines(desc.Semantic?.SimpleDescription ?? desc.Description, innerW, _cachedTooltipDescLines);
                FillWrappedLines(desc.Semantic?.Clarification ?? "", innerW, _cachedTooltipClarifLines);
                FillWrappedLines(matchReason ?? "", innerW, _cachedTooltipReasonLines);
            }

            bool needsRestart = desc.ApplyBehavior == Core.Settings.SettingApplyBehavior.RestartRequired;
            bool modifiesScore = desc.Semantic?.ModifiesScoringRules == true;
            bool hasPath = !string.IsNullOrWhiteSpace(desc.Semantic?.CategoryPath);
            int lineH = 18;
            int tipH = 34
                + (hasPath ? 16 : 0)
                + _cachedTooltipDescLines.Count * lineH
                + (_cachedTooltipClarifLines.Count > 0 ? 6 + _cachedTooltipClarifLines.Count * lineH : 0)
                + (_cachedTooltipReasonLines.Count > 0 ? 6 + _cachedTooltipReasonLines.Count * lineH : 0)
                + (needsRestart ? 20 : 0)
                + (modifiesScore ? 20 : 0)
                + 12;

            int tipX = availRight >= 220 ? panelRight + 10 : Math.Max(12, _game.WindowWidth - tipW - 12);
            int tipY = availRight >= 220
                ? Math.Clamp(rowRect.Y - 4, 14, Math.Max(14, _game.WindowHeight - tipH - 14))
                : Math.Max(14, _game.WindowHeight - tipH - 14);

            var rect = new Rectangle(tipX, tipY, tipW, tipH);
            _fontRenderer.DrawBox(rect, Palette.Panel * 0.97f);
            _fontRenderer.DrawBox(new Rectangle(rect.X, rect.Y, 3, rect.Height), Palette.Accent);
            _fontRenderer.DrawBoxBorder(rect, Palette.Accent * 0.85f, 1);

            int cy = rect.Y + 8;
            ui.Use(UiType.Section);
            _fontRenderer.DrawText(_fontRenderer.FitText(desc.DisplayName, innerW), new Vector2(rect.X + 12, cy), Palette.AccentText, 1.0f);
            cy += 22;

            if (hasPath)
            {
                ui.Use(UiType.Micro);
                _fontRenderer.DrawText(desc.Semantic!.CategoryPath, new Vector2(rect.X + 12, cy), Palette.Secondary, 1.0f);
                cy += 16;
            }

            ui.Use(UiType.Label);
            for (int i = 0; i < _cachedTooltipDescLines.Count; i++)
            {
                _fontRenderer.DrawText(_cachedTooltipDescLines[i], new Vector2(rect.X + 12, cy), Palette.Text * 0.94f, 1.0f);
                cy += lineH;
            }
            if (_cachedTooltipClarifLines.Count > 0)
            {
                cy += 5;
                for (int i = 0; i < _cachedTooltipClarifLines.Count; i++)
                {
                    _fontRenderer.DrawText(_cachedTooltipClarifLines[i], new Vector2(rect.X + 12, cy), Palette.Secondary, 1.0f);
                    cy += lineH;
                }
            }
            if (_cachedTooltipReasonLines.Count > 0)
            {
                cy += 5;
                for (int i = 0; i < _cachedTooltipReasonLines.Count; i++)
                {
                    _fontRenderer.DrawText(_cachedTooltipReasonLines[i], new Vector2(rect.X + 12, cy), Palette.AccentText * 0.9f, 1.0f);
                    cy += lineH;
                }
            }
            if (needsRestart)
            {
                _fontRenderer.DrawText("Requiere reiniciar Nullscent para aplicarse.", new Vector2(rect.X + 12, cy + 2), Palette.Warning, 1.0f);
                cy += 20;
            }
            if (modifiesScore)
            {
                _fontRenderer.DrawText("Modifica reglas: no cuenta para récords normales.", new Vector2(rect.X + 12, cy + 2), Palette.Warning, 1.0f);
            }
        }

        private void FillWrappedLines(string text, int maxWidth, List<string> target)
        {
            target.Clear();
            if (string.IsNullOrWhiteSpace(text) || maxWidth <= 40) return;
            string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var current = new StringBuilder(64);
            for (int i = 0; i < words.Length; i++)
            {
                string candidate = current.Length == 0 ? words[i] : $"{current} {words[i]}";
                if (current.Length > 0 && _fontRenderer.MeasureText(candidate).X > maxWidth)
                {
                    target.Add(current.ToString());
                    current.Clear();
                    current.Append(words[i]);
                }
                else
                {
                    if (current.Length > 0) current.Append(' ');
                    current.Append(words[i]);
                }
            }
            if (current.Length > 0) target.Add(current.ToString());
        }

        private void DrawSearchIcon(Rectangle bounds, Color color)
        {
            int x = bounds.X;
            int y = bounds.Y;
            // Lente cuadrada estilizada + mango diagonal
            _fontRenderer.DrawBoxBorder(new Rectangle(x + 1, y + 1, 10, 10), color, 2);
            _fontRenderer.DrawBox(new Rectangle(x + 10, y + 10, 2, 2), color);
            _fontRenderer.DrawBox(new Rectangle(x + 12, y + 12, 3, 3), color);
        }

        private void DrawSidebarIcon(Rectangle bounds, int sectionIndex, Color color, Color accent)
        {
            int cx = bounds.Center.X;
            int cy = bounds.Center.Y;

            switch (sectionIndex)
            {
                case 0: // BIBLIOTECA: carpeta con pestaña y líneas de archivo
                    _fontRenderer.DrawBox(new Rectangle(cx - 9, cy - 7, 7, 3), accent);
                    _fontRenderer.DrawBoxBorder(new Rectangle(cx - 9, cy - 4, 18, 12), color, 2);
                    _fontRenderer.DrawBox(new Rectangle(cx - 5, cy, 10, 2), color * 0.75f);
                    _fontRenderer.DrawBox(new Rectangle(cx - 5, cy + 3, 7, 2), color * 0.55f);
                    break;

                case 1: // PANTALLA: monitor con soporte y base
                    _fontRenderer.DrawBoxBorder(new Rectangle(cx - 10, cy - 8, 20, 13), color, 2);
                    _fontRenderer.DrawBox(new Rectangle(cx - 7, cy - 5, 6, 2), accent * 0.85f);
                    _fontRenderer.DrawBox(new Rectangle(cx - 2, cy + 5, 4, 3), color);
                    _fontRenderer.DrawBox(new Rectangle(cx - 6, cy + 8, 12, 2), color);
                    break;

                case 2: // APARIENCIA: paleta de muestras 2x2 con acento del tema
                    _fontRenderer.DrawBox(new Rectangle(cx - 8, cy - 8, 7, 7), accent);
                    _fontRenderer.DrawBox(new Rectangle(cx + 1, cy - 8, 7, 7), color);
                    _fontRenderer.DrawBox(new Rectangle(cx - 8, cy + 1, 7, 7), color * 0.65f);
                    _fontRenderer.DrawBoxBorder(new Rectangle(cx + 1, cy + 1, 7, 7), accent, 2);
                    break;

                case 3: // SKIN Y EFECTOS: capas superpuestas estilizadas
                    _fontRenderer.DrawBoxBorder(new Rectangle(cx - 9, cy - 8, 13, 10), color * 0.65f, 2);
                    _fontRenderer.DrawBox(new Rectangle(cx - 4, cy - 3, 13, 11), Palette.Dialog);
                    _fontRenderer.DrawBoxBorder(new Rectangle(cx - 4, cy - 3, 13, 11), color, 2);
                    _fontRenderer.DrawBox(new Rectangle(cx - 1, cy, 7, 5), accent * 0.85f);
                    break;

                case 4: // CONTROLES: teclado 4K minimalista
                    _fontRenderer.DrawBoxBorder(new Rectangle(cx - 10, cy - 6, 20, 12), color, 1);
                    for (int k = 0; k < 4; k++)
                    {
                        Color keyCol = (k == 1 || k == 2) ? accent : color;
                        _fontRenderer.DrawBox(new Rectangle(cx - 8 + k * 4, cy - 3, 3, 6), keyCol);
                    }
                    break;

                case 5: // GAMEPLAY: 4 carriles de mania con notas y receptor
                    _fontRenderer.DrawBox(new Rectangle(cx - 9, cy - 8, 1, 16), color * 0.45f);
                    _fontRenderer.DrawBox(new Rectangle(cx - 3, cy - 8, 1, 16), color * 0.45f);
                    _fontRenderer.DrawBox(new Rectangle(cx + 3, cy - 8, 1, 16), color * 0.45f);
                    _fontRenderer.DrawBox(new Rectangle(cx + 9, cy - 8, 1, 16), color * 0.45f);
                    _fontRenderer.DrawBox(new Rectangle(cx - 9, cy + 5, 19, 2), color);
                    _fontRenderer.DrawBox(new Rectangle(cx - 8, cy - 6, 5, 4), accent);
                    _fontRenderer.DrawBox(new Rectangle(cx - 2, cy - 1, 5, 4), color);
                    _fontRenderer.DrawBox(new Rectangle(cx + 4, cy - 7, 5, 8), accent * 0.85f);
                    break;

                case 6: // PRÁCTICA: metrónomo / bucle A-B minimalista
                    _fontRenderer.DrawBoxBorder(new Rectangle(cx - 8, cy - 8, 16, 16), color, 1);
                    _fontRenderer.DrawBox(new Rectangle(cx - 5, cy + 4, 10, 2), color);
                    _fontRenderer.DrawBox(new Rectangle(cx - 1, cy - 6, 2, 10), accent);
                    _fontRenderer.DrawBox(new Rectangle(cx + 2, cy - 4, 3, 3), accent);
                    break;

                case 7: // HUD: marco con bloques de widgets
                    _fontRenderer.DrawBoxBorder(new Rectangle(cx - 10, cy - 8, 20, 16), color, 1);
                    _fontRenderer.DrawBox(new Rectangle(cx - 8, cy - 6, 6, 4), accent);
                    _fontRenderer.DrawBox(new Rectangle(cx + 2, cy - 6, 6, 3), color * 0.8f);
                    _fontRenderer.DrawBox(new Rectangle(cx - 5, cy + 3, 10, 3), accent * 0.85f);
                    break;

                case 8: // AUDIO: altavoz geométrico + ondas sonoras
                    _fontRenderer.DrawBox(new Rectangle(cx - 9, cy - 3, 4, 6), color);
                    _fontRenderer.DrawBox(new Rectangle(cx - 5, cy - 6, 4, 12), color);
                    _fontRenderer.DrawBox(new Rectangle(cx + 1, cy - 4, 2, 8), accent);
                    _fontRenderer.DrawBox(new Rectangle(cx + 5, cy - 7, 2, 14), accent * 0.75f);
                    break;

                default: // INTEGRACIONES (Discord / RPC): burbuja de estado conectada
                    _fontRenderer.DrawBoxBorder(new Rectangle(cx - 9, cy - 7, 18, 12), color, 2);
                    _fontRenderer.DrawBox(new Rectangle(cx - 5, cy - 3, 3, 3), accent);
                    _fontRenderer.DrawBox(new Rectangle(cx + 2, cy - 3, 3, 3), accent);
                    _fontRenderer.DrawBox(new Rectangle(cx - 3, cy + 5, 6, 2), color);
                    break;
            }
        }

        private string FitSelectorText(string value, int maxWidth) => _fontRenderer.FitText(value, maxWidth);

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
        public Func<bool> ToggleEnabled { get; private init; } = () => false;
        public Action OnToggle { get; }
        public bool IsHeader { get; }
        public string? TabLabel { get; private init; }
        public bool PersistsInSettings { get; private init; } = true;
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

        public static OverlaySettingItem CreateSlider(string name, float min, float max, Func<float> getSlider, Action<float> onSliderChanged, Func<string> getValue, bool persistsInSettings = true)
        {
            return new OverlaySettingItem(name, getValue, true, min, max, getSlider, onSliderChanged, false, () => {}, false)
            {
                PersistsInSettings = persistsInSettings
            };
        }

        public static OverlaySettingItem CreateToggle(string name, Func<bool> enabled, Action onToggle, Func<string>? inactiveLabel = null)
        {
            return new OverlaySettingItem(name, () => enabled() ? "Sí" : inactiveLabel?.Invoke() ?? "No",
                false, 0, 0, () => 0, _ => {}, true, onToggle, false) { ToggleEnabled = enabled };
        }

        public static OverlaySettingItem CreateHeader(string title, string? tabLabel = null)
        {
            return new OverlaySettingItem(title, () => "", false, 0, 0, () => 0, _ => {}, false, () => {}, true)
            {
                TabLabel = tabLabel
            };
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
