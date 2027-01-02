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
        public SongSelectScreen.GroupMode GroupMode { get; set; } = SongSelectScreen.GroupMode.None;
        public List<Type> ActiveModTypes { get; } = new();
        public double CustomRate { get; set; } = 1.0;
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
        private Task<SongList>? _preparedList;
        private (List<BeatmapSet> Source, SortMode Sort, double Rate, string Query) _listRequest;
        private Task<List<BeatmapSet>>? _libraryScan;
        private Task? _scanIdleBeforeGameplay;
        private long _preparationStart;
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
        private string? _pendingReplayImportPath;
        private bool _showModsOverlay;
        private readonly List<ManiaMod> _activeMods = new();
        private double _starRate = 1;
        private float _entranceProgress = 0f;
        private float EaseOutCubic(float x) => 1f - (float)Math.Pow(1f - x, 3);
        private Task<PreparedManiaMap>? _pendingGameplay;
        internal bool IsPreparingGameplay => _pendingGameplay != null;
        private CancellationTokenSource? _gameplayLoadCancellation;
        private float _outgoingFade;
        private string? _loadError;
        private static int CardHeight => UiTheme.Current.Metrics.CardHeight;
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
            int visibleCards = Math.Max(1, (_game.WindowHeight - CarouselTop - 40) / CardHeight);
            _scrollOffset = Math.Clamp(_keyboardFocus - visibleCards / 2, 0, MaxCarouselScroll);
            if (snapSmooth || UiTheme.Current.Motion.Reduced) _smoothScrollOffset = _scrollOffset;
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

        internal static int CenterCarouselIndex(float scrollOffset, int panelHeight, int cardHeight, int itemCount)
        {
            if (itemCount <= 0 || cardHeight <= 0) return -1;
            int visibleCards = Math.Max(1, panelHeight / cardHeight);
            int center = (int)MathF.Floor(scrollOffset + visibleCards / 2f);
            return Math.Clamp(center, 0, itemCount - 1);
        }

        internal static bool ShouldActivateFocusedOnHorizontalArrow(int focusedIndex, int itemCount, bool focusedIsSelected) =>
            focusedIndex >= 0 && focusedIndex < itemCount && !focusedIsSelected;

        internal static float ApplyDragScroll(float startScroll, int deltaY, int itemHeight, int maxScroll)
        {
            if (maxScroll <= 0 || itemHeight <= 0) return 0f;
            return Math.Clamp(startScroll - deltaY / (float)itemHeight, 0f, maxScroll);
        }

        private struct CarouselItem
        {
            public bool IsGroupHeader { get; set; }
            public string? GroupKey { get; set; }
            public string? GroupLabel { get; set; }
            public int GroupCount { get; set; }
            public bool IsSetHeader { get; set; }
            public BeatmapSet? Set { get; set; }
            public BeatmapDifficulty? Difficulty { get; set; }
            public int SetIndex { get; set; }
            public int DifficultyIndex { get; set; }
            public float Hover { get; set; }
            public float Focus { get; set; }
        }

        private readonly List<CarouselItem> _carouselItems = new();

        private readonly HashSet<string> _collapsedGroups = new(StringComparer.OrdinalIgnoreCase);
        private readonly Stack<string> _randomHistory = new();
        private readonly Random _random = new();

        internal static int PickRandomSetIndex(int count, int currentIndex, Random rng)
        {
            if (count <= 0) return -1;
            if (count == 1) return 0;
            int next = rng.Next(count - 1);
            return next >= currentIndex ? next + 1 : next;
        }

        internal static (int Order, string Key, string Label) ResolveGroup(BeatmapSet set, GroupMode mode, double rate)
        {
            switch (mode)
            {
                case GroupMode.Stars:
                    if (set.MaxStarsAt(rate) is not double sr)
                        return (999, "unrated", "Sin calificación");
                    if (sr < 1.0) return (0, "sr:0", "Bajo 1★");
                    int band = Math.Min(10, (int)Math.Floor(sr));
                    return band >= 10 ? (10, "sr:10+", "10★ o más") : (band, $"sr:{band}", $"{band}★ – {band + 1}★");
                case GroupMode.Keys:
                    int keys = set.Difficulties.Count > 0 ? set.Difficulties.Max(d => d.KeyCount) : 0;
                    return keys > 0 ? (keys, $"keys:{keys}", $"{keys}K") : (999, "keys:0", "Otro");
                case GroupMode.BPM:
                    double bpm = set.Difficulties.Count > 0 ? set.Difficulties.Max(d => d.BPM) : 0;
                    if (bpm <= 0) return (999, "bpm:0", "Sin BPM");
                    if (bpm < 100) return (0, "bpm:<100", "< 100 BPM");
                    if (bpm < 140) return (1, "bpm:100", "100 – 139 BPM");
                    if (bpm < 180) return (2, "bpm:140", "140 – 179 BPM");
                    if (bpm < 220) return (3, "bpm:180", "180 – 219 BPM");
                    return (4, "bpm:220+", "220+ BPM");
                case GroupMode.Artist:
                    string artist = set.DisplayArtist.Trim();
                    if (artist.Length == 0) return (99, "artist:#", "#");
                    char ch = char.ToUpperInvariant(artist[0]);
                    if (ch is >= 'A' and <= 'Z') return (ch - 'A' + 1, $"artist:{ch}", ch.ToString());
                    if (char.IsDigit(ch)) return (0, "artist:0-9", "0 – 9");
                    return (99, "artist:#", "#");
                case GroupMode.Favorites:
                    return PracticeCollectionsStore.Instance.HasAnyFavorite(set)
                        ? (0, "fav:yes", "Favoritos")
                        : (1, "fav:no", "Otros mapas");
                case GroupMode.Collections:
                    string? listName = PracticeCollectionsStore.Instance.FirstListFor(set);
                    return listName != null
                        ? (0, $"col:{listName}", listName)
                        : (1, "col:none", "Sin lista");
                default:
                    return (0, "", "");
            }
        }

        private void RebuildCarouselItems()
        {
            _carouselItems.Clear();
            _keyboardFocus = -1;
            if (_songList == null) return;

            var filteredSets = _songList.FilteredBeatmapSets;
            if (_currentGroupMode == GroupMode.None)
            {
                for (int i = 0; i < filteredSets.Count; i++)
                    AppendSetCarouselItems(filteredSets[i], i);
                return;
            }

            var groups = new Dictionary<string, (int Order, string Label, List<int> Indices)>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < filteredSets.Count; i++)
            {
                var (order, key, label) = ResolveGroup(filteredSets[i], _currentGroupMode, _starRate);
                if (!groups.TryGetValue(key, out var bucket))
                {
                    bucket = (order, label, new List<int>());
                    groups[key] = bucket;
                }
                bucket.Indices.Add(i);
            }

            foreach (var kvp in groups.OrderBy(g => g.Value.Order).ThenBy(g => g.Value.Label, StringComparer.OrdinalIgnoreCase))
            {
                string groupKey = kvp.Key;
                var bucket = kvp.Value;
                _carouselItems.Add(new CarouselItem
                {
                    IsGroupHeader = true,
                    GroupKey = groupKey,
                    GroupLabel = bucket.Label,
                    GroupCount = bucket.Indices.Count,
                    SetIndex = -1
                });

                if (_collapsedGroups.Contains(groupKey)) continue;
                foreach (int setIdx in bucket.Indices)
                    AppendSetCarouselItems(filteredSets[setIdx], setIdx);
            }
        }

        private void AppendSetCarouselItems(BeatmapSet set, int setIdx)
        {
            _carouselItems.Add(new CarouselItem
            {
                IsSetHeader = true,
                Set = set,
                SetIndex = setIdx
            });

            if (setIdx == _songList!.SelectedSetIndex)
            {
                for (int d = 0; d < set.Difficulties.Count; d++)
                {
                    _carouselItems.Add(new CarouselItem
                    {
                        IsSetHeader = false,
                        Set = set,
                        Difficulty = set.Difficulties[d],
                        SetIndex = setIdx,
                        DifficultyIndex = d
                    });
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
            Math.Max(1, (_game.WindowHeight - CarouselTop - 40) / CardHeight));

        /// <summary>
        /// Calcula el reparto horizontal adaptativo (panel izquierdo de metadatos vs carrusel derecho)
        /// compartido entre dibujo y hit-testing en 4:3 (800x600..1440x1080), 16:9 y ultrawide.
        /// </summary>
        internal static (int MetadataPanelWidth, int CarouselWidth, int CarouselHitLeft) GetAdaptiveSplit(int screenWidth, int screenHeight)
        {
            double aspect = screenHeight > 0 ? (double)screenWidth / screenHeight : 16.0 / 9.0;
            int metaW;
            int carouselW;
            if (screenWidth <= 1024 || aspect < 1.45)
            {
                metaW = Math.Max(310, (int)Math.Round(screenWidth * 0.43));
                carouselW = Math.Max(330, screenWidth - metaW - 24);
            }
            else if (aspect > 2.0)
            {
                metaW = Math.Min(820, (int)Math.Round(screenWidth * 0.42));
                carouselW = Math.Min(1100, (int)Math.Round(screenWidth * 0.48));
            }
            else
            {
                metaW = (int)Math.Round(screenWidth * 0.48);
                carouselW = (int)Math.Round(screenWidth * 0.47);
            }
            int carouselHitLeft = Math.Max(metaW + 20, screenWidth - carouselW);
            return (metaW, carouselW, carouselHitLeft);
        }

        private Rectangle CarouselBounds(CarouselItem item, int index, int cardHeight)
        {
            var (_, panelWidth, _) = GetAdaptiveSplit(_game.WindowWidth, _game.WindowHeight);
            int panelHeight = _game.WindowHeight - CarouselTop - 40;
            int y = CarouselTop + (int)((index - _smoothScrollOffset) * cardHeight);
            int centreY = CarouselTop + panelHeight / 2;
            float distance = Math.Abs(y + cardHeight / 2 - centreY) / (float)Math.Max(1, centreY);
            int x = _game.WindowWidth - panelWidth + (int)(150f * (1f - EaseOutCubic(_entranceProgress)))
                + 10 + (int)(distance * distance * 40f);
            if (!item.IsGroupHeader && !item.IsSetHeader) x += 25;
            if (IsCarouselSelected(item)) x -= item.IsSetHeader ? 10 : 15;
            x -= (int)(item.Focus * 16 + item.Hover * 10);
            return new Rectangle(x, y, panelWidth - (item.IsGroupHeader || item.IsSetHeader ? 20 : 45), cardHeight);
        }

        private bool IsCarouselSelected(CarouselItem item) => !item.IsGroupHeader && item.SetIndex == _songList!.SelectedSetIndex &&
            (item.IsSetHeader || item.DifficultyIndex == _songList.SelectedDifficultyIndex);

        private int HitCarouselCard(Point point)
        {
            if (point.Y < CarouselTop || point.Y >= _game.WindowHeight - 40) return -1;
            int cardHeight = CardHeight;
            for (int i = FirstVisibleCard; i < EndVisibleCard; i++)
            {
                if (CarouselBounds(_carouselItems[i], i, cardHeight).Contains(point)) return i;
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
                var previous = _carouselItems[i];
                previous.Hover = previous.Focus = 0;
                _carouselItems[i] = previous;
            }
            _lastHoverWindowStart = start;
            _lastHoverWindowEnd = end;

            var motion = UiTheme.Current.Motion;
            for (int i = start; i < end; i++)
            {
                var card = _carouselItems[i];
                card.Hover = SmoothHighlight(card.Hover, hovered == i, delta, motion);
                card.Focus = SmoothHighlight(card.Focus, _keyboardFocus == i, delta, motion);
                _carouselItems[i] = card;
            }
        }

        internal static float SmoothHighlight(float value, bool active, float delta) =>
            SmoothHighlight(value, active, delta, UiTheme.Current.Motion);

        internal static float SmoothHighlight(float value, bool active, float delta, UiMotion motion) =>
            MathHelper.Lerp(value, active ? 1 : 0, motion.Blend(active ? UiMotion.HighlightIn : UiMotion.HighlightOut, delta));

        private int FirstVisibleCard => Math.Max(0, (int)MathF.Floor(_smoothScrollOffset));
        private int EndVisibleCard => Math.Min(_carouselItems.Count, FirstVisibleCard +
            Math.Max(1, (_game.WindowHeight - CarouselTop) / CardHeight) + 2);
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
        public enum SortMode { Artist, Title, Creator, Stars, BPM, Length, Keys }
        public enum GroupMode { None, Stars, Keys, Artist, BPM, Favorites, Collections }
        private SortMode _currentSortMode = SortMode.Artist;
        private GroupMode _currentGroupMode = GroupMode.None;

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
            _game.UpdateScreenRichPresence(new Core.Discord.RichPresenceContext(Core.Discord.RichPresenceStateKind.SongSelect));
            _audioEngine.ReleaseTrack();
            _fontRenderer = _game.FontRenderer;
            _fontRenderer?.SetFontSize(18);
            _songList = new SongList();
            _practiceIndexTask = Task.Run(() => Core.PlayerData.PlayerHistoryService.Instance.BuildBeatmapIndex());

            var session = _game.SongSelectState;
            _searchText = session.SearchText;
            _currentSortMode = session.SortMode;
            _currentGroupMode = session.GroupMode;
            _activeMods.Clear();
            foreach (Type modType in session.ActiveModTypes)
            {
                if (typeof(ManiaMod).IsAssignableFrom(modType) && Activator.CreateInstance(modType) is ManiaMod mod)
                    _activeMods.Add(mod);
            }
            if (Math.Abs(session.CustomRate - 1.0) >= 0.005 && !_activeMods.Any(m => m is ManiaModDoubleTime or ManiaModHalfTime or ManiaModRateAdjust))
                _activeMods.Add(new ManiaModRateAdjust(session.CustomRate));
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
            var selSet = _songList.SelectedBeatmapSet;
            var selDiff = _songList.SelectedDifficulty;
            if (selSet != null && selDiff != null)
            {
                _game.UpdateScreenRichPresence(new Core.Discord.RichPresenceContext(
                    Core.Discord.RichPresenceStateKind.SongSelect,
                    BeatmapTitle: selSet.DisplayTitle,
                    BeatmapArtist: selSet.DisplayArtist,
                    DifficultyName: selDiff.DifficultyName,
                    KeyCount: selDiff.KeyCount,
                    StarRating: selDiff.StarRatings?.AtRate(_starRate),
                    Ruleset: _settings.GameplayRuleset,
                    Rate: _starRate));
            }
            session.SearchText = _searchText;
            session.SortMode = _currentSortMode;
            session.GroupMode = _currentGroupMode;
            session.CustomRate = _activeMods.OfType<ManiaModRateAdjust>().FirstOrDefault()?.SpeedMultiplier ?? 1.0;
            session.ActiveModTypes.Clear();
            foreach (var mod in _activeMods)
                if (mod is not ManiaModRateAdjust) session.ActiveModTypes.Add(mod.GetType());
        }

        private readonly Core.Library.AsyncLibraryQueryEngine _asyncQueryEngine = new();
        private Task<Core.Library.LibraryQueryResult>? _pendingQueryTask;
        private Dictionary<string, Core.PlayerData.BeatmapPracticeAggregate>? _practiceIndex;
        private Task<Dictionary<string, Core.PlayerData.BeatmapPracticeAggregate>>? _practiceIndexTask;

        public void Update(GameTime gameTime)
        {
            if (_practiceIndexTask != null && _practiceIndexTask.IsCompleted)
            {
                var pt = _practiceIndexTask;
                _practiceIndexTask = null;
                if (pt.IsCompletedSuccessfully)
                    _practiceIndex = pt.Result;
            }

            if (_pendingQueryTask != null && _pendingQueryTask.IsCompleted)
            {
                var qt = _pendingQueryTask;
                _pendingQueryTask = null;
                if (qt.IsCompletedSuccessfully && _songList != null && qt.Result.Generation == _asyncQueryEngine.CurrentGeneration)
                {
                    _songList.ApplyAsyncResult(qt.Result);
                    RebuildCarouselItems();
                    ScrollToSelected();
                    SaveSessionState();
                }
            }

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

            var motion = UiTheme.Current.Motion;
            _entranceProgress = motion.Reduced
                ? 1.0f
                : Math.Min(1.0f, _entranceProgress + (float)gameTime.ElapsedGameTime.TotalSeconds * 3.0f);

            var currentKeyboardState = Keyboard.GetState();
            var currentMouseState = _game.GetUiMouseState();
            UpdateInput(gameTime, currentKeyboardState, currentMouseState, _game.IsActive);
        }

        internal void UpdateInput(GameTime gameTime, KeyboardState currentKeyboardState, MouseState currentMouseState, bool windowActive)
        {
            if (_isScanning || _songList == null) return;

            string? pendingReplay = Interlocked.Exchange(ref _pendingReplayImportPath, null);
            if (!string.IsNullOrWhiteSpace(pendingReplay) && _pendingGameplay == null)
            {
                ImportAndPlayReplay(pendingReplay);
                return;
            }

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
                UiTheme.Current.Motion.Blend(20f, (float)gameTime.ElapsedGameTime.TotalSeconds));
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
                _game.RefreshBeatmaps(this);

            // Tecla F2: seleccionar mapa aleatorio (Shift+F2 vuelve al anterior, estilo osu!)
            if (IsKeyPressed(currentKeyboardState, Keys.F2) && _songList != null && _songList.FilteredBeatmapSets.Count > 0)
            {
                bool shift = currentKeyboardState.IsKeyDown(Keys.LeftShift) || currentKeyboardState.IsKeyDown(Keys.RightShift);
                if (shift)
                {
                    while (_randomHistory.Count > 0)
                    {
                        string prevPath = _randomHistory.Pop();
                        if (_songList.TrySelectDifficultyByPath(prevPath))
                        {
                            RebuildCarouselItems();
                            ScrollToSelected();
                            SaveSessionState();
                            break;
                        }
                    }
                }
                else
                {
                    if (_songList.SelectedDifficulty?.FilePath is { Length: > 0 } curPath)
                        _randomHistory.Push(curPath);
                    int nextIdx = PickRandomSetIndex(_songList.FilteredBeatmapSets.Count, _songList.SelectedSetIndex, _random);
                    if (nextIdx >= 0)
                    {
                        _songList.SelectedSetIndex = nextIdx;
                        var nextSet = _songList.SelectedBeatmapSet;
                        _songList.SelectedDifficultyIndex = nextSet != null && nextSet.Difficulties.Count > 1
                            ? _random.Next(nextSet.Difficulties.Count) : 0;
                        if (_currentGroupMode != GroupMode.None && nextSet != null)
                        {
                            var (_, gKey, _) = ResolveGroup(nextSet, _currentGroupMode, _starRate);
                            _collapsedGroups.Remove(gKey);
                        }
                        RebuildCarouselItems();
                        ScrollToSelected();
                        SaveSessionState();
                    }
                }
            }

            // Tecla F3 para ciclo de ordenamiento
            if (IsKeyPressed(currentKeyboardState, Keys.F3))
            {
                _currentSortMode = (SortMode)(((int)_currentSortMode + 1) % Enum.GetValues(typeof(SortMode)).Length);
                ApplySorting();
            }

            // Tecla F4 para ciclo de agrupación
            if (IsKeyPressed(currentKeyboardState, Keys.F4))
            {
                _currentGroupMode = (GroupMode)(((int)_currentGroupMode + 1) % Enum.GetValues(typeof(GroupMode)).Length);
                _collapsedGroups.Clear();
                RebuildCarouselItems();
                ScrollToSelected();
                SaveSessionState();
            }

            // F6 / F7: ajustar rate de práctica (-0.05x / +0.05x en [0.50x, 2.00x]); Shift+F6 reinicia a 1.00x
            if (IsKeyPressed(currentKeyboardState, Keys.F6))
            {
                bool shift = currentKeyboardState.IsKeyDown(Keys.LeftShift) || currentKeyboardState.IsKeyDown(Keys.RightShift);
                SetCustomRate(shift ? 1.0 : _starRate - 0.05);
            }
            else if (IsKeyPressed(currentKeyboardState, Keys.F7))
            {
                SetCustomRate(_starRate + 0.05);
            }

            int mouseScrollDelta = currentMouseState.ScrollWheelValue - _prevMouseState.ScrollWheelValue;
            var (_, _, carouselHitLeft) = GetAdaptiveSplit(_game.WindowWidth, _game.WindowHeight);
            if (!_showModsOverlay && mouseScrollDelta != 0 && currentMouseState.X >= carouselHitLeft &&
                !currentKeyboardState.IsKeyDown(Keys.LeftAlt) && !currentKeyboardState.IsKeyDown(Keys.RightAlt))
            {
                int steps = Math.Max(1, Math.Abs(mouseScrollDelta) / 120);
                _scrollOffset = Math.Clamp(_scrollOffset - Math.Sign(mouseScrollDelta) * steps, 0, MaxCarouselScroll);
                int panelH = _game.WindowHeight - CarouselTop - 40;
                if (_keyboardFocus < FirstVisibleCard || _keyboardFocus >= EndVisibleCard)
                    _keyboardFocus = CenterCarouselIndex(_scrollOffset, panelH, CardHeight, _carouselItems.Count);
            }

            if (_showModsOverlay)
            {
                // ESC o F1 para cerrar
                if (IsKeyPressed(currentKeyboardState, Keys.Escape) || IsKeyPressed(currentKeyboardState, Keys.F1))
                {
                    _showModsOverlay = false;
                }

                var layout = GetModsOverlayLayout(_game.WindowWidth, _game.WindowHeight);
                bool modClick = currentMouseState.LeftButton == ButtonState.Pressed && _prevMouseState.LeftButton == ButtonState.Released;
                if (modClick)
                {
                    if (layout.CloseButton.Contains(currentMouseState.Position))
                        _showModsOverlay = false;
                    else if (layout.RateMinus.Contains(currentMouseState.Position))
                        SetCustomRate(_starRate - 0.05);
                    else if (layout.RateReset.Contains(currentMouseState.Position))
                        SetCustomRate(1.0);
                    else if (layout.RatePlus.Contains(currentMouseState.Position))
                        SetCustomRate(_starRate + 0.05);
                }

                // Check clics en botones de mods
                for (int i = 0; i < AvailableMods.Length; i++)
                {
                    var mod = AvailableMods[i];
                    var btnRect = layout.ModButton(i);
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
                                _activeMods.RemoveAll(m => m is ManiaModHalfTime or ManiaModRateAdjust);
                            else if (mod.ModType == typeof(ManiaModHalfTime))
                                _activeMods.RemoveAll(m => m is ManiaModDoubleTime or ManiaModRateAdjust);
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
                bool leftClickNow = currentMouseState.LeftButton == ButtonState.Pressed && _prevMouseState.LeftButton == ButtonState.Released;
                if (leftClickNow && _songList?.SelectedDifficulty is { } activeDiff)
                {
                    if (_favButtonBounds.Contains(currentMouseState.Position))
                        ToggleFavorite(activeDiff);
                    else if (_practiceListButtonBounds.Contains(currentMouseState.Position))
                        TogglePracticeList(activeDiff);
                    else
                    {
                        for (int sIdx = 0; sIdx < _visibleScoreCards && sIdx < _selectedScores.Count; sIdx++)
                        {
                            if (_scoreCardBounds[sIdx].Contains(currentMouseState.Position))
                            {
                                OpenSavedScoreResults(_selectedScores[sIdx], _songList.SelectedBeatmapSet!, activeDiff);
                                break;
                            }
                        }
                    }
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
                    bool inCarousel = currentMouseState.X >= carouselHitLeft &&
                        currentMouseState.Y >= CarouselTop && currentMouseState.Y < carouselBottom;

                    // Right-click hold/drag: absolute scroll through the beatmap list (osu!stable style)
                    bool rightPressed = currentMouseState.RightButton == ButtonState.Pressed &&
                        _prevMouseState.RightButton == ButtonState.Released;
                    if (rightPressed && inCarousel)
                        _rightScrolling = true;
                    if (currentMouseState.RightButton == ButtonState.Released)
                        _rightScrolling = false;
                    if (_rightScrolling)
                    {
                        _scrollOffset = ComputeAbsoluteScroll(currentMouseState.Y, CarouselTop, carouselBottom, MaxCarouselScroll);
                        _keyboardFocus = CenterCarouselIndex(_scrollOffset, carouselBottom - CarouselTop, CardHeight, _carouselItems.Count);
                    }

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
                        {
                            _scrollOffset = ApplyDragScroll(_leftDragStartScroll, deltaY, CardHeight, MaxCarouselScroll);
                            _keyboardFocus = CenterCarouselIndex(_scrollOffset, carouselBottom - CarouselTop, CardHeight, _carouselItems.Count);
                        }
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
            if (item.IsGroupHeader && item.GroupKey != null)
            {
                if (!_collapsedGroups.Add(item.GroupKey))
                    _collapsedGroups.Remove(item.GroupKey);
                string key = item.GroupKey;
                RebuildCarouselItems();
                int headerIndex = _carouselItems.FindIndex(c => c.IsGroupHeader && c.GroupKey == key);
                if (headerIndex >= 0) { _keyboardFocus = headerIndex; ScrollToFocus(); }
                return;
            }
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

        private void JumpGroup(int direction)
        {
            if (_carouselItems.Count == 0) return;
            int start = _keyboardFocus >= 0 ? _keyboardFocus : 0;
            for (int step = 1; step <= _carouselItems.Count; step++)
            {
                int idx = (start + direction * step + _carouselItems.Count) % _carouselItems.Count;
                if (_carouselItems[idx].IsGroupHeader)
                {
                    _keyboardFocus = idx;
                    ScrollToFocus();
                    return;
                }
            }
        }

        private void HandleInput(KeyboardState keyboardState, double elapsed)
        {
            if (_songList == null) return;

            Keys arrow = keyboardState.IsKeyDown(Keys.Right) ? Keys.Right :
                keyboardState.IsKeyDown(Keys.Left) ? Keys.Left :
                keyboardState.IsKeyDown(Keys.Down) ? Keys.Down :
                keyboardState.IsKeyDown(Keys.Up) ? Keys.Up : Keys.None;
            _repeatRemaining -= elapsed;
            if (arrow != Keys.None && (arrow != _repeatingArrow || _repeatRemaining <= 0))
            {
                bool horizontal = arrow is Keys.Right or Keys.Left;
                _repeatRemaining = arrow != _repeatingArrow ? .28 : (horizontal ? .11 : .065);
                bool shiftHeld = keyboardState.IsKeyDown(Keys.LeftShift) || keyboardState.IsKeyDown(Keys.RightShift);
                if (horizontal && shiftHeld && _currentGroupMode != GroupMode.None)
                {
                    JumpGroup(arrow == Keys.Right ? 1 : -1);
                }
                else if (horizontal)
                {
                    bool hasDistinctFocus = _keyboardFocus >= 0 && _keyboardFocus < _carouselItems.Count &&
                        ShouldActivateFocusedOnHorizontalArrow(_keyboardFocus, _carouselItems.Count, IsCarouselSelected(_carouselItems[_keyboardFocus]));
                    if (hasDistinctFocus)
                    {
                        ActivateItem(_carouselItems[_keyboardFocus], playIfAlreadySelected: false);
                    }
                    else
                    {
                        if (arrow == Keys.Right) _songList.SelectNext();
                        else _songList.SelectPrevious();
                        RebuildCarouselItems();
                        ScrollToSelected();
                    }
                }
                else
                {
                    _keyboardFocus = MoveCarouselFocus(_keyboardFocus, _carouselItems.Count, arrow == Keys.Down ? 1 : -1);
                    ScrollToFocus();
                }
            }
            _repeatingArrow = arrow;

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
            if (_songList.AllBeatmapSets.Count >= 200 || _practiceIndex != null)
            {
                var sort = _currentSortMode switch
                {
                    SortMode.Title => Core.Library.LibrarySortMode.Title,
                    SortMode.Stars => Core.Library.LibrarySortMode.DifficultyAsc,
                    SortMode.BPM => Core.Library.LibrarySortMode.BpmDesc,
                    SortMode.Length => Core.Library.LibrarySortMode.LengthAsc,
                    _ => Core.Library.LibrarySortMode.Artist
                };
                _pendingQueryTask = _asyncQueryEngine.QueryAsync(
                    _songList.AllBeatmapSets,
                    _searchText,
                    _starRate,
                    sort,
                    _practiceIndex,
                    _songList.SelectedDifficulty?.Hash,
                    _songList.SelectedDifficulty?.FilePath,
                    _songList.SelectedBeatmapSet?.GroupKey,
                    _songList.SelectedDifficultyIndex);
                return;
            }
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
            _preparationStart = System.Diagnostics.Stopwatch.GetTimestamp();
            _scanIdleBeforeGameplay = Task.WhenAll(_game.SuspendLibraryForGameplay(), _mediaIdle,
                _preparedList ?? Task.CompletedTask);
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
                var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(_preparationStart);
                Console.WriteLine($"[Perf] Preparing Beatmap: {elapsed.TotalMilliseconds:F0}ms, audio={(audio?.InMemory == true ? "RAM" : "stream")}");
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
            // Only one sort/filter job at a time. Coalesce updates while navigating and
            // discard a stale result if the library, search, rate or sort changed.
            if (snapshot != null && snapshot != _appliedSnapshot &&
                (_preparedList == null || _preparedList.IsCompleted &&
                    _listRequest != (snapshot, _currentSortMode, _starRate, _searchText)))
            {
                var request = _listRequest = (snapshot, _currentSortMode, _starRate, _searchText);
                _preparedList = Task.Run(() => PrepareList(request.Source, request.Sort, request.Rate, request.Query));
            }
            if (_preparedList is { IsFaulted: true } failed)
            {
                _game.Notify("No se pudo ordenar la biblioteca.", NoticeKind.Error, failed.Exception!.GetBaseException());
                _appliedSnapshot = _listRequest.Source;
                _preparedList = null;
                _isScanning = false;
            }
            if (snapshot != null && !ReferenceEquals(snapshot, _appliedSnapshot) &&
                _preparedList is { IsCompletedSuccessfully: true } ready &&
                _listRequest == (snapshot, _currentSortMode, _starRate, _searchText) &&
                (_isScanning || (!_leftPressedInCarousel && !_rightScrolling && _repeatingArrow == Keys.None &&
                    Math.Abs(_smoothScrollOffset - _scrollOffset) < .15f)))
            {
                var selection = _songList.SelectedDifficulty;
                string? path = selection?.FilePath ?? _game.SongSelectState.SelectedDifficultyPath;
                string? hash = selection?.Hash ?? _game.SongSelectState.SelectedDifficultyHash;
                CarouselItem? focused = _keyboardFocus >= 0 && _keyboardFocus < _carouselItems.Count
                    ? _carouselItems[_keyboardFocus] : null;
                int anchorIndex = _carouselItems.Count == 0 ? -1 : Math.Min(FirstVisibleCard, _carouselItems.Count - 1);
                CarouselItem? anchor = anchorIndex < 0 ? null : _carouselItems[anchorIndex];
                float scroll = _scrollOffset;
                float smoothScroll = _smoothScrollOffset;
                _songList = ready.Result;
                _preparedList = null;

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
                if (_preparedList == null) _isScanning = false;
                if (scan.Exception is { } error)
                    _game.Notify("No se pudo actualizar la biblioteca de mapas.", NoticeKind.Error, error.GetBaseException());
            }

            if (_songList.AllBeatmapSets.Count > 0 && _game.LibraryIndex.TakeBackgroundWarning())
                _game.Notify("La biblioteca se está completando en segundo plano. Un disco lento puede afectar los menús; el proceso se pausa antes de jugar.", NoticeKind.Warning);
        }

        private int FindCarouselItem(CarouselItem? previous) => previous is not { } old ? -1 : _carouselItems.FindIndex(item =>
            item.IsSetHeader == old.IsSetHeader && (item.IsSetHeader
                ? item.Set != null && old.Set != null && item.Set.GroupKey == old.Set.GroupKey
                : string.Equals(item.Difficulty?.FilePath, old.Difficulty?.FilePath, StringComparison.OrdinalIgnoreCase)));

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

        internal static SongList PrepareList(IReadOnlyList<BeatmapSet> source, SortMode sort, double rate, string query)
        {
            var sets = new List<BeatmapSet>(source);
            switch (sort)
            {
                case SortMode.Artist:
                    sets = sets.OrderBy(set => set.DisplayArtist, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(set => set.DisplayTitle, StringComparer.OrdinalIgnoreCase).ToList();
                    break;
                case SortMode.Title:
                    sets.Sort((a, b) => string.Compare(a.DisplayTitle, b.DisplayTitle, StringComparison.OrdinalIgnoreCase));
                    break;
                case SortMode.Creator:
                    sets = sets.OrderBy(set => set.Creator, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(set => set.DisplayTitle, StringComparer.OrdinalIgnoreCase).ToList();
                    break;
                case SortMode.Stars:
                    sets = sets.OrderByDescending(set => set.MaxStarsAt(rate)).ToList();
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
                case SortMode.Keys:
                    sets = sets.OrderBy(set => set.Difficulties.Count > 0 ? set.Difficulties.Max(d => d.KeyCount) : 0)
                        .ThenBy(set => set.DisplayTitle, StringComparer.OrdinalIgnoreCase).ToList();
                    break;
            }

            var list = new SongList();
            list.LoadBeatmapSets(sets);
            list.SearchRate = rate;
            if (query.Length != 0) list.SearchQuery = query;
            return list;
        }

        private void ApplySorting()
        {
            if (_songList == null) return;
            var selectedDiffPath = _songList.SelectedDifficulty?.FilePath;
            _songList = PrepareList(_songList.AllBeatmapSets, _currentSortMode, _starRate, _searchText);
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
                    ofd.Filter = "Nullscent / osu! (*.osz;*.osk;*.nsr;*.osr)|*.osz;*.osk;*.nsr;*.osr|Replays (*.nsr;*.osr)|*.nsr;*.osr|Beatmaps (*.osz)|*.osz|Skins (*.osk)|*.osk|All files (*.*)|*.*";
                    ofd.Multiselect = true;

                    if (ofd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        Console.WriteLine($"[SongSelectScreen] User selected {ofd.FileNames.Length} files for import");
                        foreach (var file in ofd.FileNames)
                        {
                            string ext = System.IO.Path.GetExtension(file);
                            if (ext.Equals(".nsr", StringComparison.OrdinalIgnoreCase) || ext.Equals(".osr", StringComparison.OrdinalIgnoreCase))
                                Volatile.Write(ref _pendingReplayImportPath, file);
                            else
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
            if (_fontRenderer == null)
                return;

            UiContext ui = _game.Ui;
            var palette = ui.Theme.Colors;
            _graphicsDevice.Clear(palette.Canvas);

            _spriteBatch.Begin();

            if (_isScanning)
            {
                DrawScanningScreen(ui);
            }
            else if (_songList != null)
            {
                DrawSongSelectUI(ui);

                if (_showModsOverlay)
                {
                    DrawModsOverlay(ui, _game.WindowWidth, _game.WindowHeight);
                }
            }

            if (_pendingGameplay != null)
            {
                ui.Font.DrawBox(new Rectangle(0, 0, _game.WindowWidth, _game.WindowHeight), Color.Black * _outgoingFade);
                ui.Use(UiType.Title);
                ui.Font.DrawTextCentered("Preparing beatmap…", _game.WindowWidth / 2,
                    _game.WindowHeight / 2, Color.White * _outgoingFade);
            }
            else if (_loadError != null)
            {
                ui.Use(UiType.Lead);
                ui.Font.DrawTextCentered(_loadError, _game.WindowWidth / 2, 64, palette.Error);
            }

            _spriteBatch.End();
        }

        private void DrawScanningScreen(UiContext ui)
        {
            var palette = ui.Theme.Colors;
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

            ui.Use(UiType.Lead);
            ui.Font.DrawTextCentered(title, centerX, centerY - 34, palette.Text, 1.2f);
            ui.Font.DrawTextCentered(details, centerX, centerY + 2, palette.Secondary, 0.84f);

            int barWidth = Math.Clamp(_game.WindowWidth - 100, 160, 520);
            int barHeight = 8;
            int barX = centerX - barWidth / 2;
            int barY = centerY + 28;
            ui.Font.DrawBox(new Rectangle(barX, barY, barWidth, barHeight), palette.Panel);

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
                ui.Font.DrawBox(new Rectangle(fillX, barY, fillWidth, barHeight), palette.Accent);
        }

        private static string FormatDuration(TimeSpan duration)
        {
            if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
            return duration.TotalHours >= 1
                ? $"{(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}"
                : $"{(int)duration.TotalMinutes:00}:{duration.Seconds:00}";
        }

        private void DrawSongSelectUI(UiContext ui)
        {
            if (_songList == null)
                return;

            var palette = ui.Theme.Colors;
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
            DrawBeatmapList(ui);

            // Panel izquierdo: Metadata (desliza desde la izquierda)
            DrawMetadataPanel(ui, screenWidth, screenHeight, leftOffset);

            // Barra superior: Búsqueda (desliza desde arriba)
            DrawSearchBar(ui, screenWidth, topOffset);

            // Footer: Controles (desliza desde abajo)
            DrawFooter(ui, screenWidth, screenHeight, bottomOffset);
            if (_game.LibraryIndex.ShowIndexingProgress)
            {
                var progress = _game.BeatmapScanProgress;
                string status = progress.Phase == BeatmapScanPhase.Rating
                    ? $"Estrellas: {progress.Current:N0}/{progress.Total:N0}" + (progress.EstimatedRemaining is { } eta
                        ? $" · ~{FormatDuration(eta)} restantes" : "")
                    : $"Actualizando biblioteca: {progress.Current:N0} mapas revisados";
                ui.Use(UiType.Section);
                ui.Font.DrawText(status, 18, screenHeight - 53, palette.Secondary);
            }
        }

        private void DrawBeatmapList(UiContext ui)
        {
            if (_songList == null) return;
            int cardHeight = ui.Theme.Metrics.CardHeight;
            for (int i = FirstVisibleCard; i < EndVisibleCard; i++)
            {
                var item = _carouselItems[i];
                var bounds = CarouselBounds(item, i, cardHeight);
                if (bounds.Y >= _game.WindowHeight - 40) break;
                bool selected = IsCarouselSelected(item);
                if (item.IsGroupHeader)
                    DrawCarouselGroupHeader(ui, item.GroupLabel ?? "", item.GroupKey ?? "", item.GroupCount, bounds, item.Hover, item.Focus);
                else if (item.IsSetHeader)
                    DrawCarouselSetHeader(ui, item.Set!, bounds, selected, item.Hover, item.Focus);
                else
                    DrawCarouselDifficultyItem(ui, item.Difficulty!, bounds, selected, item.Hover, item.Focus);
            }
        }

        private void DrawCarouselGroupHeader(UiContext ui, string label, string key, int count, Rectangle bounds, float hover, float focus)
        {
            var palette = ui.Theme.Colors;
            bool collapsed = _collapsedGroups.Contains(key);
            var bar = new Rectangle(bounds.X, bounds.Y + 6, bounds.Width, Math.Max(28, bounds.Height - 12));
            Color fill = focus > 0.1f ? palette.Focus : hover > 0.1f ? palette.Hover : palette.Control;
            ui.Font.DrawBox(bar, fill);
            ui.Font.DrawBoxBorder(bar, focus > 0.1f ? palette.Accent : palette.Outline, focus > 0.1f ? 2 : 1);
            ui.Font.DrawBox(new Rectangle(bar.X, bar.Y, 4, bar.Height), palette.Accent);

            ui.Use(UiType.Section);
            string glyph = collapsed ? "▸ " : "▾ ";
            ui.Font.DrawText(ui.Font.FitText(glyph + label, Math.Max(40, bar.Width - 88)), bar.X + 14, bar.Y + (bar.Height - 16) / 2, palette.AccentText);
            ui.Use(UiType.Label);
            ui.Font.DrawTextRight($"{count}", bar.Right - 14, bar.Y + (bar.Height - 14) / 2, palette.Secondary);
        }

        private void DrawCarouselSetHeader(UiContext ui, BeatmapSet set, Rectangle bounds, bool isSelected, float hover, float focus)
        {
            var palette = ui.Theme.Colors;
            Color titleColor = UiCard.Draw(ui, bounds, isSelected, hover, focus);
            Color artistColor = isSelected ? palette.Secondary : palette.Muted;
            int textWidth = Math.Max(40, bounds.Width - 95);

            ui.Use(UiType.Body);
            ui.Font.DrawText(ui.Font.FitText(set.DisplayTitle, textWidth), bounds.X + 15, bounds.Y + 8, titleColor);
            ui.Use(UiType.Label);
            ui.Font.DrawText(ui.Font.FitText(set.DisplayArtist, textWidth), bounds.X + 15, bounds.Y + 28, artistColor);

            if (set.MaxStarsAt(_starRate) is double stars)
            {
                ui.Use(UiType.Section);
                ui.Font.DrawTextRight(FormatStars(stars), bounds.Right - 15, bounds.Y + 18, palette.Rating);
            }
        }

        private void DrawCarouselDifficultyItem(UiContext ui, BeatmapDifficulty diff, Rectangle bounds, bool isSelected, float hover, float focus)
        {
            var palette = ui.Theme.Colors;
            Color titleColor = UiCard.Draw(ui, bounds, isSelected, hover, focus);
            var key = (diff.KeyCount, diff.BPM, diff.OverallDifficulty, diff.HPDrainRate);
            if (!_rowLabels.TryGetValue(key, out var labels))
            {
                if (_rowLabels.Count >= 128) _rowLabels.Clear();
                _rowLabels[key] = labels = ($"[{diff.KeyCount}K] ", $"BPM: {diff.BPM:F0}  OD: {diff.OverallDifficulty:F1}  HP: {diff.HPDrainRate:F1}");
            }
            string keyText = labels.Keys;
            ui.Use(UiType.Section);
            ui.Font.DrawText(keyText, bounds.X + 15, bounds.Y + 8, isSelected ? palette.Highlight : palette.Secondary);
            int nameX = bounds.X + 18 + (int)MathF.Ceiling(ui.Font.MeasureText(keyText).X);
            ui.Font.DrawText(ui.Font.FitText(diff.DifficultyName, Math.Max(30, bounds.Right - 76 - nameX)), nameX, bounds.Y + 8, titleColor);

            ui.Use(UiType.Label);
            ui.Font.DrawText(ui.Font.FitText(labels.Stats,
                Math.Max(40, bounds.Width - 95)), bounds.X + 15, bounds.Y + 28, isSelected ? palette.Secondary : palette.Muted);

            ui.Use(UiType.Section);
            ui.Font.DrawTextRight(FormatStars(diff.StarRatings?.AtRate(_starRate)), bounds.Right - 15, bounds.Y + 18, palette.Rating);
        }

        // Bounded by visible work, independent of library size. Key by values so rating
        // updates and rate changes never need an explicit invalidation pass.
        private readonly Dictionary<double, string> _starLabels = new();
        private readonly Dictionary<(int, double, float, float), (string Keys, string Stats)> _rowLabels = new();
        private (int Keys, string Name, double Bpm, int Length, int Objects, float Od, float Hp) _details;
        private string _nameLabel = "", _statsLabel = "", _odLabel = "", _hpLabel = "";
        private readonly Dictionary<(SortMode, GroupMode), string> _sortGroupLabels = new();
        private readonly (LocalScore? Score, string Text, string Grade)[] _rankLabels = new (LocalScore?, string, string)[3];
        private readonly Rectangle[] _scoreCardBounds = new Rectangle[3];
        private int _visibleScoreCards;
        private Rectangle _favButtonBounds;
        private Rectangle _practiceListButtonBounds;

        private string FormatStars(double? stars)
        {
            if (stars is not double rating) return "—★";
            if (_starLabels.TryGetValue(rating, out var label)) return label;
            if (_starLabels.Count >= 512) _starLabels.Clear();
            return _starLabels[rating] = $"{rating:F2}★";
        }

        private void DrawMetadataPanel(UiContext ui, int screenWidth, int screenHeight, int offsetX)
        {
            if (_songList == null)
                return;

            var palette = ui.Theme.Colors;
            int panelX = 20 + offsetX;
            var (panelWidth, _, _) = GetAdaptiveSplit(screenWidth, screenHeight);
            int panelHeight = screenHeight - 120;
            int panelY = 80;

            var panelRect = new Rectangle(panelX, panelY, panelWidth, panelHeight);
            ui.Font.DrawBox(panelRect, palette.Panel);
            ui.Font.DrawBoxBorder(panelRect, Color.White * 0.1f, 1);

            var selectedSet = _songList.SelectedBeatmapSet;
            if (selectedSet == null)
            {
                ui.Use(UiType.Lead);
                ui.Font.DrawTextCentered("No beatmap selected", panelX + panelWidth / 2, panelY + panelHeight / 2, palette.Secondary);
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
                ui.Font.DrawBoxBorder(destRect, palette.Accent * 0.7f, 2);
                y += imgH + 15;
            }

            // Título y artista
            ui.Use(UiType.SongTitle);
            ui.Font.DrawText(ui.Font.FitText(selectedSet.DisplayTitle, panelWidth - 40), x, y, palette.Text);
            y += 26;
            ui.Use(UiType.Body);
            ui.Font.DrawText(ui.Font.FitText(selectedSet.DisplayArtist, panelWidth - 40), x, y, palette.Secondary);
            y += 24;

            // Metadata de la dificultad seleccionada
            var selectedDiff = _songList.SelectedDifficulty;
            if (selectedDiff != null)
            {
                ui.Use(UiType.Lead);
                double effectiveBpm = selectedDiff.BPM * _starRate;
                int effectiveLength = (int)Math.Round(selectedDiff.Length / Math.Max(0.5, _starRate));
                var details = (selectedDiff.KeyCount, selectedDiff.DifficultyName, effectiveBpm, effectiveLength,
                    selectedDiff.ObjectCount, selectedDiff.OverallDifficulty, selectedDiff.HPDrainRate);
                if (_details != details)
                {
                    _details = details;
                    _nameLabel = $"{_details.Keys}K · {_details.Name}";
                    string rateSuffix = Math.Abs(_starRate - 1.0) >= 0.005 ? $"   |   Rate: {_starRate:0.00}x" : "";
                    _statsLabel = $"BPM: {_details.Bpm:F0}   |   Length: {FormatTime(_details.Length)}   |   Objects: {_details.Objects}{rateSuffix}";
                    _odLabel = $"{_details.Od:F1}";
                    _hpLabel = $"{_details.Hp:F1}";
                }
                ui.Font.DrawText(ui.Font.FitText(_nameLabel, panelWidth - 118), x, y, palette.AccentText);
                ui.Font.DrawTextRight(FormatStars(selectedDiff.StarRatings?.AtRate(_starRate)), panelX + panelWidth - 20, y, palette.Rating);
                y += 30;

                ui.Use(UiType.Section);
                ui.Font.DrawText("DIFFICULTY STATS:", x, y, palette.AccentText);
                y += 20;

                // Dibujar barras de progreso para OD y HP adaptadas al ancho del panel (sin desbordar en 800x600)
                int innerWidth = Math.Max(160, panelWidth - 40);
                int halfWidth = (innerWidth - 16) / 2;
                int statBarW = Math.Clamp(halfWidth - 74, 48, 140);
                int statBarH = 10;
                int hpStartX = x + halfWidth + 16;

                // BPM y Duración
                ui.Use(UiType.Label);
                ui.Font.DrawText(ui.Font.FitText(_statsLabel, innerWidth), x, y, palette.Secondary);
                y += 18;

                // Overall Difficulty (OD)
                ui.Font.DrawText("OD", x, y, palette.Secondary);
                var odBgRect = new Rectangle(x + 30, y + 3, statBarW, statBarH);
                ui.Font.DrawBox(odBgRect, palette.Track);
                var odFillRect = new Rectangle(x + 30, y + 3, (int)(statBarW * Math.Clamp(selectedDiff.OverallDifficulty / 10.0, 0.0, 1.0)), statBarH);
                ui.Font.DrawBox(odFillRect, palette.Accent);
                ui.Font.DrawText(_odLabel, x + 30 + statBarW + 8, y, palette.Text);

                // HP Drain
                ui.Font.DrawText("HP", hpStartX, y, palette.Secondary);
                var hpBgRect = new Rectangle(hpStartX + 30, y + 3, statBarW, statBarH);
                ui.Font.DrawBox(hpBgRect, palette.Track);
                var hpFillRect = new Rectangle(hpStartX + 30, y + 3, (int)(statBarW * Math.Clamp(selectedDiff.HPDrainRate / 10.0, 0.0, 1.0)), statBarH);
                ui.Font.DrawBox(hpFillRect, palette.Highlight);
                ui.Font.DrawText(_hpLabel, hpStartX + 30 + statBarW + 8, y, palette.Text);

                y += 24;

                // Botones pulsables de Favorito y Lista de práctica (tamaño destacado)
                int panelBottom = panelY + panelHeight - 10;
                var mousePos = _game.GetUiMouseState().Position;
                bool isFav = PracticeCollectionsStore.Instance.IsFavorite(selectedDiff);
                bool inPractice = PracticeCollectionsStore.Instance.IsInList(PracticeCollectionsStore.DefaultPracticeList, selectedDiff);
                int actionBtnW = Math.Max(110, (innerWidth - 12) / 2);
                int actionBtnH = 34;
                if (y + actionBtnH <= panelBottom)
                {
                    _favButtonBounds = new Rectangle(x, y, actionBtnW, actionBtnH);
                    _practiceListButtonBounds = new Rectangle(x + actionBtnW + 12, y, actionBtnW, actionBtnH);
                    bool favHovered = _favButtonBounds.Contains(mousePos);
                    bool pracHovered = _practiceListButtonBounds.Contains(mousePos);
                    UiButton.Draw(ui, _favButtonBounds, isFav ? "★ Favorito" : "☆ Favorito",
                        active: isFav, hovered: favHovered, role: UiType.Section);
                    ui.Font.DrawBoxBorder(_favButtonBounds, isFav || favHovered ? palette.Accent : palette.Outline, isFav || favHovered ? 2 : 1);
                    UiButton.Draw(ui, _practiceListButtonBounds, inPractice ? "✓ En Práctica" : "+ Lista Práctica",
                        active: inPractice, hovered: pracHovered, role: UiType.Section);
                    ui.Font.DrawBoxBorder(_practiceListButtonBounds, inPractice || pracHovered ? palette.Accent : palette.Outline, inPractice || pracHovered ? 2 : 1);
                    y += actionBtnH + 12;
                }
                else
                {
                    _favButtonBounds = Rectangle.Empty;
                    _practiceListButtonBounds = Rectangle.Empty;
                }

                // Rankings locales clicables (abren pantalla completa de Results)
                _visibleScoreCards = 0;
                if (y + 20 > panelBottom) return;
                ui.Use(UiType.Section);
                ui.Font.DrawText(_settings.GameplayRuleset == ManiaGameplayRuleset.Stable
                    ? "LOCAL RANKINGS · SCOREV1 (clic para ver detalles):" : "LOCAL RANKINGS · NORMALIZED (clic para ver detalles):", x, y, palette.AccentText);
                y += 22;

                var localScores = _selectedScores;
                if (localScores.Count == 0)
                {
                    if (y + 14 <= panelBottom)
                    {
                        ui.Use(UiType.Label);
                        ui.Font.DrawText(ui.Font.FitText("Sin registros aún (juega este mapa para guardar un récord)", innerWidth), x, y, palette.Muted);
                    }
                }
                else
                {
                    int cardH = 36;
                    int displayCount = Math.Min(3, localScores.Count);
                    for (int i = 0; i < displayCount; i++)
                    {
                        if (y + cardH > panelBottom) break;
                        var score = localScores[i];
                        ref var rank = ref _rankLabels[i];
                        if (rank.Score != score)
                        {
                            string modsStr = score.Mods == "None" ? "" : $" +{score.Mods}";
                            rank = (score, $"#{i + 1}  {score.Score:N0}  ·  {score.Accuracy:F2}%  ·  {score.MaxCombo}x{modsStr}", score.Grade);
                        }

                        var cardRect = new Rectangle(x, y, innerWidth, cardH);
                        _scoreCardBounds[i] = cardRect;
                        _visibleScoreCards = i + 1;
                        bool cardHovered = cardRect.Contains(mousePos);
                        ui.Font.DrawBox(cardRect, cardHovered ? palette.Hover : palette.Control);
                        ui.Font.DrawBoxBorder(cardRect, cardHovered ? palette.Accent : palette.Outline, cardHovered ? 2 : 1);

                        Color gradeColor = score.Grade.Contains("SS") || score.Grade.Contains("S") ? palette.Rating : palette.Secondary;
                        if (score.Grade.Contains("XH") || score.Grade.Contains("SH")) gradeColor = palette.Highlight;

                        ui.Use(UiType.Section);
                        ui.Font.DrawText(rank.Grade, cardRect.X + 10, cardRect.Y + 9, gradeColor);
                        ui.Use(UiType.Label);
                        ui.Font.DrawText(ui.Font.FitText(rank.Text, Math.Max(60, innerWidth - 110)), cardRect.X + 46, cardRect.Y + 10, palette.Text);
                        ui.Font.DrawTextRight("Ver >", cardRect.Right - 10, cardRect.Y + 10, cardHovered ? palette.AccentText : palette.Secondary);
                        y += cardH + 6;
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
            int sortX = Math.Max(modsRect.Right + 16, screenWidth - 540);
            int searchX = Math.Max(sortX + 225, screenWidth - 300);
            return (importRect, modsRect, sortX, searchX);
        }

        private void DrawSearchBar(UiContext ui, int screenWidth, int offsetY)
        {
            var palette = ui.Theme.Colors;
            int barHeight = 60;
            var barRect = new Rectangle(0, offsetY, screenWidth, barHeight);
            ui.Font.DrawBox(barRect, palette.Bar);

            bool compact = ui.Scale.Compact;
            var (importButtonRect, modsButtonRect, sortX, searchX) = GetTopBarLayout(screenWidth, offsetY);

            // Logo/título
            ui.Use(compact ? UiType.Lead : UiType.Heading);
            ui.Font.DrawText("Nullscent", compact ? 14 : 20, 16 + offsetY, palette.AccentText);

            var mouseState = _game.GetUiMouseState();
            UiType buttonRole = compact ? UiType.Section : UiType.Body;

            // Botón de Importar (.osz)
            bool isImportHovered = importButtonRect.Contains(mouseState.X, mouseState.Y);
            UiButton.Draw(ui, importButtonRect, "Import .osz", active: true, hovered: isImportHovered, role: buttonRole);
            if (isImportHovered) ui.Font.DrawBoxBorder(importButtonRect, palette.OnAccent, 2);

            // Botón de Mods
            bool isModsHovered = modsButtonRect.Contains(mouseState.X, mouseState.Y);
            string modsText = _activeMods.Count > 0 ? $"Mods ({_activeMods.Count})" : "Mods (F1)";
            UiButton.Draw(ui, modsButtonRect, modsText, active: _showModsOverlay, hovered: isModsHovered, role: buttonRole);

            // Búsqueda con tamaño de fuente controlado para evitar desbordes
            ui.Use(buttonRole);
            string searchDisplay = string.IsNullOrEmpty(_searchText) ? "keys=4 tag:SV" : _searchText;
            Color searchColor = string.IsNullOrEmpty(_searchText) ? palette.Muted : palette.Text;

            var sortKey = (_currentSortMode, _currentGroupMode);
            if (!_sortGroupLabels.TryGetValue(sortKey, out var sortText))
                _sortGroupLabels[sortKey] = sortText = _currentGroupMode == GroupMode.None
                    ? $"F3:{_currentSortMode} · F4:Grupo"
                    : $"F3:{_currentSortMode} · F4:{_currentGroupMode}";
            string sortLabel = ui.Font.FitText(sortText, Math.Max(40, searchX - sortX - 8));
            ui.Font.DrawText(sortLabel, sortX, 20 + offsetY, palette.AccentText);
            string searchPrefix = "Search: ";
            ui.Font.DrawText(searchPrefix, searchX, 20 + offsetY, palette.Secondary);
            int prefixWidth = (int)MathF.Ceiling(ui.Font.MeasureText(searchPrefix).X) + 4;
            string truncatedSearch = ui.Font.FitText(searchDisplay, Math.Max(30, screenWidth - searchX - prefixWidth - 12));
            ui.Font.DrawText(truncatedSearch, searchX + prefixWidth, 20 + offsetY, searchColor);
        }

        private void DrawFooter(UiContext ui, int screenWidth, int screenHeight, int offsetY)
        {
            var palette = ui.Theme.Colors;
            int footerY = screenHeight - 40 + offsetY;
            var footerRect = new Rectangle(0, footerY, screenWidth, 40);
            ui.Font.DrawBox(footerRect, palette.Bar);

            ui.Use(ui.Scale.Compact ? UiType.Caption : UiType.Hint);
            string controls = ui.Font.FitText("← / → Songs   ↑ / ↓ Browse   F2 Random   F3 Sort   F4 Group   Enter Play   Esc Back", Math.Max(120, screenWidth - 24));
            ui.Font.DrawTextCentered(controls, screenWidth / 2, footerY + 12, palette.Secondary);
        }

        private bool IsKeyPressed(KeyboardState current, Keys key)
        {
            return current.IsKeyDown(key) && _previousKeyboardState.IsKeyUp(key);
        }

        internal readonly record struct ModsOverlayLayout(
            Rectangle Panel,
            int Cols,
            int BtnW,
            int BtnH,
            int GapX,
            int GapY,
            int GridStartX,
            int GridStartY,
            Rectangle RateMinus,
            Rectangle RateReset,
            Rectangle RatePlus,
            Rectangle CloseButton)
        {
            public Rectangle ModButton(int index)
            {
                int col = index % Cols;
                int row = index / Cols;
                return new Rectangle(GridStartX + col * (BtnW + GapX), GridStartY + row * (BtnH + GapY), BtnW, BtnH);
            }
        }

        internal static ModsOverlayLayout GetModsOverlayLayout(int screenWidth, int screenHeight)
        {
            const int cols = 3;
            int rows = (AvailableMods.Length + cols - 1) / cols;
            bool compact = screenHeight < 660;
            int panelW = Math.Min(screenWidth - 40, 600);
            int btnW = Math.Min(160, (panelW - 80) / cols);
            int btnH = compact ? 58 : 68;
            int gapX = 18;
            int gapY = compact ? 10 : 14;
            int headerH = compact ? 58 : 68;
            int gridH = rows * btnH + (rows - 1) * gapY;
            int rateH = 32;
            int closeH = 36;
            int panelH = headerH + gridH + 18 + rateH + 14 + closeH + 18;
            int panelX = (screenWidth - panelW) / 2;
            int panelY = Math.Max(12, (screenHeight - panelH) / 2);

            int gridStartX = panelX + (panelW - (cols * btnW + (cols - 1) * gapX)) / 2;
            int gridStartY = panelY + headerH;

            int rateY = gridStartY + gridH + 18;
            int resetW = 122;
            int stepW = 72;
            int rateGap = 10;
            int rateTotalW = stepW * 2 + resetW + rateGap * 2;
            int rateStartX = panelX + (panelW - rateTotalW) / 2;

            var minus = new Rectangle(rateStartX, rateY, stepW, rateH);
            var reset = new Rectangle(rateStartX + stepW + rateGap, rateY, resetW, rateH);
            var plus = new Rectangle(rateStartX + stepW + rateGap + resetW + rateGap, rateY, stepW, rateH);
            var close = new Rectangle(panelX + (panelW - 156) / 2, rateY + rateH + 14, 156, closeH);

            return new ModsOverlayLayout(
                new Rectangle(panelX, panelY, panelW, panelH),
                cols, btnW, btnH, gapX, gapY, gridStartX, gridStartY,
                minus, reset, plus, close);
        }

        internal void SetCustomRate(double targetRate)
        {
            double clamped = Math.Clamp(Math.Round(targetRate, 2), 0.50, 2.00);
            _activeMods.RemoveAll(m => m is ManiaModRateAdjust or ManiaModDoubleTime or ManiaModHalfTime);
            if (Math.Abs(clamped - 1.0) >= 0.005)
                _activeMods.Add(new ManiaModRateAdjust(clamped));

            double rate = ManiaModRate.From(_activeMods);
            if (Math.Abs(_starRate - rate) >= 1e-6)
            {
                _starRate = rate;
                if (_songList != null) _songList.SearchRate = rate;
                if (_currentSortMode == SortMode.Stars || _currentGroupMode == GroupMode.Stars || !string.IsNullOrWhiteSpace(_searchText))
                    ApplySorting();
                SaveSessionState();
            }
        }

        private void ToggleFavorite(BeatmapDifficulty diff)
        {
            bool added = PracticeCollectionsStore.Instance.ToggleFavorite(diff);
            _game.Notify(added ? "Añadido a Favoritos" : "Quitado de Favoritos");
            if (_currentGroupMode == GroupMode.Favorites)
            {
                RebuildCarouselItems();
                ScrollToSelected();
            }
        }

        private void TogglePracticeList(BeatmapDifficulty diff)
        {
            bool added = PracticeCollectionsStore.Instance.ToggleInList(PracticeCollectionsStore.DefaultPracticeList, diff);
            _game.Notify(added ? $"Añadido a '{PracticeCollectionsStore.DefaultPracticeList}'" : $"Quitado de '{PracticeCollectionsStore.DefaultPracticeList}'");
            if (_currentGroupMode == GroupMode.Collections)
            {
                RebuildCarouselItems();
                ScrollToSelected();
            }
        }

        private void ImportAndPlayReplay(string replayPath)
        {
            try
            {
                var replay = System.IO.Path.GetExtension(replayPath).Equals(".osr", StringComparison.OrdinalIgnoreCase)
                    ? Rulesets.Mania.Replays.OsrReplayDecoder.Load(replayPath)
                    : Rulesets.Mania.Replays.NsrReplayCodec.Load(replayPath);

                BeatmapDifficulty? target = null;
                if (_songList != null && !string.IsNullOrWhiteSpace(replay.BeatmapHash) && _songList.TrySelectDifficultyByHash(replay.BeatmapHash))
                    target = _songList.SelectedDifficulty;
                target ??= _songList?.SelectedDifficulty;

                if (target == null || !System.IO.File.Exists(target.FilePath))
                {
                    _game.Notify("Replay importado, pero no se encontró el mapa correspondiente en tu biblioteca.", NoticeKind.Warning);
                    return;
                }

                SaveSessionState();
                _audioEngine.Stop();
                var mods = Rulesets.Mania.UI.ManiaResultsScreen.BuildModsFromReplay(replay);
                var parsed = BeatmapParser.Parse(target.FilePath);
                parsed.UseLegacyTempo = _settings.GameplayRuleset == ManiaGameplayRuleset.Stable;
                var prepared = PreparedManiaMap.From(parsed, mods);
                var gameplay = new ManiaGameplayScreen(_game, _graphicsDevice, _spriteBatch, _stateManager,
                    _audioEngine, _inputManager, _hitSoundPlayer, _settings, prepared, mods)
                {
                    ExternalReplay = replay
                };
                _stateManager.ChangeState(GameState.Gameplay, gameplay);
            }
            catch (Exception ex)
            {
                _game.Notify("No se pudo abrir el replay.", NoticeKind.Error, ex);
            }
        }

        private void OpenSavedScoreResults(LocalScore score, BeatmapSet set, BeatmapDifficulty diff)
        {
            SaveSessionState();
            _audioEngine.Stop();
            var results = new Rulesets.Mania.UI.ManiaResultsScreen(
                _game, _graphicsDevice, _spriteBatch, _stateManager,
                _audioEngine, _inputManager, _settings, score, set, diff);
            _stateManager.ChangeState(GameState.Results, results);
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

        private void DrawModsOverlay(UiContext ui, int screenWidth, int screenHeight)
        {
            var palette = ui.Theme.Colors;

            // Fondo negro semi-transparente para toda la pantalla
            ui.Font.DrawBox(new Rectangle(0, 0, screenWidth, screenHeight), new Color(0, 0, 0, 150));

            var layout = GetModsOverlayLayout(screenWidth, screenHeight);
            var panelRect = layout.Panel;
            ui.Font.DrawBox(panelRect, palette.Dialog);
            ui.Font.DrawBoxBorder(panelRect, palette.Accent, 4);

            ui.Use(UiType.Banner);
            ui.Font.DrawTextCentered("MODIFIERS (Click to toggle)", panelRect.Center.X, panelRect.Y + 28, palette.Text);

            var mouseState = _game.GetUiMouseState();
            var mPos = mouseState.Position;

            for (int i = 0; i < AvailableMods.Length; i++)
            {
                var mod = AvailableMods[i];
                var btnRect = layout.ModButton(i);
                bool isHovered = btnRect.Contains(mPos);
                bool isActive = _activeMods.Any(m => m.GetType() == mod.ModType);

                Color bgColor = isActive ? palette.Accent : (isHovered ? palette.Hover : palette.Control);
                Color borderColor = isActive ? palette.Highlight : (isHovered ? palette.Accent : palette.Outline);
                Color textColor = isActive ? palette.OnAccent : (isHovered ? palette.Text : palette.Secondary);

                ui.Font.DrawBox(btnRect, bgColor);
                ui.Font.DrawBoxBorder(btnRect, borderColor, 2);

                ui.Use(UiType.Mod);
                ui.Font.DrawTextCentered(mod.Acronym, btnRect.Center.X, btnRect.Y + (int)(btnRect.Height * 0.34f), textColor);

                ui.Use(UiType.Body);
                ui.Font.DrawTextCentered(mod.Name, btnRect.Center.X, btnRect.Y + (int)(btnRect.Height * 0.72f), textColor * 0.9f);
            }

            UiButton.Draw(ui, layout.RateMinus, "-0.05x", active: false, hovered: layout.RateMinus.Contains(mPos), role: UiType.Label);
            UiButton.Draw(ui, layout.RateReset, $"Rate {_starRate:0.00}x", active: Math.Abs(_starRate - 1.0) >= 0.005, hovered: layout.RateReset.Contains(mPos), role: UiType.Label);
            UiButton.Draw(ui, layout.RatePlus, "+0.05x", active: false, hovered: layout.RatePlus.Contains(mPos), role: UiType.Label);

            bool isCloseHovered = layout.CloseButton.Contains(mPos);
            UiButton.Draw(ui, layout.CloseButton, "Close (ESC)", active: isCloseHovered, hovered: isCloseHovered, role: UiType.Lead);
            ui.Font.DrawBoxBorder(layout.CloseButton, palette.Outline, 1);
        }

        public void Cleanup()
        {
            Console.WriteLine("[SongSelectScreen] Cleanup");
            SaveSessionState();
            _isDisposed = true;
            CancelGameplayLoad();
            _asyncQueryEngine.Dispose();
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
