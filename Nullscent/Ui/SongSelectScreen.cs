#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Audio;
using Nullscent.Beatmap;
using Nullscent.Config;
using Nullscent.Core;
using Nullscent.Gameplay;
using Nullscent.IO;
using Nullscent.Screens;
using Nullscent.Rulesets.Mania.Mods;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Nullscent.UI
{
    internal sealed class SongSelectSessionState
    {
        public string? SelectedDifficultyPath { get; set; }
        public string? SelectedDifficultyHash { get; set; }
        public string SearchText { get; set; } = string.Empty;
        public SongSelectScreen.SortMode SortMode { get; set; } = SongSelectScreen.SortMode.Artist;
        public List<Type> ActiveModTypes { get; } = new();
    }

    /// <summary>
    /// Pantalla de song select (selección de beatmaps).
    /// Actualizada para usar TrueTypeFontRenderer.
    /// </summary>
    public class SongSelectScreen : IGameScreen
    {
        private readonly Game1 _game;
        private readonly GraphicsDevice _graphicsDevice;
        private readonly SpriteBatch _spriteBatch;
        private readonly GameStateManager _stateManager;
        private readonly AudioEngine _audioEngine;
        private readonly InputManager _inputManager;
        private readonly HitSoundPlayer _hitSoundPlayer;
        private readonly GameSettings _settings;

        private TrueTypeFontRenderer? _fontRenderer;
        private SongList? _songList;
        private bool _isScanning = true;
        private List<BeatmapSet>? _appliedSnapshot;
        private Task<List<BeatmapSet>>? _libraryScan;
        private Task? _scanIdleBeforeGameplay;
        private string? _directoryToSelect;
        private string _searchText = string.Empty;
        private float _scrollOffset;
        private float _smoothScrollOffset;
        private bool _leftPressedInCarousel;
        private bool _leftDragging;
        private Point _leftDragAnchor;
        private float _leftDragStartScroll;
        private int _leftPressedCard = -1;
        private bool _rightScrolling;
        private const int DragThresholdPx = 6;
        private KeyboardState _previousKeyboardState;
        private MouseState _prevMouseState;
        private bool _needsRescan;
        private bool _isDisposed;
        private string? _pendingImportedPath;
        private bool _showModsOverlay;
        private readonly List<ManiaMod> _activeMods = new();
        private double _starRate = 1;
        private float _entranceProgress = 0f;
        private float EaseOutCubic(float x) => 1f - (float)Math.Pow(1f - x, 3);
        private Task<PreparedManiaMap>? _pendingGameplay;
        private CancellationTokenSource? _gameplayLoadCancellation;
        private float _outgoingFade;
        private string? _loadError;
        private const int CarouselItemHeight = 60;
        private const int CarouselTop = 80;
        private int _keyboardFocus = -1;
        private int _lastHoverWindowStart, _lastHoverWindowEnd;
        private Keys _repeatingArrow;
        private double _repeatRemaining;
        private void ScrollToSelected(bool snapSmooth = false)
        {
            _keyboardFocus = _carouselItems.FindIndex(IsSelectedDifficulty);
            ScrollToFocus(snapSmooth);
        }

        private bool IsSelectedDifficulty(CarouselItem item) => !item.IsSetHeader && IsCarouselSelected(item);

        private void ScrollToFocus(bool snapSmooth = false)
        {
            if (_keyboardFocus < 0) return;
            int visibleCards = Math.Max(1, (_game.WindowHeight - CarouselTop - 40) / CarouselItemHeight);
            _scrollOffset = Math.Clamp(_keyboardFocus - visibleCards / 2, 0, MaxCarouselScroll);
            if (snapSmooth) _smoothScrollOffset = _scrollOffset;
        }

        internal static int MoveCarouselFocus(int index, int count, int direction)
        {
            if (count == 0) return -1;
            if (index < 0) return direction > 0 ? 0 : count - 1;
            return (index + direction + count) % count;
        }

        internal static float ComputeAbsoluteScroll(int mouseY, int carouselTop, int carouselBottom, int maxScroll)
        {
            if (maxScroll <= 0 || carouselBottom <= carouselTop) return 0f;
            float fraction = Math.Clamp((mouseY - carouselTop) / (float)(carouselBottom - carouselTop), 0f, 1f);
            return fraction * maxScroll;
        }

        internal static float ApplyDragScroll(float startScroll, int deltaY, int itemHeight, int maxScroll)
        {
            if (maxScroll <= 0 || itemHeight <= 0) return 0f;
            return Math.Clamp(startScroll - deltaY / (float)itemHeight, 0f, maxScroll);
        }

        private class CarouselItem
        {
            public bool IsSetHeader { get; set; }
            public BeatmapSet Set { get; set; } = null!;
            public BeatmapDifficulty? Difficulty { get; set; }
            public int SetIndex { get; set; }
            public int DifficultyIndex { get; set; }
            public float Hover { get; set; }
            public float Focus { get; set; }
        }

        private readonly List<CarouselItem> _carouselItems = new();

        private void RebuildCarouselItems()
        {
            _carouselItems.Clear();
            _keyboardFocus = -1;
            if (_songList == null) return;

            var filteredSets = _songList.FilteredBeatmapSets;
            for (int i = 0; i < filteredSets.Count; i++)
            {
                var set = filteredSets[i];
                _carouselItems.Add(new CarouselItem
                {
                    IsSetHeader = true,
                    Set = set,
                    SetIndex = i
                });

                if (i == _songList.SelectedSetIndex)
                {
                    for (int d = 0; d < set.Difficulties.Count; d++)
                    {
                        _carouselItems.Add(new CarouselItem
                        {
                            IsSetHeader = false,
                            Set = set,
                            Difficulty = set.Difficulties[d],
                            SetIndex = i,
                            DifficultyIndex = d
                        });
                    }
                }
            }
        }

        // Audio preview, background images and sorting
        private string? _lastSelectedDifficultyPath;
        private string? _lastSelectedHash;
        private string? _lastBackgroundFilename;
        private string? _lastAudioFilename;
        private string? _previewAudioPath;
        private Task<PreparedAudioTrack>? _previewAudioLoad;
        private Task _mediaIdle = Task.CompletedTask;
        private string? _loadingAudioPath;
        private int _loadingPreviewTime;
        private CancellationTokenSource? _previewAudioCancellation;
        private double _previewStart;
        private List<LocalScore> _selectedScores = new();
        private ManiaGameplayRuleset? _lastRankingsRuleset;

        private int MaxCarouselScroll => Math.Max(0, _carouselItems.Count -
            Math.Max(1, (_game.WindowHeight - CarouselTop - 40) / CarouselItemHeight));

        private Rectangle CarouselBounds(CarouselItem item, int index)
        {
            int panelWidth = (int)(_game.WindowWidth * 0.45f);
            int panelHeight = _game.WindowHeight - CarouselTop - 40;
            int y = CarouselTop + (int)((index - _smoothScrollOffset) * CarouselItemHeight);
            int centreY = CarouselTop + panelHeight / 2;
            float distance = Math.Abs(y + CarouselItemHeight / 2 - centreY) / (float)Math.Max(1, centreY);
            int x = _game.WindowWidth - panelWidth + (int)(150f * (1f - EaseOutCubic(_entranceProgress)))
                + 10 + (int)(distance * distance * 40f);
            if (!item.IsSetHeader) x += 25;
            if (IsCarouselSelected(item)) x -= item.IsSetHeader ? 10 : 15;
            x -= (int)(item.Focus * 16 + item.Hover * 10);
            return new Rectangle(x, y, panelWidth - (item.IsSetHeader ? 20 : 45), CarouselItemHeight);
        }

        private bool IsCarouselSelected(CarouselItem item) => item.SetIndex == _songList!.SelectedSetIndex &&
            (item.IsSetHeader || item.DifficultyIndex == _songList.SelectedDifficultyIndex);

        private int HitCarouselCard(Point point)
        {
            if (point.Y < CarouselTop || point.Y >= _game.WindowHeight - 40) return -1;
            for (int i = FirstVisibleCard; i < EndVisibleCard; i++)
            {
                if (CarouselBounds(_carouselItems[i], i).Contains(point)) return i;
            }
            return -1;
        }

        private void AnimateCarousel(float delta, int hovered)
        {
            int start = FirstVisibleCard;
            int end = EndVisibleCard;
            for (int i = _lastHoverWindowStart; i < Math.Min(_lastHoverWindowEnd, _carouselItems.Count); i++)
            {
                if (i >= start && i < end) continue;
                _carouselItems[i].Hover = _carouselItems[i].Focus = 0;
            }
            _lastHoverWindowStart = start;
            _lastHoverWindowEnd = end;

            for (int i = start; i < end; i++)
            {
                var card = _carouselItems[i];
                card.Hover = SmoothHighlight(card.Hover, hovered == i, delta);
                card.Focus = SmoothHighlight(card.Focus, _keyboardFocus == i, delta);
            }
        }

        internal static float SmoothHighlight(float value, bool active, float delta) =>
            MathHelper.Lerp(value, active ? 1 : 0, 1f - MathF.Exp(-delta * (active ? 28 : 11)));

        private int FirstVisibleCard => Math.Max(0, (int)MathF.Floor(_smoothScrollOffset));
        private int EndVisibleCard => Math.Min(_carouselItems.Count, FirstVisibleCard +
            Math.Max(1, (_game.WindowHeight - CarouselTop) / CarouselItemHeight) + 2);
        private Texture2D? _currentBackgroundTexture;
        private string? _currentBackgroundKey;
        private const double BackgroundDebounceMs = 75.0;
        private const double AudioPreviewDebounceMs = 110.0;
        private const int MaxCachedBackgrounds = 16;
        private const int SongSelectMaxBgDim = 1280;
        private readonly BoundedLruCache<string, Texture2D?> _backgroundCache;
        private readonly SelectionDebounce<string> _backgroundDebounce = new();
        private readonly SelectionDebounce<BeatmapDifficulty> _audioPreviewDebounce = new();
        private CancellationTokenSource? _backgroundDecodeCts;
        private readonly object _bgResultGate = new();
        private (int Generation, string Directory, DecodedBackground? Decoded)? _completedBackground;
        public enum SortMode { Artist, Title, Stars, BPM, Length }
        private SortMode _currentSortMode = SortMode.Artist;

        // Colors (osu!lazer style)
        private readonly Color _backgroundColor = new(20, 20, 30);
        private readonly Color _accentColor = new(255, 102, 171); // Pink magenta
        private readonly Color _textColor = Color.White;
        private readonly Color _dimTextColor = new(180, 180, 200);
        private readonly Color _panelColor = new(30, 30, 40);

        public SongSelectScreen(
            Game game,
            GraphicsDevice graphicsDevice,
            SpriteBatch spriteBatch,
            GameStateManager stateManager,
            AudioEngine audioEngine,
            InputManager inputManager,
            HitSoundPlayer hitSoundPlayer,
            GameSettings settings)
        {
            _game = (Game1)game;
            _graphicsDevice = graphicsDevice;
            _spriteBatch = spriteBatch;
            _stateManager = stateManager;
            _audioEngine = audioEngine;
            _inputManager = inputManager;
            _hitSoundPlayer = hitSoundPlayer;
            _settings = settings;
            _backgroundCache = new BoundedLruCache<string, Texture2D?>(
                MaxCachedBackgrounds,
                StringComparer.OrdinalIgnoreCase,
                onEvict: texture =>
                {
                    if (texture != null && !ReferenceEquals(texture, _currentBackgroundTexture))
                        texture.Dispose();
                });
        }

        public void Initialize()
        {
            Console.WriteLine("[SongSelectScreen] Initializing...");
            _fontRenderer = _game.FontRenderer;
            _fontRenderer?.SetFontSize(18);
            _songList = new SongList();

            var session = _game.SongSelectState;
            _searchText = session.SearchText;
            _currentSortMode = session.SortMode;
            _activeMods.Clear();
            foreach (Type modType in session.ActiveModTypes)
            {
                if (typeof(ManiaMod).IsAssignableFrom(modType) && Activator.CreateInstance(modType) is ManiaMod mod)
                    _activeMods.Add(mod);
            }
            _starRate = ManiaModRate.From(_activeMods);

            _previousKeyboardState = Keyboard.GetState();
            _prevMouseState = _game.GetUiMouseState();

            _isScanning = true;
            _game.Window.TextInput += OnTextInput;

            // Iniciar tarea asíncrona de carga de forma segura
            _game.ResumeMenuLibrary();
            RescanBeatmaps();
        }

        private void SaveSessionState()
        {
            if (_isScanning || _songList == null) return;
            var session = _game.SongSelectState;
            session.SelectedDifficultyPath = _songList.SelectedDifficulty?.FilePath;
            session.SelectedDifficultyHash = _songList.SelectedDifficulty?.Hash;
            session.SearchText = _searchText;
            session.SortMode = _currentSortMode;
            session.ActiveModTypes.Clear();
            foreach (var mod in _activeMods)
                session.ActiveModTypes.Add(mod.GetType());
        }

        public void Update(GameTime gameTime)
        {
            if (_pendingGameplay == null)
            {
                if (_needsRescan)
                {
                    _needsRescan = false;
                    RescanBeatmaps(_pendingImportedPath);
                    _pendingImportedPath = null;
                }
                UpdateLibrarySnapshot();
            }

            if (_isScanning || _songList == null)
            {
                var keyboard = Keyboard.GetState();
                if (_game.IsActive && IsKeyPressed(keyboard, Keys.Escape))
                    _stateManager.ChangeState(GameState.MainMenu, new MainMenuScreen(_game, _inputManager, _game.FontRenderer));
                _previousKeyboardState = keyboard;
                return;
            }

            _entranceProgress = Math.Min(1.0f, _entranceProgress + (float)gameTime.ElapsedGameTime.TotalSeconds * 3.0f);

            var currentKeyboardState = Keyboard.GetState();
            var currentMouseState = _game.GetUiMouseState();
            UpdateInput(gameTime, currentKeyboardState, currentMouseState, _game.IsActive);
        }

        internal void UpdateInput(GameTime gameTime, KeyboardState currentKeyboardState, MouseState currentMouseState, bool windowActive)
        {
            if (_isScanning || _songList == null) return;

            if (_pendingGameplay != null)
            {
                UpdateGameplayTransition(gameTime, currentKeyboardState);
                _previousKeyboardState = currentKeyboardState;
                _prevMouseState = currentMouseState;
                return;
            }

            // Detectar cambio de selección para programar preview de audio y carga asíncrona de fondo
            var selectedDiff = _songList.SelectedDifficulty;
            bool selectionChanged = selectedDiff?.FilePath != _lastSelectedDifficultyPath ||
                selectedDiff?.Hash != _lastSelectedHash || selectedDiff?.BackgroundFilename != _lastBackgroundFilename ||
                selectedDiff?.AudioFilename != _lastAudioFilename;
            if (selectionChanged)
            {
                _lastSelectedDifficultyPath = selectedDiff?.FilePath;
                _lastSelectedHash = selectedDiff?.Hash;
                _lastBackgroundFilename = selectedDiff?.BackgroundFilename;
                _lastAudioFilename = selectedDiff?.AudioFilename;
                _game.LibraryIndex.Prioritize(selectedDiff?.FilePath);
                if (selectedDiff != null)
                {
                    string audioPath = BeatmapMediaPath.Resolve(System.IO.Path.GetDirectoryName(selectedDiff.FilePath) ?? "", selectedDiff.AudioFilename);
                    _audioPreviewDebounce.Cancel();
                    CancelPreviewAudioLoad();
                    if (!string.Equals(audioPath, _previewAudioPath, StringComparison.OrdinalIgnoreCase))
                        _audioPreviewDebounce.Schedule(selectedDiff, _previewAudioPath == null ? 0 : AudioPreviewDebounceMs);
                    RequestBackgroundForDifficulty(selectedDiff);
                }
                else
                {
                    CancelPendingMedia();
                    _audioEngine.Stop();
                    _previewAudioPath = null;
                    _currentBackgroundKey = null;
                    _currentBackgroundTexture = null;
                    _selectedScores.Clear();
                }
            }

            if (selectedDiff != null && (selectionChanged || _lastRankingsRuleset != _settings.GameplayRuleset))
            {
                _lastRankingsRuleset = _settings.GameplayRuleset;
                _selectedScores = LocalScoreManager.GetScores(selectedDiff.FilePath, selectedDiff.Hash,
                    scoreV1: _lastRankingsRuleset == ManiaGameplayRuleset.Stable);
            }

            UpdatePendingMedia(gameTime.ElapsedGameTime.TotalMilliseconds);

            // Interpolate smooth scroll
            _scrollOffset = Math.Clamp(_scrollOffset, 0, MaxCarouselScroll);
            _smoothScrollOffset = Math.Clamp(_smoothScrollOffset, 0, MaxCarouselScroll);
            _smoothScrollOffset = MathHelper.Lerp(_smoothScrollOffset, _scrollOffset,
                1f - MathF.Exp(-20f * (float)gameTime.ElapsedGameTime.TotalSeconds));
            if (Math.Abs(_smoothScrollOffset - _scrollOffset) < 0.01f) _smoothScrollOffset = _scrollOffset;

            // Actualizar reloj maestro de audio para permitir bucle de preview
            if (_previewAudioPath != null)
            {
                _audioEngine.Update();
                if (!_audioEngine.IsPlaying || _audioEngine.CurrentPositionMs >= _audioEngine.LengthMs - 50)
                {
                    _audioEngine.Seek(_previewStart);
                    if (!_audioEngine.IsPlaying && !_audioEngine.Play()) _previewAudioPath = null;
                }
            }

            if (!windowActive)
            {
                _prevMouseState = currentMouseState;
                _previousKeyboardState = currentKeyboardState;
                _repeatingArrow = Keys.None;
                _leftPressedInCarousel = false;
                _leftDragging = false;
                _leftPressedCard = -1;
                _rightScrolling = false;
                AnimateCarousel((float)gameTime.ElapsedGameTime.TotalSeconds, -1);
                return;
            }

            if (IsKeyPressed(currentKeyboardState, Keys.F5))
                _game.RefreshLibrary();

            // Tecla F2 para ciclo de ordenamiento
            if (IsKeyPressed(currentKeyboardState, Keys.F2))
            {
                _currentSortMode = (SortMode)(((int)_currentSortMode + 1) % Enum.GetValues(typeof(SortMode)).Length);
                ApplySorting();
            }

            int mouseScrollDelta = currentMouseState.ScrollWheelValue - _prevMouseState.ScrollWheelValue;
            if (!_showModsOverlay && mouseScrollDelta != 0 && currentMouseState.X >= _game.WindowWidth * 0.55f &&
                !currentKeyboardState.IsKeyDown(Keys.LeftAlt) && !currentKeyboardState.IsKeyDown(Keys.RightAlt))
            {
                int steps = Math.Max(1, Math.Abs(mouseScrollDelta) / 120);
                _scrollOffset = Math.Clamp(_scrollOffset - Math.Sign(mouseScrollDelta) * steps, 0, MaxCarouselScroll);
            }

            if (_showModsOverlay)
            {
                // ESC o F1 para cerrar
                if (IsKeyPressed(currentKeyboardState, Keys.Escape) || IsKeyPressed(currentKeyboardState, Keys.F1))
                {
                    _showModsOverlay = false;
                }

                // Check clics en cerrar
                int panelW = 600;
                int panelH = 420;
                int panelX = (_game.WindowWidth - panelW) / 2;
                int panelY = (_game.WindowHeight - panelH) / 2;
                var closeBtnRect = new Rectangle(panelX + (panelW - 150) / 2, panelY + panelH - 50, 150, 36);
                if (closeBtnRect.Contains(currentMouseState.X, currentMouseState.Y) &&
                    currentMouseState.LeftButton == ButtonState.Pressed && _prevMouseState.LeftButton == ButtonState.Released)
                {
                    _showModsOverlay = false;
                }

                // Check clics en botones de mods
                int cols = 3;
                int btnW = 160;
                int btnH = 80;
                int startX = panelX + (panelW - (cols * btnW + (cols - 1) * 20)) / 2;
                int startY = panelY + 80;

                for (int i = 0; i < AvailableMods.Length; i++)
                {
                    var mod = AvailableMods[i];
                    int col = i % cols;
                    int row = i / cols;
                    int x = startX + col * (btnW + 20);
                    int y = startY + row * (btnH + 20);

                    var btnRect = new Rectangle(x, y, btnW, btnH);
                    if (btnRect.Contains(currentMouseState.X, currentMouseState.Y) &&
                        currentMouseState.LeftButton == ButtonState.Pressed && _prevMouseState.LeftButton == ButtonState.Released)
                    {
                        bool isActive = _activeMods.Any(m => m.GetType() == mod.ModType);
                        if (isActive)
                        {
                            _activeMods.RemoveAll(m => m.GetType() == mod.ModType);
                        }
                        else
                        {
                            // Mutua exclusión de modificadores incompatibles
                            if (mod.ModType == typeof(ManiaModDoubleTime))
                                _activeMods.RemoveAll(m => m.GetType() == typeof(ManiaModHalfTime));
                            else if (mod.ModType == typeof(ManiaModHalfTime))
                                _activeMods.RemoveAll(m => m.GetType() == typeof(ManiaModDoubleTime));
                            else if (mod.ModType == typeof(ManiaModEasy))
                                _activeMods.RemoveAll(m => m.GetType() == typeof(ManiaModHardRock));
                            else if (mod.ModType == typeof(ManiaModHardRock))
                                _activeMods.RemoveAll(m => m.GetType() == typeof(ManiaModEasy));
                            else if (mod.ModType == typeof(ManiaModFlashlight))
                                _activeMods.RemoveAll(m => m is ManiaModHidden);
                            else if (mod.ModType == typeof(ManiaModHidden))
                                _activeMods.RemoveAll(m => m is ManiaModFlashlight);

                            // Instanciar el modificador seleccionado
                            var newMod = (ManiaMod)Activator.CreateInstance(mod.ModType)!;
                            _activeMods.Add(newMod);
                        }
                        double rate = ManiaModRate.From(_activeMods);
                        if (_starRate != rate)
                        {
                            _starRate = rate;
                            if (_currentSortMode == SortMode.Stars)
                                ApplySorting();
                        }
                        break;
                    }
                }
            }
            else
            {
                var (importButtonRect, modsButtonRect, _, _) = GetTopBarLayout(_game.WindowWidth, (int)(-80f * (1f - EaseOutCubic(_entranceProgress))));
                // Detectar click en el botón de Importar (.osz)
                bool isImportHovered = importButtonRect.Contains(currentMouseState.X, currentMouseState.Y);

                if (isImportHovered && currentMouseState.LeftButton == ButtonState.Pressed && _prevMouseState.LeftButton == ButtonState.Released)
                {
                    OpenImportFileDialog();
                }

                // Detectar click en el botón de Mods
                bool isModsHovered = modsButtonRect.Contains(currentMouseState.X, currentMouseState.Y);

                if (isModsHovered && currentMouseState.LeftButton == ButtonState.Pressed && _prevMouseState.LeftButton == ButtonState.Released)
                {
                    _showModsOverlay = true;
                }

                // Tecla F1 para abrir mods
                if (IsKeyPressed(currentKeyboardState, Keys.F1))
                {
                    _showModsOverlay = true;
                }

                int hovered = _showModsOverlay ? -1 : HitCarouselCard(currentMouseState.Position);
                if (!_showModsOverlay)
                {
                    int carouselBottom = _game.WindowHeight - 40;
                    bool inCarousel = currentMouseState.X >= _game.WindowWidth * 0.55f &&
                        currentMouseState.Y >= CarouselTop && currentMouseState.Y < carouselBottom;

                    // Right-click hold/drag: absolute scroll through the beatmap list (osu!stable style)
                    bool rightPressed = currentMouseState.RightButton == ButtonState.Pressed &&
                        _prevMouseState.RightButton == ButtonState.Released;
                    if (rightPressed && inCarousel)
                        _rightScrolling = true;
                    if (currentMouseState.RightButton == ButtonState.Released)
                        _rightScrolling = false;
                    if (_rightScrolling)
                        _scrollOffset = ComputeAbsoluteScroll(currentMouseState.Y, CarouselTop, carouselBottom, MaxCarouselScroll);

                    // Left-click: click selects/starts, hold+drag scrolls the carousel
                    bool leftPressed = currentMouseState.LeftButton == ButtonState.Pressed &&
                        _prevMouseState.LeftButton == ButtonState.Released;
                    bool leftReleased = currentMouseState.LeftButton == ButtonState.Released &&
                        _prevMouseState.LeftButton == ButtonState.Pressed;

                    if (leftPressed && inCarousel)
                    {
                        _leftPressedInCarousel = true;
                        _leftDragging = false;
                        _leftDragAnchor = currentMouseState.Position;
                        _leftDragStartScroll = _scrollOffset;
                        _leftPressedCard = hovered;
                    }
                    else if (_leftPressedInCarousel && currentMouseState.LeftButton == ButtonState.Pressed)
                    {
                        int deltaY = currentMouseState.Y - _leftDragAnchor.Y;
                        if (!_leftDragging && Math.Abs(deltaY) >= DragThresholdPx)
                            _leftDragging = true;
                        if (_leftDragging)
                            _scrollOffset = ApplyDragScroll(_leftDragStartScroll, deltaY, CarouselItemHeight, MaxCarouselScroll);
                    }
                    else if (leftReleased && _leftPressedInCarousel)
                    {
                        bool wasDragging = _leftDragging;
                        int cardToActivate = hovered >= 0 ? hovered : _leftPressedCard;
                        _leftPressedInCarousel = false;
                        _leftDragging = false;
                        _leftPressedCard = -1;
                        if (!wasDragging && cardToActivate >= 0 && cardToActivate < _carouselItems.Count)
                            ActivateItem(_carouselItems[cardToActivate], playIfAlreadySelected: true);
                    }
                    else if (currentMouseState.LeftButton == ButtonState.Released)
                    {
                        _leftPressedInCarousel = false;
                        _leftDragging = false;
                        _leftPressedCard = -1;
                    }

                    HandleInput(currentKeyboardState, gameTime.ElapsedGameTime.TotalSeconds);
                }
                else
                {
                    _leftPressedInCarousel = false;
                    _leftDragging = false;
                    _leftPressedCard = -1;
                    _rightScrolling = false;
                }
                AnimateCarousel((float)gameTime.ElapsedGameTime.TotalSeconds, hovered);
            }

            _previousKeyboardState = currentKeyboardState;
            _prevMouseState = currentMouseState;
        }

        private void ActivateItem(CarouselItem item, bool playIfAlreadySelected)
        {
            if (_songList == null) return;
            if (!item.IsSetHeader && IsCarouselSelected(item) && playIfAlreadySelected)
            {
                StartSelectedBeatmap();
                return;
            }

            bool changeSet = _songList.SelectedSetIndex != item.SetIndex;
            _songList.SelectedSetIndex = item.SetIndex;
            if (!item.IsSetHeader || changeSet)
                _songList.SelectedDifficultyIndex = item.IsSetHeader ? 0 : item.DifficultyIndex;
            if (changeSet) RebuildCarouselItems();
            ScrollToSelected();
        }

        private void HandleInput(KeyboardState keyboardState, double elapsed)
        {
            if (_songList == null) return;

            if (IsKeyPressed(keyboardState, Keys.Right) || IsKeyPressed(keyboardState, Keys.Left))
            {
                if (IsKeyPressed(keyboardState, Keys.Right)) _songList.SelectNext();
                else _songList.SelectPrevious();
                RebuildCarouselItems();
                ScrollToSelected();
            }
            else
            {
                Keys arrow = keyboardState.IsKeyDown(Keys.Down) ? Keys.Down :
                    keyboardState.IsKeyDown(Keys.Up) ? Keys.Up : Keys.None;
                _repeatRemaining -= elapsed;
                if (arrow != Keys.None && (arrow != _repeatingArrow || _repeatRemaining <= 0))
                {
                    _repeatRemaining = arrow != _repeatingArrow ? .28 : .065;
                    _keyboardFocus = MoveCarouselFocus(_keyboardFocus, _carouselItems.Count, arrow == Keys.Down ? 1 : -1);
                    ScrollToFocus();
                }
                _repeatingArrow = arrow;
            }

            if (IsKeyPressed(keyboardState, Keys.Enter) &&
                keyboardState.IsKeyUp(Keys.LeftAlt) && keyboardState.IsKeyUp(Keys.RightAlt))
            {
                if (_keyboardFocus >= 0 && _keyboardFocus < _carouselItems.Count)
                    ActivateItem(_carouselItems[_keyboardFocus], playIfAlreadySelected: true);
                else
                    StartSelectedBeatmap();
            }

            // Escape para volver al main menu o limpiar búsqueda
            if (IsKeyPressed(keyboardState, Keys.Escape))
            {
                if (_searchText.Length > 0)
                {
                    _searchText = string.Empty;
                    UpdateSearch();
                }
                else
                {
                    _audioEngine.Stop();
                    var mainMenu = new MainMenuScreen(_game, _inputManager, _game.FontRenderer);
                    _stateManager.ChangeState(GameState.MainMenu, mainMenu);
                }
            }

            // Backspace para borrar búsqueda
            if (IsKeyPressed(keyboardState, Keys.Back) && _searchText.Length > 0)
            {
                _searchText = _searchText[..^1];
                UpdateSearch();
            }
        }

        private void OnTextInput(object? sender, TextInputEventArgs e)
        {
            if (_isScanning || _showModsOverlay || _songList == null || _pendingGameplay != null ||
                _game.SettingsOwnInput || char.IsControl(e.Character))
                return;

            _searchText += e.Character;
            UpdateSearch();
        }

        private void UpdateSearch()
        {
            if (_songList == null) return;
            _songList.SearchQuery = _searchText;
            RebuildCarouselItems();
            ScrollToSelected();
            SaveSessionState();
        }

        private void StartSelectedBeatmap()
        {
            if (_pendingGameplay != null || _songList?.SelectedDifficulty is not BeatmapDifficulty difficulty)
                return;

            SaveSessionState();
            CancelPendingMedia();
            _loadError = null;
            _outgoingFade = 0f;
            _scanIdleBeforeGameplay = Task.WhenAll(_game.SuspendLibraryForGameplay(), _mediaIdle);
            _gameplayLoadCancellation = new CancellationTokenSource();
            _pendingGameplay = PreparedManiaMap.Load(difficulty.FilePath, _activeMods.ToArray(),
                _scanIdleBeforeGameplay, _audioEngine.CurrentDevice, _settings.GameplayRuleset == ManiaGameplayRuleset.Stable,
                _gameplayLoadCancellation.Token);
        }

        private void UpdateGameplayTransition(GameTime gameTime, KeyboardState keyboard)
        {
            var load = _pendingGameplay!;
            _outgoingFade = Math.Min(1f, _outgoingFade + (float)gameTime.ElapsedGameTime.TotalSeconds / 0.24f);
            if (IsKeyPressed(keyboard, Keys.Escape))
            {
                CancelGameplayLoad();
                _game.ResumeMenuLibrary();
                return;
            }
            if (!load.IsCompleted || _outgoingFade < 1f ||
                _scanIdleBeforeGameplay is { IsCompleted: false }) return;

            _pendingGameplay = null;
            _gameplayLoadCancellation?.Dispose();
            _gameplayLoadCancellation = null;
            try
            {
                var prepared = load.GetAwaiter().GetResult();
                using var audio = prepared.Audio;
                var gameplay = new ManiaGameplayScreen(_game, _graphicsDevice, _spriteBatch, _stateManager,
                    _audioEngine, _inputManager, _hitSoundPlayer, _settings, prepared, _activeMods);
                _stateManager.ChangeState(GameState.Gameplay, gameplay);
            }
            catch (Exception ex)
            {
                _game.ResumeMenuLibrary();
                _loadError = "The beatmap could not be loaded.";
                _game.Notify($"No se pudo abrir el mapa: {ex.Message}", NoticeKind.Error, ex);
            }
        }

        private void CancelGameplayLoad()
        {
            _gameplayLoadCancellation?.Cancel();
            _gameplayLoadCancellation?.Dispose();
            _gameplayLoadCancellation = null;
            if (_pendingGameplay is { } load)
                _ = load.ContinueWith(task =>
                {
                    if (task.IsCompletedSuccessfully) task.Result.Audio?.Dispose();
                    else _ = task.Exception;
                }, TaskScheduler.Default);
            _pendingGameplay = null;
        }

        public void TriggerRescan(string? importedPath = null)
        {
            _pendingImportedPath = importedPath;
            _needsRescan = true;
        }

        public void RescanBeatmaps(string? newDirectoryToSelect = null)
        {
            _directoryToSelect = newDirectoryToSelect;
            _libraryScan = _game.LoadBeatmapIndex();
        }

        private void UpdateLibrarySnapshot()
        {
            if (_songList == null)
                return;
            var snapshot = _game.LibraryIndex.Snapshot;
            if (snapshot != null && !ReferenceEquals(snapshot, _appliedSnapshot) &&
                (_isScanning || (!_leftPressedInCarousel && !_rightScrolling && _repeatingArrow == Keys.None &&
                    Math.Abs(_smoothScrollOffset - _scrollOffset) < .15f)))
            {
                var selection = _songList.SelectedDifficulty;
                string? path = selection?.FilePath ?? _game.SongSelectState.SelectedDifficultyPath;
                string? hash = selection?.Hash ?? _game.SongSelectState.SelectedDifficultyHash;
                var focused = _keyboardFocus >= 0 && _keyboardFocus < _carouselItems.Count
                    ? _carouselItems[_keyboardFocus] : null;
                int anchorIndex = _carouselItems.Count == 0 ? -1 : Math.Min(FirstVisibleCard, _carouselItems.Count - 1);
                var anchor = anchorIndex < 0 ? null : _carouselItems[anchorIndex];
                float scroll = _scrollOffset;
                float smoothScroll = _smoothScrollOffset;
                ApplySorting(snapshot);

                bool selectedNew = false;
                if (_directoryToSelect != null && selection == null)
                {
                    for (int i = 0; i < _songList.FilteredBeatmapSets.Count; i++)
                    {
                        if (string.Equals(_songList.FilteredBeatmapSets[i].Directory, _directoryToSelect, StringComparison.OrdinalIgnoreCase))
                        {
                            _songList.SelectedSetIndex = i;
                            _songList.SelectedDifficultyIndex = 0;
                            _directoryToSelect = null;
                            selectedNew = true;
                            break;
                        }
                    }
                }

                if (!selectedNew)
                {
                    bool restored = path != null && _songList.TrySelectDifficultyByPath(path);
                    if (!restored && !string.IsNullOrEmpty(hash))
                        _songList.TrySelectDifficultyByHash(hash);
                }

                _isScanning = false;
                _appliedSnapshot = snapshot;
                RebuildCarouselItems();
                int focus = FindCarouselItem(focused);
                int newAnchor = FindCarouselItem(anchor);
                if (selectedNew || anchor == null)
                    ScrollToSelected(snapSmooth: true);
                else
                {
                    _keyboardFocus = focus >= 0 ? focus : _carouselItems.FindIndex(IsSelectedDifficulty);
                    int movement = newAnchor >= 0 ? newAnchor - anchorIndex : 0;
                    _scrollOffset = Math.Clamp(scroll + movement, 0, MaxCarouselScroll);
                    _smoothScrollOffset = Math.Clamp(smoothScroll + movement, 0, MaxCarouselScroll);
                }
            }
            if (_libraryScan is { IsCompleted: true } scan)
            {
                _libraryScan = null;
                _isScanning = false;
                if (scan.Exception is { } error)
                    _game.Notify("No se pudo actualizar la biblioteca de mapas.", NoticeKind.Error, error.GetBaseException());
            }

            if (_songList.AllBeatmapSets.Count > 0 && _game.LibraryIndex.TakeBackgroundWarning())
                _game.Notify("La biblioteca se está completando en segundo plano. Un disco lento puede afectar los menús; el proceso se pausa antes de jugar.", NoticeKind.Warning);
        }

        private int FindCarouselItem(CarouselItem? previous) => previous == null ? -1 : _carouselItems.FindIndex(item =>
            item.IsSetHeader == previous.IsSetHeader && (item.IsSetHeader
                ? item.Set.GroupKey == previous.Set.GroupKey
                : string.Equals(item.Difficulty?.FilePath, previous.Difficulty?.FilePath, StringComparison.OrdinalIgnoreCase)));

        private void CancelPendingMedia()
        {
            _audioPreviewDebounce.Cancel();
            CancelPreviewAudioLoad();
            _backgroundDebounce.Cancel();
            CancelActiveBackgroundDecode();
            lock (_bgResultGate)
            {
                _completedBackground = null;
            }
        }

        private Task? _backgroundWork;

        private void CancelActiveBackgroundDecode()
        {
            var cts = _backgroundDecodeCts;
            _backgroundDecodeCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                cts.Dispose();
            }
            if (_backgroundWork is { } unfinished)
                TrackMediaDrain(unfinished.ContinueWith(task => { _ = task.Exception; }, TaskScheduler.Default));
            _backgroundWork = null;
        }

        private void RequestBackgroundForDifficulty(BeatmapDifficulty diff)
        {
            string key = diff.BackgroundFilename == null ? diff.FilePath :
                BeatmapMediaPath.Resolve(System.IO.Path.GetDirectoryName(diff.FilePath) ?? "", diff.BackgroundFilename);
            if (string.Equals(key, _currentBackgroundKey, StringComparison.OrdinalIgnoreCase))
                return;

            _currentBackgroundKey = key;
            _backgroundDebounce.Cancel();
            CancelActiveBackgroundDecode();
            lock (_bgResultGate) _completedBackground = null;
            _currentBackgroundTexture = null;
            if (key.Length == 0) return;
            if (_backgroundCache.TryGet(key, out var cachedTexture))
                _currentBackgroundTexture = cachedTexture;
            else
                _backgroundDebounce.Schedule(key, BackgroundDebounceMs);
        }

        private void StartBackgroundDecode(string key, int generation)
        {
            CancelActiveBackgroundDecode();
            var cts = new CancellationTokenSource();
            _backgroundDecodeCts = cts;
            CancellationToken token = cts.Token;

            _backgroundWork = Task.Run(() =>
            {
                string path = key;
                if (key.EndsWith(".osu", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var map = BeatmapParser.ReadSongMedia(key);
                        path = BeatmapMediaPath.Resolve(map.Directory, map.Metadata.BackgroundFilename);
                    }
                    catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                    { path = string.Empty; }
                }
                DecodedBackground? decoded = PreparedManiaMap.TryDecodeBackgroundOffThread(path,
                    maxDimension: SongSelectMaxBgDim, cancellationToken: token);

                if (token.IsCancellationRequested)
                    return;

                lock (_bgResultGate)
                {
                    if (!token.IsCancellationRequested)
                        _completedBackground = (generation, key, decoded);
                }
            }, token);
        }

        private void UpdatePendingMedia(double elapsedMs)
        {
            if (_audioPreviewDebounce.TryTakeDue(elapsedMs, out var pendingDiff, out _))
                BeginSongPreview(pendingDiff);
            if (_previewAudioLoad is { IsCompleted: true } audio)
                ApplySongPreview(audio);

            if (_backgroundDebounce.TryTakeDue(elapsedMs, out string pendingDir, out int generation))
            {
                StartBackgroundDecode(pendingDir, generation);
            }

            (int Generation, string Directory, DecodedBackground? Decoded)? completed = null;
            lock (_bgResultGate)
            {
                if (_completedBackground.HasValue)
                {
                    completed = _completedBackground;
                    _completedBackground = null;
                }
            }

            if (completed.HasValue && !_isDisposed && completed.Value.Generation == _backgroundDebounce.Generation)
            {
                Texture2D? texture = null;
                if (completed.Value.Decoded is { } decoded)
                {
                    try
                    {
                        texture = new Texture2D(_graphicsDevice, decoded.Width, decoded.Height, false, SurfaceFormat.Color);
                        texture.SetData(decoded.Pixels);
                    }
                    catch (Exception ex)
                    {
                        texture?.Dispose();
                        texture = null;
                        Console.WriteLine($"[SongSelectScreen] Failed to upload bg texture: {ex.Message}");
                    }
                }

                _currentBackgroundTexture = texture;
                _backgroundCache.Put(completed.Value.Directory, texture);
            }
        }

        private void BeginSongPreview(BeatmapDifficulty diff)
        {
            string directory = System.IO.Path.GetDirectoryName(diff.FilePath) ?? "";
            string path = BeatmapMediaPath.Resolve(directory, diff.AudioFilename);
            if (string.Equals(path, _previewAudioPath, StringComparison.OrdinalIgnoreCase)) return;
            CancelPreviewAudioLoad();
            _loadingAudioPath = path;
            _loadingPreviewTime = diff.PreviewTime;
            int device = _audioEngine.CurrentDevice;
            _previewAudioCancellation = new CancellationTokenSource();
            var cancellation = _previewAudioCancellation.Token;
            _previewAudioLoad = Task.Run(() =>
            {
                if (diff.BackgroundFilename == null)
                {
                    var map = BeatmapParser.ReadSongMedia(diff.FilePath);
                    path = BeatmapMediaPath.Resolve(directory, map.Metadata.AudioFilename);
                }
                cancellation.ThrowIfCancellationRequested();
                return AudioEngine.OpenTrack(path, device, prescan: false);
            }, cancellation);
        }

        private void CancelPreviewAudioLoad()
        {
            _previewAudioCancellation?.Cancel();
            _previewAudioCancellation?.Dispose();
            _previewAudioCancellation = null;
            if (_previewAudioLoad is { } load)
                TrackMediaDrain(load.ContinueWith(task =>
                {
                    if (task.IsCompletedSuccessfully) task.Result.Dispose();
                    else _ = task.Exception;
                }, TaskScheduler.Default));
            _previewAudioLoad = null;
        }

        private void TrackMediaDrain(Task task) =>
            _mediaIdle = _mediaIdle.IsCompleted ? task : Task.WhenAll(_mediaIdle, task);

        private void ApplySongPreview(Task<PreparedAudioTrack> task)
        {
            _previewAudioLoad = null;
            _previewAudioCancellation?.Dispose();
            _previewAudioCancellation = null;
            try
            {
                using var track = task.GetAwaiter().GetResult();
                _audioEngine.UseTrack(track);
                _previewAudioPath = _loadingAudioPath;
                double previewStart = _loadingPreviewTime >= 0 ? _loadingPreviewTime : _audioEngine.LengthMs * 0.4;
                _previewStart = Math.Clamp(previewStart, 0, Math.Max(0, _audioEngine.LengthMs - 100));
                _audioEngine.Seek(_previewStart);
                _audioEngine.Play();
            }
            catch (Exception ex)
            {
                _audioEngine.Stop();
                _previewAudioPath = null;
                Console.WriteLine($"[SongSelectScreen] Error playing preview: {ex.Message}");
            }
        }

        private void ApplySorting(List<BeatmapSet>? snapshot = null)
        {
            if (_songList == null) return;
            var selectedDiffPath = snapshot == null ? _songList.SelectedDifficulty?.FilePath : null;

            var sets = new List<BeatmapSet>(snapshot is null ? _songList.AllBeatmapSets : snapshot);
            switch (_currentSortMode)
            {
                case SortMode.Artist:
                    sets = sets.OrderBy(set => set.DisplayArtist, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(set => set.DisplayTitle, StringComparer.OrdinalIgnoreCase).ToList();
                    break;
                case SortMode.Title:
                    sets.Sort((a, b) => string.Compare(a.DisplayTitle, b.DisplayTitle, StringComparison.OrdinalIgnoreCase));
                    break;
                case SortMode.Stars:
                    sets = sets.OrderByDescending(set => set.MaxStarsAt(_starRate)).ToList();
                    break;
                case SortMode.BPM:
                    sets.Sort((a, b) => {
                        double maxA = a.Difficulties.Count > 0 ? a.Difficulties.Max(d => d.BPM) : 0;
                        double maxB = b.Difficulties.Count > 0 ? b.Difficulties.Max(d => d.BPM) : 0;
                        return maxB.CompareTo(maxA); // Faster BPM first
                    });
                    break;
                case SortMode.Length:
                    sets.Sort((a, b) => {
                        int maxA = a.Difficulties.Count > 0 ? a.Difficulties.Max(d => d.Length) : 0;
                        int maxB = b.Difficulties.Count > 0 ? b.Difficulties.Max(d => d.Length) : 0;
                        return maxB.CompareTo(maxA); // Longer first
                    });
                    break;
            }

            _songList.LoadBeatmapSets(sets);
            _songList.SearchQuery = _searchText;
            if (snapshot != null)
                return; // Snapshot application restores the selection and focus together.
            if (selectedDiffPath != null)
            {
                _songList.TrySelectDifficultyByPath(selectedDiffPath);
            }
            RebuildCarouselItems();
            ScrollToSelected();
        }

        private void OpenImportFileDialog()
        {
            var thread = new System.Threading.Thread(() =>
            {
                using (var ofd = new System.Windows.Forms.OpenFileDialog())
                {
                    ofd.Title = "Select Beatmap (.osz) or Skin (.osk) files";
                    ofd.Filter = "osu! Packages (*.osz;*.osk)|*.osz;*.osk|Beatmaps (*.osz)|*.osz|Skins (*.osk)|*.osk|All files (*.*)|*.*";
                    ofd.Multiselect = true;

                    if (ofd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        Console.WriteLine($"[SongSelectScreen] User selected {ofd.FileNames.Length} files for import");
                        foreach (var file in ofd.FileNames)
                        {
                            _game.FileDropManager.ImportFile(file);
                        }
                    }
                }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
        }

        public void Draw(GameTime gameTime)
        {
            _graphicsDevice.Clear(_backgroundColor);

            if (_fontRenderer == null)
                return;

            _spriteBatch.Begin();

            if (_isScanning)
            {
                DrawScanningScreen();
            }
            else if (_songList != null)
            {
                DrawSongSelectUI();

                if (_showModsOverlay)
                {
                    DrawModsOverlay(_game.WindowWidth, _game.WindowHeight);
                }
            }

            if (_pendingGameplay != null)
            {
                _fontRenderer.DrawBox(new Rectangle(0, 0, _game.WindowWidth, _game.WindowHeight), Color.Black * _outgoingFade);
                _fontRenderer.SetFontSize(24);
                _fontRenderer.DrawTextCentered("Preparing beatmap…", _game.WindowWidth / 2,
                    _game.WindowHeight / 2, Color.White * _outgoingFade);
            }
            else if (_loadError != null)
            {
                _fontRenderer.SetFontSize(18);
                _fontRenderer.DrawTextCentered(_loadError, _game.WindowWidth / 2, 64, Color.White);
            }

            _spriteBatch.End();
        }

        private void DrawScanningScreen()
        {
            if (_fontRenderer == null)
                return;

            int centerX = _game.WindowWidth / 2;
            int centerY = _game.WindowHeight / 2;
            var progress = _game.BeatmapScanProgress;
            string title;
            string details;
            if (progress.Phase == BeatmapScanPhase.Discovering)
            {
                title = "Buscando mapas";
                details = $"{progress.Current:N0} archivos encontrados  ·  transcurrido {FormatDuration(progress.Elapsed)}  ·  calculando total";
            }
            else
            {
                title = "Finalizando biblioteca";
                details = $"{progress.Total:N0} archivos revisados  ·  transcurrido {FormatDuration(progress.Elapsed)}";
            }

            _fontRenderer.SetFontSize(18);
            _fontRenderer.DrawTextCentered(title, centerX, centerY - 34, _textColor, 1.2f);
            _fontRenderer.DrawTextCentered(details, centerX, centerY + 2, _dimTextColor, 0.84f);

            int barWidth = Math.Clamp(_game.WindowWidth - 100, 160, 520);
            int barHeight = 8;
            int barX = centerX - barWidth / 2;
            int barY = centerY + 28;
            _fontRenderer.DrawBox(new Rectangle(barX, barY, barWidth, barHeight), _panelColor);

            int fillWidth;
            int fillX = barX;
            if (progress.Phase == BeatmapScanPhase.Complete)
            {
                fillWidth = barWidth;
            }
            else
            {
                fillWidth = Math.Max(24, barWidth / 5);
                double phase = progress.Elapsed.TotalSeconds * 0.6 % 1;
                fillX += (int)((barWidth - fillWidth) * phase);
            }
            if (fillWidth > 0)
                _fontRenderer.DrawBox(new Rectangle(fillX, barY, fillWidth, barHeight), _accentColor);
        }

        private static string FormatDuration(TimeSpan duration)
        {
            if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
            return duration.TotalHours >= 1
                ? $"{(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}"
                : $"{(int)duration.TotalMinutes:00}:{duration.Seconds:00}";
        }

        private void DrawSongSelectUI()
        {
            if (_fontRenderer == null || _songList == null)
                return;

            int screenWidth = _game.WindowWidth;
            int screenHeight = _game.WindowHeight;

            // Dibujar fondo de pantalla de la canción con opacidad oscura (estilo osu!)
            if (_currentBackgroundTexture != null)
            {
                _spriteBatch.Draw(_currentBackgroundTexture, new Rectangle(0, 0, screenWidth, screenHeight), Color.White * 0.15f);
            }

            float ease = EaseOutCubic(_entranceProgress);
            int leftOffset = (int)(-150f * (1f - ease));
            int topOffset = (int)(-80f * (1f - ease));
            int bottomOffset = (int)(80f * (1f - ease));

            // Panel derecho: Lista de beatmaps (desliza desde la derecha)
            DrawBeatmapList();

            // Panel izquierdo: Metadata (desliza desde la izquierda)
            DrawMetadataPanel(screenWidth, screenHeight, leftOffset);

            // Barra superior: Búsqueda (desliza desde arriba)
            DrawSearchBar(screenWidth, topOffset);

            // Footer: Controles (desliza desde abajo)
            DrawFooter(screenWidth, screenHeight, bottomOffset);
            if (_game.LibraryIndex.IsRunning)
            {
                var progress = _game.BeatmapScanProgress;
                string status = progress.Phase == BeatmapScanPhase.Rating
                    ? $"Estrellas: {progress.Current:N0}/{progress.Total:N0}" + (progress.EstimatedRemaining is { } eta
                        ? $" · ~{FormatDuration(eta)} restantes" : "")
                    : $"Actualizando biblioteca: {progress.Current:N0} mapas revisados";
                _fontRenderer.SetFontSize(14);
                _fontRenderer.DrawText(status, 18, screenHeight - 53, _dimTextColor);
            }
        }

        private void DrawBeatmapList()
        {
            if (_fontRenderer == null || _songList == null) return;
            for (int i = FirstVisibleCard; i < EndVisibleCard; i++)
            {
                var item = _carouselItems[i];
                var bounds = CarouselBounds(item, i);
                if (bounds.Y >= _game.WindowHeight - 40) break;
                bool selected = IsCarouselSelected(item);
                if (item.IsSetHeader)
                    DrawCarouselSetHeader(item.Set, bounds.X, bounds.Y, bounds.Width, bounds.Height, selected, item.Hover, item.Focus);
                else
                    DrawCarouselDifficultyItem(item.Difficulty!, bounds.X, bounds.Y, bounds.Width, bounds.Height, selected, item.Hover, item.Focus);
            }
        }

        private void DrawCarouselSetHeader(BeatmapSet set, int x, int y, int width, int height, bool isSelected, float hover, float focus)
        {
            if (_fontRenderer == null) return;
            var bgRect = new Rectangle(x, y, width, height);
            Color cardBg = isSelected ? _accentColor * 0.15f : _panelColor * 0.75f;
            cardBg = Color.Lerp(cardBg, new Color(62, 48, 72), hover * .9f);
            cardBg = Color.Lerp(cardBg, new Color(85, 48, 74), focus * .55f);
            _fontRenderer.DrawBox(bgRect, cardBg);
            Color border = Color.Lerp(isSelected ? _accentColor : Color.White * .1f, Color.White, Math.Max(hover * .65f, focus * .8f));
            _fontRenderer.DrawBoxBorder(bgRect, border, 1);
            if (focus > .02f)
                _fontRenderer.DrawBox(new Rectangle(x, y, 3, height), Color.White * focus);
            
            Color titleColor = isSelected ? Color.White : _dimTextColor;
            Color artistColor = isSelected ? _dimTextColor : _dimTextColor * 0.7f;
            
            _fontRenderer.SetFontSize(16);
            _fontRenderer.DrawText(_fontRenderer.FitText(set.DisplayTitle, width - 95), x + 15, y + 8, titleColor);
            _fontRenderer.SetFontSize(12);
            _fontRenderer.DrawText(_fontRenderer.FitText(set.DisplayArtist, width - 95), x + 15, y + 28, artistColor);
            
            if (set.MaxStarsAt(_starRate) is double stars)
            {
                _fontRenderer.SetFontSize(14);
                _fontRenderer.DrawTextRight(FormatStars(stars), x + width - 15, y + 18, Color.Yellow);
            }
        }

        private void DrawCarouselDifficultyItem(BeatmapDifficulty diff, int x, int y, int width, int height, bool isSelected, float hover, float focus)
        {
            if (_fontRenderer == null) return;
            var bgRect = new Rectangle(x, y, width, height);
            Color cardBg = isSelected ? _accentColor * 0.25f : _panelColor * 0.5f;
            cardBg = Color.Lerp(cardBg, new Color(62, 48, 72), hover * .9f);
            cardBg = Color.Lerp(cardBg, new Color(85, 48, 74), focus * .55f);
            _fontRenderer.DrawBox(bgRect, cardBg);
            Color border = Color.Lerp(isSelected ? _accentColor : Color.White * .1f, Color.White, Math.Max(hover * .65f, focus * .8f));
            _fontRenderer.DrawBoxBorder(bgRect, border, 1);
            if (focus > .02f)
                _fontRenderer.DrawBox(new Rectangle(x, y, 3, height), Color.White * focus);
            
            Color titleColor = isSelected ? Color.White : _dimTextColor;
            string keyText = $"[{diff.KeyCount}K] ";
            _fontRenderer.SetFontSize(14);
            _fontRenderer.DrawText(keyText, x + 15, y + 8, isSelected ? _accentColor : _dimTextColor);
            int nameX = x + 18 + (int)MathF.Ceiling(_fontRenderer.MeasureText(keyText).X);
            _fontRenderer.DrawText(_fontRenderer.FitText(diff.DifficultyName, x + width - 76 - nameX), nameX, y + 8, titleColor);
            
            _fontRenderer.SetFontSize(12);
            _fontRenderer.DrawText(_fontRenderer.FitText($"BPM: {diff.BPM:F0}  OD: {diff.OverallDifficulty:F1}  HP: {diff.HPDrainRate:F1}",
                width - 95), x + 15, y + 28, _dimTextColor * 0.7f);
            
            _fontRenderer.SetFontSize(14);
            _fontRenderer.DrawTextRight(FormatStars(diff.StarRatings?.AtRate(_starRate)), x + width - 15, y + 18, Color.Yellow);
        }

        private static string FormatStars(double? stars) => stars is double rating ? $"{rating:F2}★" : "—★";

        private void DrawMetadataPanel(int screenWidth, int screenHeight, int offsetX)
        {
            if (_fontRenderer == null || _songList == null)
                return;

            int panelX = 20 + offsetX;
            int panelWidth = (int)(screenWidth * 0.50f);
            int panelHeight = screenHeight - 120;
            int panelY = 80;

            var panelRect = new Rectangle(panelX, panelY, panelWidth, panelHeight);
            _fontRenderer.DrawBox(panelRect, _panelColor * 0.85f);
            _fontRenderer.DrawBoxBorder(panelRect, Color.White * 0.1f, 1);

            var selectedSet = _songList.SelectedBeatmapSet;
            if (selectedSet == null)
            {
                _fontRenderer.SetFontSize(18);
                _fontRenderer.DrawTextCentered("No beatmap selected", panelX + panelWidth / 2, panelY + panelHeight / 2, _dimTextColor);
                return;
            }

            int x = panelX + 20;
            int y = panelY + 20;

            // Renderizar miniatura del fondo si está disponible (aspecto premium)
            if (_currentBackgroundTexture != null)
            {
                int imgW = panelWidth - 40;
                int imgH = Math.Min((int)(imgW * 0.40f), Math.Max(70, panelHeight - 280)); // 2.5:1 ratio, compacto en 800x600
                var destRect = new Rectangle(x, y, imgW, imgH);
                float ratio = imgW / (float)Math.Max(1, imgH);
                int sourceWidth = Math.Min(_currentBackgroundTexture.Width, (int)(_currentBackgroundTexture.Height * ratio));
                int sourceHeight = Math.Min(_currentBackgroundTexture.Height, (int)(_currentBackgroundTexture.Width / ratio));
                var crop = new Rectangle((_currentBackgroundTexture.Width - sourceWidth) / 2,
                    (_currentBackgroundTexture.Height - sourceHeight) / 2, Math.Max(1, sourceWidth), Math.Max(1, sourceHeight));
                _spriteBatch.Draw(_currentBackgroundTexture, destRect, crop, Color.White * 0.85f);
                _fontRenderer.DrawBoxBorder(destRect, _accentColor * 0.7f, 2);
                y += imgH + 15;
            }

            // Título y artista
            _fontRenderer.SetFontSize(22);
            _fontRenderer.DrawText(_fontRenderer.FitText(selectedSet.DisplayTitle, panelWidth - 40), x, y, _textColor);
            y += 26;
            _fontRenderer.SetFontSize(16);
            _fontRenderer.DrawText(_fontRenderer.FitText(selectedSet.DisplayArtist, panelWidth - 40), x, y, _dimTextColor);
            y += 24;

            // Metadata de la dificultad seleccionada
            var selectedDiff = _songList.SelectedDifficulty;
            if (selectedDiff != null)
            {
                _fontRenderer.SetFontSize(18);
                string diffNameText = $"{selectedDiff.KeyCount}K · {selectedDiff.DifficultyName}";
                _fontRenderer.DrawText(_fontRenderer.FitText(diffNameText, panelWidth - 118), x, y, _accentColor);
                _fontRenderer.DrawTextRight(FormatStars(selectedDiff.StarRatings?.AtRate(_starRate)), panelX + panelWidth - 20, y, Color.Gold);
                y += 30;
            }
            if (selectedDiff != null)
            {
                _fontRenderer.SetFontSize(14);
                _fontRenderer.DrawText("DIFFICULTY STATS:", x, y, _accentColor);
                y += 20;

                // Dibujar barras de progreso para OD y HP adaptadas al ancho del panel (sin desbordar en 800x600)
                int innerWidth = Math.Max(160, panelWidth - 40);
                int halfWidth = (innerWidth - 16) / 2;
                int statBarW = Math.Clamp(halfWidth - 74, 48, 140);
                int statBarH = 10;
                int hpStartX = x + halfWidth + 16;

                // BPM y Duración
                _fontRenderer.SetFontSize(12);
                string statsLine = $"BPM: {selectedDiff.BPM:F0}   |   Length: {FormatTime(selectedDiff.Length)}   |   Objects: {selectedDiff.ObjectCount}";
                _fontRenderer.DrawText(_fontRenderer.FitText(statsLine, innerWidth), x, y, _dimTextColor);
                y += 18;

                // Overall Difficulty (OD)
                _fontRenderer.DrawText("OD", x, y, _dimTextColor);
                var odBgRect = new Rectangle(x + 30, y + 3, statBarW, statBarH);
                _fontRenderer.DrawBox(odBgRect, _panelColor * 0.5f);
                var odFillRect = new Rectangle(x + 30, y + 3, (int)(statBarW * Math.Clamp(selectedDiff.OverallDifficulty / 10.0, 0.0, 1.0)), statBarH);
                _fontRenderer.DrawBox(odFillRect, _accentColor);
                _fontRenderer.DrawText($"{selectedDiff.OverallDifficulty:F1}", x + 30 + statBarW + 8, y, _textColor);

                // HP Drain
                _fontRenderer.DrawText("HP", hpStartX, y, _dimTextColor);
                var hpBgRect = new Rectangle(hpStartX + 30, y + 3, statBarW, statBarH);
                _fontRenderer.DrawBox(hpBgRect, _panelColor * 0.5f);
                var hpFillRect = new Rectangle(hpStartX + 30, y + 3, (int)(statBarW * Math.Clamp(selectedDiff.HPDrainRate / 10.0, 0.0, 1.0)), statBarH);
                _fontRenderer.DrawBox(hpFillRect, Color.Green);
                _fontRenderer.DrawText($"{selectedDiff.HPDrainRate:F1}", hpStartX + 30 + statBarW + 8, y, _textColor);

                y += 24;

                // Rankings locales
                int panelBottom = panelY + panelHeight - 10;
                if (y + 20 > panelBottom) return;
                _fontRenderer.SetFontSize(14);
                _fontRenderer.DrawText(_settings.GameplayRuleset == ManiaGameplayRuleset.Stable
                    ? "LOCAL RANKINGS · SCOREV1:" : "LOCAL RANKINGS · NORMALIZED:", x, y, _accentColor);
                y += 20;

                var localScores = _selectedScores;
                if (localScores.Count == 0)
                {
                    if (y + 14 <= panelBottom)
                    {
                        _fontRenderer.SetFontSize(12);
                        _fontRenderer.DrawText(_fontRenderer.FitText("No scores set yet (play this map to set a record!)", innerWidth), x, y, _dimTextColor * 0.5f);
                    }
                }
                else
                {
                    int displayCount = Math.Min(3, localScores.Count);
                    for (int i = 0; i < displayCount; i++)
                    {
                        if (y + 16 > panelBottom) break;
                        var score = localScores[i];
                        string modsStr = score.Mods == "None" ? "" : $" +{score.Mods}";
                        string rankingText = $"#{i + 1} {score.PlayerName} - {score.Score:N0} ({score.Accuracy:F2}%){modsStr}";

                        Color gradeColor = score.Grade.Contains("SS") || score.Grade.Contains("S") ? Color.Gold : _dimTextColor;
                        if (score.Grade.Contains("XH") || score.Grade.Contains("SH")) gradeColor = Color.LightPink;

                        _fontRenderer.SetFontSize(12);
                        _fontRenderer.DrawText($"[{score.Grade}]", x, y, gradeColor);
                        _fontRenderer.DrawText(_fontRenderer.FitText(rankingText, Math.Max(60, innerWidth - 40)), x + 40, y, _textColor);
                        y += 18;
                    }
                }
            }
        }

        internal static (Rectangle ImportButton, Rectangle ModsButton, int SortX, int SearchX) GetTopBarLayout(int screenWidth, int offsetY)
        {
            if (screenWidth < 1024)
            {
                var compactImport = new Rectangle(124, 12 + offsetY, 114, 36);
                var compactMods = new Rectangle(246, 12 + offsetY, 102, 36);
                int compactSortX = 358;
                int compactSearchX = Math.Max(compactSortX + 148, screenWidth - 280);
                return (compactImport, compactMods, compactSortX, compactSearchX);
            }

            var importRect = new Rectangle(160, 12 + offsetY, 160, 36);
            var modsRect = new Rectangle(330, 12 + offsetY, 120, 36);
            int sortX = Math.Max(modsRect.Right + 16, screenWidth - 455);
            int searchX = Math.Max(sortX + 145, screenWidth - 300);
            return (importRect, modsRect, sortX, searchX);
        }

        private void DrawSearchBar(int screenWidth, int offsetY)
        {
            if (_fontRenderer == null)
                return;

            int barHeight = 60;
            var barRect = new Rectangle(0, offsetY, screenWidth, barHeight);
            _fontRenderer.DrawBox(barRect, new Color(15, 15, 20));

            bool compact = screenWidth < 1024;
            var (importButtonRect, modsButtonRect, sortX, searchX) = GetTopBarLayout(screenWidth, offsetY);

            // Logo/título
            _fontRenderer.SetFontSize(compact ? 18 : 20);
            _fontRenderer.DrawText("Nullscent", compact ? 14 : 20, 16 + offsetY, _accentColor);

            var mouseState = _game.GetUiMouseState();

            // Botón de Importar (.osz)
            _fontRenderer.SetFontSize(compact ? 14 : 16);
            bool isImportHovered = importButtonRect.Contains(mouseState.X, mouseState.Y);
            Color importBtnColor = isImportHovered ? _accentColor : _accentColor * 0.7f;
            _fontRenderer.DrawBox(importButtonRect, importBtnColor);
            _fontRenderer.DrawTextCentered("Import .osz", importButtonRect.X + importButtonRect.Width / 2, importButtonRect.Y + importButtonRect.Height / 2, Color.White);

            // Botón de Mods
            bool isModsHovered = modsButtonRect.Contains(mouseState.X, mouseState.Y);
            string modsText = _activeMods.Count > 0 ? $"Mods ({_activeMods.Count})" : "Mods (F1)";
            Color modsBtnColor = _showModsOverlay ? _accentColor : (isModsHovered ? _accentColor * 0.8f : new Color(40, 40, 50));
            _fontRenderer.DrawBox(modsButtonRect, modsBtnColor);
            _fontRenderer.DrawTextCentered(modsText, modsButtonRect.X + modsButtonRect.Width / 2, modsButtonRect.Y + modsButtonRect.Height / 2, Color.White);

            // Búsqueda con tamaño de fuente controlado para evitar desbordes
            _fontRenderer.SetFontSize(compact ? 14 : 16);
            string searchDisplay = string.IsNullOrEmpty(_searchText) ? "keys=4 tag:SV" : _searchText;
            Color searchColor = string.IsNullOrEmpty(_searchText) ? _dimTextColor * 0.5f : _textColor;

            string sortLabel = _fontRenderer.FitText($"Sort: [F2] {_currentSortMode}", Math.Max(40, searchX - sortX - 8));
            _fontRenderer.DrawText(sortLabel, sortX, 20 + offsetY, _accentColor);
            string searchPrefix = "Search: ";
            _fontRenderer.DrawText(searchPrefix, searchX, 20 + offsetY, _dimTextColor);
            int prefixWidth = (int)MathF.Ceiling(_fontRenderer.MeasureText(searchPrefix).X) + 4;
            string truncatedSearch = _fontRenderer.FitText(searchDisplay, Math.Max(30, screenWidth - searchX - prefixWidth - 12));
            _fontRenderer.DrawText(truncatedSearch, searchX + prefixWidth, 20 + offsetY, searchColor);
        }

        private void DrawFooter(int screenWidth, int screenHeight, int offsetY)
        {
            if (_fontRenderer == null)
                return;

            int footerY = screenHeight - 40 + offsetY;
            var footerRect = new Rectangle(0, footerY, screenWidth, 40);
            _fontRenderer.DrawBox(footerRect, new Color(15, 15, 20));

            _fontRenderer.SetFontSize(screenWidth < 1024 ? 13 : 15);
            string controls = _fontRenderer.FitText("← / → Songs   ↑ / ↓ Browse   Enter Select / Play   Esc Back", Math.Max(120, screenWidth - 24));
            _fontRenderer.DrawTextCentered(controls, screenWidth / 2, footerY + 12, _dimTextColor);
        }

        private bool IsKeyPressed(KeyboardState current, Keys key)
        {
            return current.IsKeyDown(key) && _previousKeyboardState.IsKeyUp(key);
        }

        private static string FormatTime(int milliseconds)
        {
            int totalSeconds = milliseconds / 1000;
            int minutes = totalSeconds / 60;
            int seconds = totalSeconds % 60;
            return $"{minutes}:{seconds:D2}";
        }

        private class ModItem
        {
            public string Name { get; }
            public string Acronym { get; }
            public Type ModType { get; }
            public string Description { get; }

            public ModItem(string name, string acronym, Type type, string desc)
            {
                Name = name;
                Acronym = acronym;
                ModType = type;
                Description = desc;
            }
        }

        private static readonly ModItem[] AvailableMods = new[]
        {
            new ModItem("Easy", "EZ", typeof(ManiaModEasy), "Reduces overall difficulty"),
            new ModItem("No Fail", "NF", typeof(ManiaModNoFail), "You can't fail"),
            new ModItem("Half Time", "HT", typeof(ManiaModHalfTime), "0.75x playback speed"),
            new ModItem("Hard Rock", "HR", typeof(ManiaModHardRock), "Increases overall difficulty"),
            new ModItem("Double Time", "DT", typeof(ManiaModDoubleTime), "1.5x playback speed"),
            new ModItem("Hidden", "HD", typeof(ManiaModHidden), "Notes fade out before reaching the judgement line"),
            new ModItem("Flashlight", "FL", typeof(ManiaModFlashlight), "Restricted view area"),
            new ModItem("Random", "RD", typeof(ManiaModRandom), "Shuffle the columns"),
            new ModItem("Mirror", "MR", typeof(ManiaModMirror), "Flip columns horizontally"),
            new ModItem("Autoplay", "AT", typeof(ManiaModAutoplay), "Watch the game play itself")
        };

        private void DrawModsOverlay(int screenWidth, int screenHeight)
        {
            if (_fontRenderer == null) return;

            // Fondo negro semi-transparente para toda la pantalla
            _fontRenderer.DrawBox(new Rectangle(0, 0, screenWidth, screenHeight), new Color(0, 0, 0, 150));

            int panelW = 600;
            int panelH = 420;
            int panelX = (screenWidth - panelW) / 2;
            int panelY = (screenHeight - panelH) / 2;

            // Panel de mods
            var panelRect = new Rectangle(panelX, panelY, panelW, panelH);
            _fontRenderer.DrawBox(panelRect, new Color(25, 25, 35, 245));
            _fontRenderer.DrawBoxBorder(panelRect, _accentColor, 4);

            _fontRenderer.SetFontSize(36);
            _fontRenderer.DrawTextCentered("MODIFIERS (Click to toggle)", panelX + panelW / 2, panelY + 30, Color.White);

            int cols = 3;
            int btnW = 160;
            int btnH = 80;
            int startX = panelX + (panelW - (cols * btnW + (cols - 1) * 20)) / 2;
            int startY = panelY + 80;

            var mouseState = _game.GetUiMouseState();

            for (int i = 0; i < AvailableMods.Length; i++)
            {
                var mod = AvailableMods[i];
                int col = i % cols;
                int row = i / cols;
                int x = startX + col * (btnW + 20);
                int y = startY + row * (btnH + 20);

                var btnRect = new Rectangle(x, y, btnW, btnH);
                bool isHovered = btnRect.Contains(mouseState.X, mouseState.Y);
                bool isActive = _activeMods.Any(m => m.GetType() == mod.ModType);

                Color bgColor = isActive ? _accentColor : (isHovered ? new Color(60, 60, 80) : new Color(40, 40, 50));
                Color borderColor = isActive ? Color.White : (isHovered ? _accentColor * 0.7f : new Color(70, 70, 90));
                Color textColor = isActive ? Color.White : (isHovered ? Color.White : _dimTextColor);

                _fontRenderer.DrawBox(btnRect, bgColor);
                _fontRenderer.DrawBoxBorder(btnRect, borderColor, 2);

                _fontRenderer.SetFontSize(28);
                _fontRenderer.DrawTextCentered(mod.Acronym, x + btnW / 2, y + 25, textColor);

                _fontRenderer.SetFontSize(16);
                _fontRenderer.DrawTextCentered(mod.Name, x + btnW / 2, y + 55, textColor * 0.9f);
            }

            // Botón cerrar
            var closeBtnRect = new Rectangle(panelX + (panelW - 150) / 2, panelY + panelH - 50, 150, 36);
            bool isCloseHovered = closeBtnRect.Contains(mouseState.X, mouseState.Y);
            _fontRenderer.DrawBox(closeBtnRect, isCloseHovered ? _accentColor : new Color(50, 50, 60));
            _fontRenderer.DrawBoxBorder(closeBtnRect, Color.White * 0.5f, 1);
            _fontRenderer.SetFontSize(18);
            _fontRenderer.DrawTextCentered("Close (ESC)", closeBtnRect.X + closeBtnRect.Width / 2, closeBtnRect.Y + closeBtnRect.Height / 2, Color.White);
        }

        public void Cleanup()
        {
            Console.WriteLine("[SongSelectScreen] Cleanup");
            SaveSessionState();
            _isDisposed = true;
            CancelGameplayLoad();
            if (_game?.Window != null)
            {
                _game.Window.TextInput -= OnTextInput;
            }
            CancelPendingMedia();
            _currentBackgroundTexture = null;
            _currentBackgroundKey = null;
            _backgroundCache.Clear();
            _audioEngine.Stop();
        }
    }
}
